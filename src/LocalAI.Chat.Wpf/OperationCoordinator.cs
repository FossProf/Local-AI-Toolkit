using System.ComponentModel;

namespace LocalAI.Chat.Wpf;

/// <summary>Exclusive, non-queued admission shared by a composed host and chat.</summary>
public sealed class OperationCoordinator : INotifyPropertyChanged, IDisposable
{
    private readonly object _gate = new();
    private readonly CancellationTokenSource _shutdown = new();
    private TaskCompletionSource _drained = CompletedSource();
    private bool _closed;
    private bool _busy;
    private bool _disposed;
    private Task? _shutdownTask;
    private OperationLease? _activeLease;

    public bool IsBusy { get { lock (_gate) return _busy; } }
    public bool IsAdmissionClosed { get { lock (_gate) return _closed; } }
    public CancellationToken ShutdownToken => _shutdown.Token;

    public ValueTask<OperationLease> EnterAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        OperationLease lease;
        lock (_gate)
        {
            if (_disposed || _closed) throw new ObjectDisposedException(nameof(OperationCoordinator));
            if (_busy) throw new InvalidOperationException("Another host operation is already in progress.");
            _busy = true;
            _drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
                lease = new OperationLease(this, linked);
                _activeLease = lease;
            }
            catch
            {
                _busy = false;
                _drained.TrySetResult();
                throw;
            }
        }
        OnPropertyChanged(nameof(IsBusy));
        return ValueTask.FromResult(lease);
    }

    public void CloseAdmission()
    {
        bool cancel;
        lock (_gate)
        {
            if (_closed) return;
            _closed = true;
            cancel = true;
        }
        OnPropertyChanged(nameof(IsAdmissionClosed));
        if (cancel) _shutdown.Cancel();
    }

    public Task DrainAsync()
    {
        lock (_gate) return _drained.Task;
    }

    public Task ShutdownAsync()
    {
        Task shutdown;
        lock (_gate) _shutdownTask ??= ShutdownCoreAsync();
        lock (_gate) shutdown = _shutdownTask;
        return shutdown;
    }

    private async Task ShutdownCoreAsync()
    {
        CloseAdmission();
        await DrainAsync().ConfigureAwait(false);
    }

    private void Release(OperationLease lease)
    {
        bool released;
        lock (_gate)
        {
            if (!_busy || !ReferenceEquals(_activeLease, lease))
            {
                lease.DisposeLinkedSource();
                return;
            }
            _busy = false;
            _activeLease = null;
            _drained.TrySetResult();
            released = true;
        }
        if (released) OnPropertyChanged(nameof(IsBusy));
        lease.DisposeLinkedSource();
    }

    public void Dispose()
    {
        CloseAdmission();
        DrainAsync().GetAwaiter().GetResult();
        lock (_gate) _disposed = true;
        _shutdown.Dispose();
    }

    private static TaskCompletionSource CompletedSource()
    {
        var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.TrySetResult();
        return source;
    }

    private void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    public event PropertyChangedEventHandler? PropertyChanged;

    public void ValidateLease(OperationLease lease)
    {
        ArgumentNullException.ThrowIfNull(lease);
        lock (_gate)
        {
            if (_disposed || !ReferenceEquals(lease.Coordinator, this)
                || lease.IsReleased || !ReferenceEquals(_activeLease, lease))
            {
                throw new InvalidOperationException("The operation lease is not active for this coordinator.");
            }
        }
    }

    public sealed class OperationLease : IDisposable
    {
        private readonly OperationCoordinator _owner;
        private readonly CancellationTokenSource _linked;
        private int _released;

        internal OperationLease(OperationCoordinator owner, CancellationTokenSource linked)
        {
            _owner = owner;
            _linked = linked;
        }

        public CancellationToken Token => _linked.Token;
        public OperationCoordinator Coordinator => _owner;
        public bool IsReleased => Volatile.Read(ref _released) != 0;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0) return;
            _owner.Release(this);
        }

        internal void DisposeLinkedSource() => _linked.Dispose();
    }
}
