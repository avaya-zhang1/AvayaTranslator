using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using AvayaTranslator.Core.Models;

namespace AvayaTranslator.Core.Services;

public sealed record InPlaceUpdatePlan(
    bool Success,
    string? Message,
    string CurrentExePath,
    string? StagedExePath,
    string StagingDirectory,
    bool IsStandaloneZip);

/// <summary>
/// 方案 A：原地一键升级。Windows/NTFS 允许重命名正在运行中的 EXE（仅禁止覆盖写入），
/// 因此流程为：下载并校验新版 → 将当前 EXE 重命名为 .old 备份 → 新版落位原路径 →
/// 启动新版（--wait-pid）→ 旧进程退出 → 新版等待旧进程结束后清理 .old 与暂存目录。
/// 全程不生成脚本、不提权、不引入第三方依赖，任何一步失败都会自动回滚到原程序。
/// </summary>
public static class InPlaceUpdateService
{
    public const string WaitPidArg = "--wait-pid";
    public const string OldExeExtension = ".old";
    public const string MainExeFileName = "AvayaTranslator.exe";

    /// <summary>
    /// 暂存目录固定为程序所在目录下的同名子目录：与原 EXE 同卷，保证 File.Move 为瞬时原子重命名；
    /// 且新旧进程都据此推导路径，无需通过命令行传递任何目录（避免被利用来删除任意目录）。
    /// </summary>
    public const string StagingDirectoryName = ".avaya-update-staging";

    private const long MinValidExeBytes = 64 * 1024;
    private static readonly TimeSpan WaitForOldProcessTimeout = TimeSpan.FromSeconds(30);

    public static string GetStagingDirectory(string? currentExePath)
    {
        var appDir = Path.GetDirectoryName(currentExePath ?? string.Empty);
        if (string.IsNullOrWhiteSpace(appDir))
        {
            appDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        }

        return Path.Combine(appDir, StagingDirectoryName);
    }

    /// <summary>
    /// 在调用方退出进程之前完成：重命名当前 EXE 为备份、把已校验的新版移动到原路径、启动新版接力进程。
    /// </summary>
    /// <param name="startNewProcess">
    /// 启动新版接力进程的方式。默认真实启动；自动化测试注入假实现，避免真的拉起或干扰正在运行的程序。
    /// </param>
    public static (bool Success, string? Message) ApplyUpdate(
        InPlaceUpdatePlan plan,
        int currentProcessId,
        bool isEnglish,
        Func<string, bool>? startNewProcess = null)
    {
        var currentPath = plan.CurrentExePath;
        var stagedPath = plan.StagedExePath;
        if (string.IsNullOrWhiteSpace(stagedPath) || !File.Exists(stagedPath))
        {
            return (false, isEnglish ? "The staged update file is missing." : "暂存的新版本文件不存在。");
        }

        var backupPath = currentPath + OldExeExtension;
        TryDeleteFile(backupPath);

        try
        {
            File.Move(currentPath, backupPath);
        }
        catch (Exception ex)
        {
            return (false, isEnglish
                ? $"The running program file cannot be renamed (the folder may be write-protected): {ex.Message}"
                : $"无法重命名当前程序文件（所在目录可能受写保护）：{ex.Message}");
        }

        try
        {
            File.Move(stagedPath, currentPath);
        }
        catch (Exception ex)
        {
            Rollback(currentPath, backupPath);
            return (false, isEnglish
                ? $"The new version could not be moved into place: {ex.Message}"
                : $"新版本文件无法移动到原路径：{ex.Message}");
        }

        var started = false;
        string? startError = null;
        try
        {
            started = startNewProcess is not null
                ? startNewProcess($"{WaitPidArg} {currentProcessId}")
                : StartNewProcess(currentPath, currentProcessId);
        }
        catch (Exception ex)
        {
            startError = ex.Message;
        }

        if (!started)
        {
            // 新版无法启动：用备份原子地覆盖已落位的新文件，保证用户程序可用
            Rollback(currentPath, backupPath);
            var reason = string.IsNullOrWhiteSpace(startError)
                ? string.Empty
                : $" ({startError})";
            return (false, isEnglish
                ? $"The new version could not be started. The previous version has been restored.{reason}"
                : $"无法启动新版本程序，已恢复到升级前的版本。{reason}");
        }

        return (true, null);
    }

