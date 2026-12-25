using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using AvayaTranslator.Core.Models;
using AvayaTranslator.Core.Services;
using AvayaTranslator.Services;

namespace AvayaTranslator;

public partial class UpdateWindow : Window
{
    private sealed class AssetDisplayItem(UpdateReleaseAsset asset)
    {
        public UpdateReleaseAsset Asset { get; } = asset;

        public override string ToString()
        {
            if (Asset.Size <= 0) return Asset.Name;
            var sizeStr = Asset.Size >= 1024 * 1024
                ? $"{Asset.Size / (1024.0 * 1024.0):F1} MB"
                : $"{Asset.Size / 1024.0:F0} KB";
            return $"{Asset.Name} ({sizeStr})";
        }
    }

    private readonly AppSettings _settings;
    private readonly UpdateService _updateService;
    private readonly UpdateCheckResult _release;
    private CancellationTokenSource? _downloadCts;
    private bool _isDownloading;
    private bool _handoffStarted;
    private bool _hasDownloadableAssets;
    /// <summary>结束下载后需要保留显示的状态信息（在控件状态恢复后再显示）。</summary>
    private (string Text, bool IsError)? _pendingStatusAfterReset;

    /// <summary>仅供自动化测试重定向「仅下载」的保存目录，避免测试污染真实的「下载」文件夹。</summary>
    internal string? SaveOnlyDirectoryOverride { get; set; }

