using System.Threading;

namespace AvayaTranslator.Services;

public sealed class SingleInstanceManager : IDisposable
{
    private const string MutexName = @"Local\AvayaTranslator.SingleInstance.Mutex";
    private const string EventName = @"Local\AvayaTranslator.SingleInstance.ShowEvent";

    private Mutex? _mutex;
    private EventWaitHandle? _showEvent;
    private CancellationTokenSource? _cts;
    private bool _ownsMutex;

    public bool TryAcquireOrSignalExisting()
    {
        _mutex = new Mutex(initiallyOwned: true, MutexName, out _ownsMutex);
        if (_ownsMutex)
        {
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, EventName);
            return true;
        }

        try
        {
            using var existingEvent = EventWaitHandle.OpenExisting(EventName);
            existingEvent.Set();
        }
        catch
        {
            // Ignore if existing instance is still initializing or exiting
        }

        return false;
    }

    public void StartListening(Action onActivateRequested)
    {
        if (!_ownsMutex || _showEvent is null)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        var waitHandles = new[] { _showEvent, token.WaitHandle };

        var thread = new Thread(() =>
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    var index = WaitHandle.WaitAny(waitHandles);
                    if (index == 0)
                    {
                        onActivateRequested();
                    }
                    else
                    {
                        break;
                    }
                }
            }
            catch
            {
                // Shutdown
            }
        })
        {
            IsBackground = true,
            Name = "SingleInstanceListener"
        };

        thread.Start();
    }

    public void Dispose()
    {
        try
        {
            _cts?.Cancel();
            _cts?.Dispose();
        }
        catch
        {
        }

        _showEvent?.Dispose();
        if (_ownsMutex)
        {
            try
            {
                _mutex?.ReleaseMutex();
            }
            catch
            {
            }
        }

        _mutex?.Dispose();
    }
}
