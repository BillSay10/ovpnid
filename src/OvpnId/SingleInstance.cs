using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;

[assembly: SupportedOSPlatform("windows")]

namespace OvpnId;

[SupportedOSPlatform("windows")]
internal static partial class SingleInstance
{
    private const string MutexName = "Local\\OvpnId";
    private const string EventName = $"{MutexName}.Show";

    private static Mutex? _mutex;
    private static EventWaitHandle? _showEvent;
    private static RegisteredWaitHandle? _waitHandle;
    private static Action? _onShow;
    private static SynchronizationContext? _uiContext;
    private static int _pending;

    public static bool Acquire()
    {
        var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, EventName);
        var mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);

        if (!createdNew)
        {
            try
            {
                if (!mutex.WaitOne(0))
                {
                    mutex.Dispose();
                    showEvent.Dispose();
                    return false;
                }
            }
            catch (AbandonedMutexException)
            {
            }
        }

        _mutex = mutex;
        _showEvent = showEvent;
        _waitHandle = ThreadPool.RegisterWaitForSingleObject(
            _showEvent,
            static (_, _) => Raise(),
            null,
            Timeout.Infinite,
            false);

        return true;
    }

    public static void SignalExisting()
    {
        AllowSetForegroundWindow(0xFFFFFFFF);
        try
        {
            using var showEvent = EventWaitHandle.OpenExisting(EventName);
            showEvent.Set();
        }
        catch (WaitHandleCannotBeOpenedException)
        {
        }
    }

    public static void Attach(Action show)
    {
        _uiContext = SynchronizationContext.Current;
        _onShow = show;
        if (Interlocked.Exchange(ref _pending, 0) == 1)
            show();
    }

    public static void Release()
    {
        _waitHandle?.Unregister(null);
        _showEvent?.Dispose();

        if (_mutex is not null)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
            }

            _mutex.Dispose();
            _mutex = null;
        }
    }

    private static void Raise()
    {
        if (_onShow is not { } show)
        {
            Interlocked.Exchange(ref _pending, 1);
            return;
        }

        if (_uiContext is not null)
            _uiContext.Post(static state => ((Action)state!).Invoke(), show);
        else
            show();
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(uint dwProcessId);
}
