namespace HarnessShifter.SessionProxy.Core;

/// <summary>
/// Idle window for launcher-spawned proxies. Each proxied connection restarts
/// the window. Manual proxies have no window and run until they are stopped.
/// </summary>
public sealed class ProxyIdleMonitor
{
    /// <summary>How long a launcher proxy may go without a connection.</summary>
    public static readonly TimeSpan DefaultIdleWindow = TimeSpan.FromHours(24);

    private readonly Func<DateTimeOffset> _nowUtc;
    private readonly Lock _gate = new();
    private DateTimeOffset _lastActivityUtc;

    public ProxyIdleMonitor(ProxyOrigin origin, Func<DateTimeOffset>? nowUtc = null)
    {
        Origin = origin;
        _nowUtc = nowUtc ?? (static () => DateTimeOffset.UtcNow);
        _lastActivityUtc = _nowUtc();
    }

    public ProxyOrigin Origin { get; }

    /// <summary>Null for manual proxies, which never exit on idle.</summary>
    public TimeSpan? IdleWindow => Origin == ProxyOrigin.Launcher ? DefaultIdleWindow : null;

    /// <summary>Records that a connection was proxied, restarting the window.</summary>
    public void NoteProxiedConnection()
    {
        lock (_gate)
        {
            _lastActivityUtc = _nowUtc();
        }
    }

    /// <summary>Whether this proxy has passed its idle window.</summary>
    public bool HasTimedOut()
    {
        TimeSpan? window = IdleWindow;
        if (window is null)
        {
            return false;
        }

        lock (_gate)
        {
            return _nowUtc() - _lastActivityUtc >= window.Value;
        }
    }

    /// <summary>
    /// Periodically checks the idle window and calls <paramref name="onIdle"/>
    /// once when it has passed. Manual proxies return without a timer.
    /// </summary>
    public async Task RunAsync(
        Func<Task> onIdle,
        TimeSpan? pollInterval = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(onIdle);
        if (IdleWindow is null)
        {
            return;
        }

        TimeSpan interval = pollInterval ?? TimeSpan.FromMinutes(1);
        while (!cancellationToken.IsCancellationRequested)
        {
            if (HasTimedOut())
            {
                await onIdle().ConfigureAwait(false);
                return;
            }

            try
            {
                await Task.Delay(interval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
