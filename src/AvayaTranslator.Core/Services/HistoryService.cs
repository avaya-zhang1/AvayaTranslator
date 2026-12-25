using System.Text.Encodings.Web;
using System.Text.Json;
using AvayaTranslator.Core.Models;

namespace AvayaTranslator.Core.Services;

public readonly record struct HistoryOperationResult(bool Success, string? ErrorMessage = null);

/// <summary>
/// 管理最近 N 次操作历史（N 上限严格为 20）。
/// 支持本地 DPAPI 加密持久化（不以明文落盘）或仅本次会话内存留存。
/// 所有磁盘加密与文件 I/O 均通过串行门控在后台线程顺序执行，避免阻塞 UI 线程与并发写乱序。
/// </summary>
public sealed class HistoryService : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly object _sync = new();
    private readonly SemaphoreSlim _ioGate = new(1, 1);
    private List<HistoryEntry> _entries = [];
    private long _revision;
    private long _persistedRevision = -1;
    private bool _lastPersistedEnabled;

    public string ConfigDirectory { get; }
    public string HistoryFilePath => Path.Combine(ConfigDirectory, "history.dat");
    public string TempHistoryFilePath => HistoryFilePath + ".tmp";

    public HistoryService(string? configDirectory = null)
    {
        ConfigDirectory = string.IsNullOrWhiteSpace(configDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AvayaTranslator")
            : configDirectory;
    }

    public IReadOnlyList<HistoryEntry> GetAll()
    {
        lock (_sync)
        {
            return _entries.Select(e => e.Clone()).ToList();
        }
    }

    public int Count
    {
        get
        {
            lock (_sync)
            {
                return _entries.Count;
            }
        }
    }

    public IReadOnlyList<HistoryEntry> Load(int maxCount, bool persistHistory)
    {
        var limit = AppSettings.ClampHistoryMaxCount(maxCount);

        _ioGate.Wait();
        try
        {
            lock (_sync)
            {
                _entries = [];
                _revision++;

                if (!persistHistory || limit <= 0)
                {
                    // 若上次因文件锁定未能删除旧历史文件，启动时自动重试清理，防止旧记录复活
                    var cleanup = TryDeleteDiskFiles();
                    _persistedRevision = cleanup.Success ? _revision : -1;
                    _lastPersistedEnabled = false;
                    return [];
                }

                if (!File.Exists(HistoryFilePath))
                {
                    TryDeleteSingleFile(TempHistoryFilePath, out _);
                    _persistedRevision = _revision;
                    _lastPersistedEnabled = true;
                    return [];
                }

                try
                {
                    var protectedBlob = File.ReadAllText(HistoryFilePath).Trim();
                    var plainJson = CredentialProtector.Unprotect(protectedBlob);
                    if (string.IsNullOrWhiteSpace(plainJson))
                    {
                        return [];
                    }

                    var loaded = JsonSerializer.Deserialize<List<HistoryEntry>>(plainJson, JsonOptions);
                    if (loaded is null || loaded.Count == 0)
                    {
                        return [];
                    }

                    _entries = loaded
                        .Where(e => !string.IsNullOrWhiteSpace(e.InputText) || !string.IsNullOrWhiteSpace(e.OutputText))
                        .OrderByDescending(e => e.TimestampUtc)
                        .Take(limit)
                        .ToList();

                    foreach (var item in _entries)
                    {
                        if (string.IsNullOrWhiteSpace(item.Id))
                        {
                            item.Id = Guid.NewGuid().ToString("N")[..10];
                        }
                    }

                    _persistedRevision = _revision;
                    _lastPersistedEnabled = true;
                    return _entries.Select(e => e.Clone()).ToList();
                }
                catch
                {
                    _entries = [];
                    return [];
                }
            }
        }
        finally
        {
            _ioGate.Release();
        }
    }

    public Task<HistoryOperationResult> AddRecordAsync(HistoryEntry entry, int maxCount, bool persistHistory)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var limit = AppSettings.ClampHistoryMaxCount(maxCount);

        List<HistoryEntry> snapshot;
        long targetRevision;

        lock (_sync)
        {
            if (limit <= 0)
            {
                _entries.Clear();
                targetRevision = ++_revision;
                snapshot = [];
            }
            else
            {
                var item = entry.Clone();
                if (string.IsNullOrWhiteSpace(item.Id))
                {
                    item.Id = Guid.NewGuid().ToString("N")[..10];
                }

                if (item.TimestampUtc == default)
                {
                    item.TimestampUtc = DateTimeOffset.UtcNow;
                }

                _entries.Insert(0, item);
                if (_entries.Count > limit)
                {
                    _entries.RemoveRange(limit, _entries.Count - limit);
                }

                targetRevision = ++_revision;
                snapshot = _entries.Select(e => e.Clone()).ToList();
            }
        }

        return PersistSnapshotAsync(snapshot, persistHistory && limit > 0, targetRevision);
    }

    public Task<HistoryOperationResult> ApplyRetentionAsync(int maxCount, bool persistHistory)
    {
        var limit = AppSettings.ClampHistoryMaxCount(maxCount);

        List<HistoryEntry> snapshot;
        long targetRevision;
        bool shouldPersist = persistHistory && limit > 0;
        bool canSkipIo;

        lock (_sync)
        {
            var mutated = false;
            if (limit <= 0)
            {
                if (_entries.Count > 0)
                {
                    _entries.Clear();
                    mutated = true;
                }
            }
            else if (_entries.Count > limit)
            {
                _entries.RemoveRange(limit, _entries.Count - limit);
                mutated = true;
            }

            if (mutated)
            {
                _revision++;
            }

            targetRevision = _revision;
            canSkipIo = !mutated &&
                        _persistedRevision == targetRevision &&
                        _lastPersistedEnabled == shouldPersist &&
                        (shouldPersist
                            ? (_entries.Count == 0 ? !File.Exists(HistoryFilePath) : File.Exists(HistoryFilePath))
                            : !File.Exists(HistoryFilePath) && !File.Exists(TempHistoryFilePath));

            snapshot = canSkipIo ? [] : _entries.Select(e => e.Clone()).ToList();
        }

        if (canSkipIo)
        {
            return Task.FromResult(new HistoryOperationResult(true));
        }

        return PersistSnapshotAsync(snapshot, shouldPersist, targetRevision);
    }

    public async Task<HistoryOperationResult> RemoveAsync(string id, bool persistHistory)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return new HistoryOperationResult(false);
        }

        return await Task.Run(async () =>
        {
            await _ioGate.WaitAsync().ConfigureAwait(false);
            try
            {
                List<HistoryEntry> candidate;
                int removedIdx;
                lock (_sync)
                {
                    removedIdx = _entries.FindIndex(e => string.Equals(e.Id, id, StringComparison.Ordinal));
                    if (removedIdx < 0)
                    {
                        return new HistoryOperationResult(false);
                    }

                    candidate = _entries
                        .Where((_, i) => i != removedIdx)
                        .Select(e => e.Clone())
                        .ToList();
                }

                var sync = WriteOrDeleteFiles(candidate, persistHistory);
                if (!sync.Success)
                {
                    return sync;
                }

                lock (_sync)
                {
                    _entries.RemoveAll(e => string.Equals(e.Id, id, StringComparison.Ordinal));
                    _revision++;
                    _persistedRevision = _revision;
                    _lastPersistedEnabled = persistHistory;
                }

                return new HistoryOperationResult(true);
            }
            finally
            {
                _ioGate.Release();
            }
        }).ConfigureAwait(false);
    }

    public async Task<HistoryOperationResult> ClearAsync(bool deleteDiskFile = true)
    {
        return await Task.Run(async () =>
        {
            await _ioGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (deleteDiskFile)
                {
                    var del = TryDeleteDiskFiles();
                    if (!del.Success)
                    {
                        return del;
                    }
                }

                lock (_sync)
                {
                    _entries.Clear();
                    _revision++;
                    _persistedRevision = _revision;
                    _lastPersistedEnabled = false;
                }

                return new HistoryOperationResult(true);
            }
            finally
            {
                _ioGate.Release();
            }
        }).ConfigureAwait(false);
    }

    public IReadOnlyList<HistoryEntry> Search(string? query)
    {
        var keyword = query?.Trim() ?? string.Empty;
        lock (_sync)
        {
            if (string.IsNullOrEmpty(keyword))
            {
                return _entries.Select(e => e.Clone()).ToList();
            }

            return _entries
                .Where(e =>
                    e.ActionName.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                    e.InputText.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                    e.OutputText.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                    e.Model.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                .Select(e => e.Clone())
                .ToList();
        }
    }

    private Task<HistoryOperationResult> PersistSnapshotAsync(
        List<HistoryEntry> snapshot,
        bool persistHistory,
        long targetRevision)
    {
        return Task.Run(async () =>
        {
            await _ioGate.WaitAsync().ConfigureAwait(false);
            try
            {
                lock (_sync)
                {
                    // 若期间已有更新的写入/清空操作，跳过过时快照，避免旧数据覆盖新状态
                    if (_revision != targetRevision)
                    {
                        return new HistoryOperationResult(true);
                    }
                }

                var result = WriteOrDeleteFiles(snapshot, persistHistory);
                if (result.Success)
                {
                    lock (_sync)
                    {
                        if (_revision == targetRevision)
                        {
                            _persistedRevision = targetRevision;
                            _lastPersistedEnabled = persistHistory;
                        }
                    }
                }

                return result;
            }
            finally
            {
                _ioGate.Release();
            }
        });
    }

    private HistoryOperationResult WriteOrDeleteFiles(List<HistoryEntry> snapshot, bool persistHistory)
    {
        if (!persistHistory || snapshot.Count == 0)
        {
            return TryDeleteDiskFiles();
        }

        try
        {
            Directory.CreateDirectory(ConfigDirectory);
            var json = JsonSerializer.Serialize(snapshot, JsonOptions);
            var protectedBlob = CredentialProtector.Protect(json);
            File.WriteAllText(TempHistoryFilePath, protectedBlob);
            File.Move(TempHistoryFilePath, HistoryFilePath, overwrite: true);
            return new HistoryOperationResult(true);
        }
        catch (Exception ex)
        {
            TryDeleteSingleFile(TempHistoryFilePath, out _);
            return new HistoryOperationResult(false, ex.Message);
        }
    }

    private HistoryOperationResult TryDeleteDiskFiles()
    {
        var okMain = TryDeleteSingleFile(HistoryFilePath, out var errMain);
        var okTemp = TryDeleteSingleFile(TempHistoryFilePath, out var errTemp);

        if (okMain && okTemp)
        {
            return new HistoryOperationResult(true);
        }

        var message = string.Join("; ", new[] { errMain, errTemp }.Where(s => !string.IsNullOrWhiteSpace(s)));
        return new HistoryOperationResult(false, message);
    }

    private static bool TryDeleteSingleFile(string path, out string? error)
    {
        error = null;
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            return !File.Exists(path);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public void Dispose()
    {
        _ioGate.Dispose();
    }
}
