using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;

namespace AvayaTranslator.Services;

/// <summary>
/// 当窗口隐藏到系统托盘后，压缩托管堆并裁剪进程工作集，显著降低后台常驻内存占用。
/// </summary>
public sealed class MemoryTrimService : IDisposable
{
    private CancellationTokenSource? _trimCts;

    public void ScheduleTrim(int delayMs = 350)
    {
        CancelPendingTrim();
        _trimCts = new CancellationTokenSource();
        var token = _trimCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                if (delayMs > 0)
                {
                    await Task.Delay(delayMs, token);
                }

                if (token.IsCancellationRequested)
                {
                    return;
                }

                TrimNow();
            }
            catch (OperationCanceledException)
            {
            }
            catch
            {
            }
        }, token);
    }

    public void CancelPendingTrim()
    {
        try
        {
            _trimCts?.Cancel();
            _trimCts?.Dispose();
            _trimCts = null;
        }
        catch
        {
        }
    }

    public static void TrimNow()
    {
        try
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);

            if (OperatingSystem.IsWindows())
            {
                using var process = Process.GetCurrentProcess();
                EmptyWorkingSet(process.Handle);
                SetProcessWorkingSetSizeEx(process.Handle, (IntPtr)(-1), (IntPtr)(-1), 0);
            }
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        CancelPendingTrim();
    }

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSizeEx(
        IntPtr hProcess,
        IntPtr dwMinimumWorkingSetSize,
        IntPtr dwMaximumWorkingSetSize,
        uint flags);
}