    private static bool StartNewProcess(string exePath, int oldProcessId)
    {
        // ArgumentList 负责正确的引号转义，避免手工拼接在特殊路径下出错
        var psi = new ProcessStartInfo(exePath)
        {
            WorkingDirectory = Path.GetDirectoryName(exePath) ?? string.Empty,
            UseShellExecute = false
        };
        psi.ArgumentList.Add(WaitPidArg);
        psi.ArgumentList.Add(oldProcessId.ToString(CultureInfo.InvariantCulture));

        using var proc = Process.Start(psi);
        return proc is not null;
    }

    /// <summary>
    /// 新版进程启动时调用：等待旧进程退出后清理 .old 备份与暂存目录。
    /// </summary>
    public static bool TryParseWaitPidArg(string[]? args, out int oldProcessId)
    {
        oldProcessId = 0;
        if (args is null)
        {
            return false;
        }

        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], WaitPidArg, StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out oldProcessId) &&
                oldProcessId > 0)
            {
                return true;
            }
        }

        oldProcessId = 0;
        return false;
    }

    public static void WaitForProcessExit(int processId, TimeSpan? timeout = null)
    {
        var limit = timeout ?? WaitForOldProcessTimeout;
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < limit)
        {
            try
            {
                using var proc = Process.GetProcessById(processId);
                if (proc.HasExited)
                {
                    return;
                }
            }
            catch
            {
                // 进程已不存在
                return;
            }

            Thread.Sleep(150);
        }
    }

    /// <summary>
    /// 删除上一次升级遗留的备份文件（带重试，旧进程可能仍在释放句柄）。
    /// </summary>
    public static void CleanupBackup(string? processPath)
    {
        if (string.IsNullOrWhiteSpace(processPath))
        {
            return;
        }

        var backupPath = processPath + OldExeExtension;
        for (var attempt = 0; attempt < 10 && File.Exists(backupPath); attempt++)
        {
            TryDeleteFile(backupPath);
            if (File.Exists(backupPath))
            {
                Thread.Sleep(200);
            }
        }
    }

    /// <summary>
    /// 只删除约定的暂存目录；目录名不匹配时拒绝删除（纵深防御，避免误删程序所在目录或其他目录）。
    /// </summary>
    public static void CleanupStagingDirectory(string? stagingDirectory)
    {
        if (string.IsNullOrWhiteSpace(stagingDirectory) || !Directory.Exists(stagingDirectory))
        {
            return;
        }

        if (!string.Equals(Path.GetFileName(stagingDirectory.TrimEnd(Path.DirectorySeparatorChar)), StagingDirectoryName, StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            Directory.Delete(stagingDirectory, recursive: true);
        }
        catch
        {
            // 暂存目录可能仍被占用，留待下次启动或升级时清理
        }
    }

    /// <summary>
    /// 下载并校验发布包，解压（ZIP）得到可直接运行的新版 EXE，并确认当前程序所在目录可写。
    /// 本方法只做暂存，不改动正在运行的程序。
    /// </summary>
    public static async Task<InPlaceUpdatePlan> StageAsync(
        AppSettings settings,
        UpdateService updateService,
        UpdateCheckResult release,
        UpdateReleaseAsset asset,
        string currentExePath,
        string stagingDirectory,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        var en = settings.IsEnglishUi;

        if (string.IsNullOrWhiteSpace(currentExePath) || !File.Exists(currentExePath))
        {
            return new InPlaceUpdatePlan(false,
                en ? "Cannot locate the running program file." : "无法定位当前正在运行的程序文件。",
                currentExePath ?? string.Empty, null, stagingDirectory, false);
        }

        var isZip = asset.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
        var isExe = asset.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        if (!isZip && !isExe)
        {
            return new InPlaceUpdatePlan(false,
                en ? "The selected package is not a supported program file." : "所选安装包不是可用的程序文件。",
                currentExePath, null, stagingDirectory, false);
        }

        if (!IsDirectoryWritable(Path.GetDirectoryName(currentExePath)!))
        {
            return new InPlaceUpdatePlan(false,
                en
                    ? "The folder containing the program is write-protected. Move the program to a writable folder (or run it as administrator) and try again."
                    : "程序所在目录受写保护。请将程序移动到可写目录（或以管理员身份运行）后重试。",
                currentExePath, null, stagingDirectory, false);
        }

        try
        {
            CleanupStagingDirectory(stagingDirectory);

            var download = await updateService.DownloadAndVerifyAsync(
                settings, release, asset, stagingDirectory, progress, cancellationToken);
            if (!download.Success || string.IsNullOrWhiteSpace(download.LocalFilePath))
            {
                return new InPlaceUpdatePlan(false, download.Message, currentExePath, null, stagingDirectory, isZip);
            }

            cancellationToken.ThrowIfCancellationRequested();

            string stagedExe;
            if (isZip)
            {
                stagedExe = Path.Combine(stagingDirectory, "staged-" + Guid.NewGuid().ToString("N") + ".exe");

                // 解压 60+ MB 的独立版 ZIP 属于 CPU/IO 密集操作，放到后台线程，避免更新窗口假死
                var zipPath = download.LocalFilePath;
                var destPath = stagedExe;
                var english = en;
                string? extractError;
                bool extracted;
                try
                {
                    (extracted, extractError) = await Task.Run(
                        () => (TryExtractMainExe(zipPath, destPath, english, out var err), err),
                        cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    return new InPlaceUpdatePlan(false,
                        en ? "Update cancelled." : "已取消升级。", currentExePath, null, stagingDirectory, true);
                }

                if (!extracted)
                {
                    return new InPlaceUpdatePlan(false, extractError, currentExePath, null, stagingDirectory, true);
                }
            }
            else
            {
                stagedExe = download.LocalFilePath;
            }

            cancellationToken.ThrowIfCancellationRequested();

            if (!await Task.Run(() => LooksLikeExecutable(stagedExe), cancellationToken))
            {
                TryDeleteFile(stagedExe);
                return new InPlaceUpdatePlan(false,
                    en ? "The downloaded file is not a valid Windows program." : "下载的文件不是有效的 Windows 程序。",
                    currentExePath, null, stagingDirectory, isZip);
            }

            return new InPlaceUpdatePlan(true, null, currentExePath, stagedExe, stagingDirectory, isZip);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            CleanupStagingDirectory(stagingDirectory);
            return new InPlaceUpdatePlan(false,
                en ? "Update cancelled." : "已取消升级。", currentExePath, null, stagingDirectory, isZip);
        }
        catch (Exception ex)
        {
            return new InPlaceUpdatePlan(false,
                en ? $"Update preparation failed: {ex.Message}" : $"准备升级失败：{ex.Message}",
                currentExePath, null, stagingDirectory, isZip);
        }
    }

    /// <summary>
    /// 仅从 ZIP 根目录提取主程序 AvayaTranslator.exe，忽略目录穿越或其他条目。
    /// </summary>
    internal static bool TryExtractMainExe(string zipPath, string destinationExePath, bool isEnglish, out string? error)
    {
        error = null;
        try
        {
            using var archive = ZipFile.OpenRead(zipPath);
            ZipArchiveEntry? entry = null;
            foreach (var e in archive.Entries)
            {
                if (string.Equals(e.FullName, MainExeFileName, StringComparison.OrdinalIgnoreCase))
                {
                    entry = e;
                    break;
                }
            }

            if (entry is null)
            {
                error = isEnglish
                    ? $"The package does not contain {MainExeFileName}."
                    : $"安装包中未找到 {MainExeFileName}。";
                return false;
            }

            entry.ExtractToFile(destinationExePath, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            error = isEnglish ? $"Failed to extract the package: {ex.Message}" : $"解压安装包失败：{ex.Message}";
            return false;
        }
    }

    internal static bool LooksLikeExecutable(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length < MinValidExeBytes)
            {
                return false;
            }

            using var fs = File.OpenRead(path);
            return fs.ReadByte() == 0x4D && fs.ReadByte() == 0x5A; // "MZ"
        }
        catch
        {
            return false;
        }
    }

    internal static bool IsDirectoryWritable(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return false;
        }

        var probe = Path.Combine(directory, $".avaya-write-probe-{Guid.NewGuid():N}.tmp");
        try
        {
            using var fs = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            fs.WriteByte(0);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            TryDeleteFile(probe);
        }
    }

    private static void Rollback(string currentPath, string backupPath)
    {
        if (!File.Exists(backupPath))
        {
            // 没有备份可还原（不应发生）：保持现状，避免把用户的程序目录清空
            return;
        }

        try
        {
            // overwrite: true 原子地用备份替换已落位的新文件，避免“删除成功但移动失败”导致程序目录被清空
            File.Move(backupPath, currentPath, overwrite: true);
        }
        catch
        {
            // 回滚失败时保留 .old 备份，便于手动恢复
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }
}
