using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace AppLock.Camera.Backends;

/// <summary>
/// Runs work on a single dedicated STA thread. DirectShow COM objects are apartment-bound, so
/// every call that talks to a capture filter must happen on the same STA thread.
/// </summary>
internal sealed class StaWorker : IDisposable
{
    private const uint CoinitApartmentThreaded = 0x2;
    private const int RpcEChangedMode = unchecked((int)0x80010106);

    private readonly BlockingCollection<Action> _queue = new();
    private readonly Thread _thread;
    private volatile bool _disposed;

    public StaWorker(string name)
    {
        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = name
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    public Task<T> InvokeAsync<T>(Func<T> work)
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(StaWorker));

        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.Add(() =>
        {
            try
            {
                completion.TrySetResult(work());
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
        });
        return completion.Task;
    }

    public Task InvokeAsync(Action work)
        => InvokeAsync<object?>(() =>
        {
            work();
            return null;
        });

    private void Run()
    {
        int hr = CoInitializeEx(IntPtr.Zero, CoinitApartmentThreaded);
        bool uninitialize = hr >= 0;

        // RPC_E_CHANGED_MODE means the thread was already initialised in another mode; COM is
        // still usable, but we must not call CoUninitialize in that case.
        if (hr == RpcEChangedMode)
            uninitialize = false;

        try
        {
            foreach (var item in _queue.GetConsumingEnumerable())
            {
                try
                {
                    item();
                }
                catch
                {
                    // InvokeAsync wrappers translate exceptions; anything left is a bug in the
                    // worker itself and must not kill the queue.
                }
            }
        }
        finally
        {
            if (uninitialize)
                CoUninitialize();
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _queue.CompleteAdding();
        if (!_thread.Join(1500))
        {
            // The thread is a background thread; let the process exit clean it up rather than
            // blocking the UI during shutdown.
        }
        _queue.Dispose();
    }

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();
}
