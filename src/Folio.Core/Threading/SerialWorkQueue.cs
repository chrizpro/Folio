namespace Folio.Threading;

/// <summary>
/// Runs work items one at a time on a single background thread, newest first. PDF engines are not thread-safe,
/// and while someone scrolls, the page they are looking at now matters more than the one they scrolled past, so
/// a cancelled item is dropped without running.
/// </summary>
public sealed class SerialWorkQueue : IDisposable
{
    private readonly LinkedList<IWorkItem> _items = new();
    private readonly SemaphoreSlim _signal = new(0);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Thread _thread;

    public SerialWorkQueue(string name = "Folio render")
    {
        _thread = new Thread(Run) { IsBackground = true, Name = name };
        _thread.Start();
    }

    /// <summary>Queues <paramref name="work"/>; it runs before anything queued earlier that hasn't started.</summary>
    public Task<T> Enqueue<T>(Func<T> work, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_shutdown.IsCancellationRequested, this);
        var item = new WorkItem<T>(work, cancellationToken);
        lock (_items) _items.AddFirst(item);
        _signal.Release();
        return item.Task;
    }

    private void Run()
    {
        while (true)
        {
            try
            {
                _signal.Wait(_shutdown.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            IWorkItem item;
            lock (_items)
            {
                item = _items.First!.Value;
                _items.RemoveFirst();
            }
            item.Execute();
        }

        lock (_items)
        {
            foreach (var item in _items) item.Cancel();
            _items.Clear();
        }
    }

    public void Dispose()
    {
        if (_shutdown.IsCancellationRequested) return;
        _shutdown.Cancel();
        _thread.Join(TimeSpan.FromSeconds(5));
    }

    private interface IWorkItem
    {
        void Execute();
        void Cancel();
    }

    private sealed class WorkItem<T>(Func<T> work, CancellationToken token) : IWorkItem
    {
        private readonly TaskCompletionSource<T> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<T> Task => _tcs.Task;

        public void Execute()
        {
            if (token.IsCancellationRequested)
            {
                _tcs.TrySetCanceled(token);
                return;
            }
            try
            {
                _tcs.TrySetResult(work());
            }
            catch (OperationCanceledException e)
            {
                _tcs.TrySetCanceled(e.CancellationToken);
            }
            catch (Exception e)
            {
                _tcs.TrySetException(e);
            }
        }

        public void Cancel() => _tcs.TrySetCanceled();
    }
}
