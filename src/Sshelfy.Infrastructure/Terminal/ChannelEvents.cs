namespace Sshelfy.Infrastructure.Terminal;

/// <summary>
/// The events of a shell channel whose read loop is already running when the caller subscribes: output is kept until
/// the first data handler is added, and a closed handler added after the end is called at once.
/// </summary>
internal sealed class ChannelEvents(object sender)
{
    private readonly Lock _gate = new();
    private Action<byte[]>? _data;
    private EventHandler? _closed;
    private List<byte[]>? _pending = [];
    private bool _isClosed;

    public void AddData(Action<byte[]>? handler)
    {
        if (handler is null)
            return;
        lock (_gate)
        {
            _data += handler;
            if (_pending is not { } pending)
                return;
            _pending = null;
            foreach (var chunk in pending)
                handler(chunk);
        }
    }

    public void RemoveData(Action<byte[]>? handler)
    {
        lock (_gate)
            _data -= handler;
    }

    public void AddClosed(EventHandler? handler)
    {
        lock (_gate)
        {
            if (!_isClosed)
            {
                _closed += handler;
                return;
            }
        }
        handler?.Invoke(sender, EventArgs.Empty);
    }

    public void RemoveClosed(EventHandler? handler)
    {
        lock (_gate)
            _closed -= handler;
    }

    /// <summary>Called by the read loop only, so chunks keep their order although handlers run outside the lock.</summary>
    public void RaiseData(byte[] chunk)
    {
        Action<byte[]>? handlers;
        lock (_gate)
        {
            if (_pending is not null)
            {
                _pending.Add(chunk);
                return;
            }
            handlers = _data;
        }
        handlers?.Invoke(chunk);
    }

    /// <summary>Reports the end; only the first call counts.</summary>
    public void RaiseClosed()
    {
        EventHandler? handlers;
        lock (_gate)
        {
            if (_isClosed)
                return;
            _isClosed = true;
            (handlers, _closed) = (_closed, null);
        }
        handlers?.Invoke(sender, EventArgs.Empty);
    }
}