    public UpdateWindow(AppSettings settings, UpdateService updateService, UpdateCheckResult release)
    {
        InitializeComponent();

        _settings = settings;
        _updateService = updateService;
        _release = release;

        ThemeService.ThemeChanged += OnThemeChanged;
        ThemeService.ApplyWindowChrome(this);
        ApplyLocalization();
        PopulateContent();
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            var notes = string.IsNullOrWhiteSpace(_release.ReleaseNotes)
                ? L.Get("Update.NoReleaseNotes")
                : _release.ReleaseNotes;
            NotesViewer.Document = MarkdownFlowRenderer.Render(notes);
        });
    }

    private void ApplyLocalization()
    {
        Title = L.Get("Update.Title");
        HeadingText.Text = L.Format("Update.NewVersionHeading", _release.LatestVersion);
        VersionCompareText.Text = L.Format("Update.VersionCompare", _release.CurrentVersion, _release.LatestVersion);
        PackageLabel.Text = L.Get("Update.PackageLabel");
        OpenReleasePageButton.Content = L.Get("Update.OpenReleasePage");
        SaveOnlyButton.Content = L.Get("Update.SaveOnly");
        SaveOnlyButton.ToolTip = L.Get("Update.SaveOnlyTip");
        CloseButton.Content = L.Get("Update.Close");
        if (!_isDownloading)
        {
            DownloadButton.Content = L.Get("Update.InstallNow");
            DownloadButton.ToolTip = L.Get("Update.InstallNowTip");
        }
    }

    private void PopulateContent()
    {
        var notes = string.IsNullOrWhiteSpace(_release.ReleaseNotes)
            ? L.Get("Update.NoReleaseNotes")
            : _release.ReleaseNotes;
        NotesViewer.Document = MarkdownFlowRenderer.Render(notes);

        var downloadable = _release.Assets
            .Where(a => !a.Name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
            .Select(a => new AssetDisplayItem(a))
            .ToList();

        AssetComboBox.ItemsSource = downloadable;

        if (downloadable.Count > 0)
        {
            _hasDownloadableAssets = true;
            var preferStandalone = UpdateService.DetectIsStandaloneBuild();
            var preferred = UpdateService.SelectPreferredAsset(_release.Assets, preferStandalone);
            var selected = downloadable.FirstOrDefault(x => x.Asset.Name == preferred?.Name) ?? downloadable[0];
            AssetComboBox.SelectedItem = selected;
        }
        else
        {
            // 没有可下载的安装包时，两个下载按钮都不可用
            _hasDownloadableAssets = false;
            DownloadButton.IsEnabled = false;
            SaveOnlyButton.IsEnabled = false;
        }
    }

    /// <summary>
    /// 主按钮：下载 → 校验 → 暂存 → 原地替换并重启。任何一步失败或取消都保持当前程序与窗口可用。
    /// </summary>
    private async void DownloadButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isDownloading)
        {
            CancelDownload();
            return;
        }

        if (AssetComboBox.SelectedItem is not AssetDisplayItem item)
        {
            return;
        }

        BeginDownload(out var currentCts, out var progress);
        var currentExePath = Environment.ProcessPath ?? string.Empty;
        var stagingDir = InPlaceUpdateService.GetStagingDirectory(currentExePath);

        try
        {
            var plan = await InPlaceUpdateService.StageAsync(
                _settings,
                _updateService,
                _release,
                item.Asset,
                currentExePath,
                stagingDir,
                progress,
                currentCts.Token);

            // 取消：由 finally 统一恢复界面，不进入替换阶段
            if (currentCts.IsCancellationRequested)
            {
                return;
            }

            if (!plan.Success || plan.StagedExePath is null)
            {
                EndDownload(error: plan.Message ?? L.Get("Update.Failed"));
                return;
            }

            // 校验通过后才进入交接阶段：重命名当前 EXE → 新版落位 → 启动新版接力 → 本进程退出
            // 窗口先进入不可操作的交接状态，避免 150ms 延迟期间被误关闭或重复点击
            EnterHandoffState();
            var (ok, message) = InPlaceUpdateService.ApplyUpdate(plan, Environment.ProcessId, L.IsEnglish);
            if (!ok)
            {
                InPlaceUpdateService.CleanupStagingDirectory(stagingDir);
                EndDownload(error: message ?? L.Get("Update.Failed"));
                return;
            }

            await Task.Delay(150);

            // 走统一的退出路径：置 _isExiting，避免 Window_Closing 把即将重启的窗口当作“隐藏到托盘”
            // 而误弹气泡提示，并确保热键、定时器与后台任务被正确释放。
            if (Application.Current is App app)
            {
                app.ExitApplication();
            }
            else
            {
                Application.Current?.Shutdown(0);
            }
        }
        finally
        {
            // 交接成功后进程即将退出，无需也不应再恢复界面
            if (!_handoffStarted)
            {
                EndDownload(error: null);
            }
        }
    }

    /// <summary>
    /// 次级按钮：仅下载安装包到「下载」目录，不改动当前程序（供离线保存或手动分发）。
    /// </summary>
    private async void SaveOnlyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isDownloading)
        {
            CancelDownload();
            return;
        }

        if (AssetComboBox.SelectedItem is not AssetDisplayItem item)
        {
            return;
        }

        BeginDownload(out var currentCts, out var progress);
        var downloadsDir = SaveOnlyDirectoryOverride ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads");

        try
        {
            var result = await _updateService.DownloadAndVerifyAsync(
                _settings,
                _release,
                item.Asset,
                downloadsDir,
                progress,
                currentCts.Token);

            if (currentCts.IsCancellationRequested)
            {
                return;
            }

            if (result.Success && !string.IsNullOrWhiteSpace(result.LocalFilePath))
            {
                DownloadProgressBar.IsIndeterminate = false;
                DownloadProgressBar.Value = 100;
                _pendingStatusAfterReset = (result.Message, false);
                RevealInExplorer(result.LocalFilePath);
            }
            else
            {
                _pendingStatusAfterReset = (result.Message, true);
            }
        }
        finally
        {
            EndDownload(error: null);
        }
    }

    private void CancelDownload()
    {
        _downloadCts?.Cancel();
    }

    private void BeginDownload(out CancellationTokenSource currentCts, out IProgress<double> progress)
    {
        _isDownloading = true;
        _pendingStatusAfterReset = null;
        _downloadCts?.Dispose();
        _downloadCts = new CancellationTokenSource();
        currentCts = _downloadCts;

        AssetComboBox.IsEnabled = false;
        SaveOnlyButton.IsEnabled = false;
        DownloadButton.Content = L.Get("Update.CancelDownload");
        DownloadButton.ToolTip = null;
        DownloadProgressBar.Visibility = Visibility.Visible;
        DownloadProgressBar.IsIndeterminate = AssetComboBox.SelectedItem is not AssetDisplayItem { Asset.Size: > 0 };
        DownloadProgressBar.Value = 0;
        ShowStatus(L.Get("Update.Downloading"), isError: false, isSuccess: false);

        var cts = currentCts;
        progress = new Progress<double>(pct =>
        {
            if (!_isDownloading || cts.IsCancellationRequested)
            {
                return;
            }

            DownloadProgressBar.IsIndeterminate = false;
            DownloadProgressBar.Value = pct;
            ShowStatus(L.Format("Update.DownloadingProgress", pct), isError: false, isSuccess: false);
        });
    }

    /// <summary>
    /// 恢复窗口到可再次操作的初始状态。所有非重启的退出路径（取消、失败、仅下载完成）都必须经过这里。
    /// </summary>
    private void EndDownload(string? error)
    {
        _isDownloading = false;
        DownloadProgressBar.Visibility = Visibility.Collapsed;
        DownloadButton.Content = L.Get("Update.InstallNow");
        DownloadButton.ToolTip = L.Get("Update.InstallNowTip");
        AssetComboBox.IsEnabled = true;
        RestoreSaveOnlyButton();

        if (!string.IsNullOrWhiteSpace(error))
        {
            ShowStatus(error, isError: true, isSuccess: false);
        }
        else if (_pendingStatusAfterReset is { } pending)
        {
            ShowStatus(pending.Text, isError: pending.IsError, isSuccess: !pending.IsError);
        }
        else if (string.IsNullOrWhiteSpace(StatusText.Text))
        {
            StatusText.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>交接阶段：锁定全部按钮，等待进程退出。</summary>
    private void EnterHandoffState()
    {
        _handoffStarted = true;
        DownloadButton.IsEnabled = false;
        SaveOnlyButton.IsEnabled = false;
        CloseButton.IsEnabled = false;
        OpenReleasePageButton.IsEnabled = false;
        AssetComboBox.IsEnabled = false;
        DownloadProgressBar.IsIndeterminate = false;
        DownloadProgressBar.Value = 100;
        ShowStatus(L.Get("Update.Restarting"), isError: false, isSuccess: true);
    }

    private void RestoreSaveOnlyButton()
    {
        SaveOnlyButton.IsEnabled = _hasDownloadableAssets;
    }

    private void OpenReleasePageButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var url = UpdateService.IsSafeWebUrl(_release.ReleaseUrl)
                ? _release.ReleaseUrl
                : UpdateService.DefaultWebLatestUrl;
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        if (_handoffStarted)
        {
            // 正在交接给新版本，忽略关闭请求
            return;
        }

        _downloadCts?.Cancel();
        Close();
    }

    private static void RevealInExplorer(string filePath)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{filePath}\"")
            {
                UseShellExecute = true
            });
        }
        catch
        {
        }
    }

    private void ShowStatus(string text, bool isError, bool isSuccess)
    {
        StatusText.Text = text;
        StatusText.Visibility = Visibility.Visible;
        StatusText.SetResourceReference(
            System.Windows.Controls.TextBlock.ForegroundProperty,
            isError ? "BrandRedBrush" : isSuccess ? "SuccessFgBrush" : "TextSecondaryBrush");
    }

    protected override void OnClosed(EventArgs e)
    {
        ThemeService.ThemeChanged -= OnThemeChanged;
        _downloadCts?.Cancel();
        _downloadCts?.Dispose();
        base.OnClosed(e);
    }
}
