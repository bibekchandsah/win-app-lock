using System;
using System.Threading;
using System.Threading.Tasks;

namespace AppLock.Sync.Power;

/// <summary>The two delayed power actions from spec feature 3.</summary>
public enum PowerActionKind
{
    None,
    Restart,
    Shutdown,
}

/// <summary>
/// The cancel window in front of a remote restart or shutdown. Nothing is handed to Windows until the
/// delay has elapsed, so a cancel simply drops the timer; Windows therefore keeps doing this PC's own
/// "restart anyway?" handling instead of a forced power off.
/// </summary>
public sealed class PendingPowerAction : IDisposable
{
    public static readonly TimeSpan MinimumDelay = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan MaximumDelay = TimeSpan.FromMinutes(10);

    private readonly Action<PowerActionKind> _execute;
    private readonly object _gate = new();

    private CancellationTokenSource? _cts;
    private PowerActionKind _kind;
    private DateTimeOffset _dueAt;

    public PendingPowerAction(Action<PowerActionKind> execute)
    {
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));
    }

    /// <summary>Raised when a delay starts or is cancelled, so the UI can show or drop its card.</summary>
    public event EventHandler? Changed;

    public PowerActionKind Kind
    {
        get
        {
            lock (_gate) return _kind;
        }
    }

    public DateTimeOffset DueAt
    {
        get
        {
            lock (_gate) return _dueAt;
        }
    }

    public bool IsPending
    {
        get
        {
            lock (_gate) return _kind != PowerActionKind.None;
        }
    }

    public static string Describe(PowerActionKind kind) => kind switch
    {
        PowerActionKind.Restart => "restart",
        PowerActionKind.Shutdown => "shut down",
        _ => "nothing",
    };

    /// <summary>
    /// Starts (or replaces) the countdown. Returns the moment it will fire, clamped to 10 s – 10 min so a
    /// hand-written settings file can neither skip the cancel window nor park a shutdown for a day.
    /// </summary>
    public DateTimeOffset Schedule(PowerActionKind kind, TimeSpan delay, DateTimeOffset now)
    {
        if (kind == PowerActionKind.None) throw new ArgumentOutOfRangeException(nameof(kind));

        var clamped = delay < MinimumDelay ? MinimumDelay : delay > MaximumDelay ? MaximumDelay : delay;
        var dueAt = now + clamped;

        CancellationTokenSource cts;
        lock (_gate)
        {
            CancelCore();
            _kind = kind;
            _dueAt = dueAt;

            cts = new CancellationTokenSource();
            _cts = cts;
        }

        _ = RunAsync(kind, clamped, cts);

        Changed?.Invoke(this, EventArgs.Empty);
        return dueAt;
    }

    /// <summary>Drops the countdown. False when there was nothing pending.</summary>
    public bool Cancel()
    {
        lock (_gate)
        {
            if (_kind == PowerActionKind.None) return false;
            CancelCore();
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void Dispose()
    {
        lock (_gate) CancelCore();
    }

    private void CancelCore()
    {
        try
        {
            _cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already finished.
        }

        _cts?.Dispose();
        _cts = null;
        _kind = PowerActionKind.None;
        _dueAt = default;
    }

    private async Task RunAsync(PowerActionKind kind, TimeSpan delay, CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(delay, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        lock (_gate)
        {
            // A cancel that raced the last millisecond still wins: the token is the only authority.
            if (cts.IsCancellationRequested || _kind == PowerActionKind.None) return;

            _kind = PowerActionKind.None;
            _dueAt = default;
        }

        try
        {
            _execute(kind);
        }
        catch
        {
            // A failed shutdown leaves the PC running; the result already told the web it was scheduled.
        }
        finally
        {
            cts.Dispose();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
