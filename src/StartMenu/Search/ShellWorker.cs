using System.Collections.Concurrent;

namespace Doorstep.Search;

/// <summary>
/// One background STA thread for blocking shell calls (Windows Search, shortcut resolution, icon
/// extraction). Shell handlers expect STA, and running them one at a time keeps a slow query from
/// piling up threads. Work queued with a "lane" replaces older queued work in the same lane, so
/// fast typing only runs the newest search.
/// </summary>
internal sealed class ShellWorker : IDisposable
{
    private readonly BlockingCollection<WorkItem> _queue = [];
    private readonly ConcurrentDictionary<string, long> _laneLatest = new();
    private long _sequence;

    private sealed record WorkItem(string? Lane, long Sequence, Action Run, Action Cancel);

    public ShellWorker()
    {
        var thread = new Thread(Loop) { IsBackground = true, Name = "Doorstep shell worker" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    /// <summary>
    /// Runs work on the worker. With a lane, the returned task is canceled if newer work for the
    /// same lane is queued before this starts.
    /// </summary>
    public Task<T> Run<T>(Func<T> work, string? lane = null)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        long sequence = Interlocked.Increment(ref _sequence);
        if (lane is not null)
            _laneLatest[lane] = sequence;

        var item = new WorkItem(lane, sequence, () =>
        {
            try
            {
                completion.TrySetResult(work());
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
        }, () => completion.TrySetCanceled());

        if (!_queue.TryAdd(item))
            completion.TrySetCanceled();
        return completion.Task;
    }

    private void Loop()
    {
        foreach (var item in _queue.GetConsumingEnumerable())
        {
            if (item.Lane is not null && _laneLatest.TryGetValue(item.Lane, out long latest) && latest != item.Sequence)
                item.Cancel();
            else
                item.Run();
        }
    }

    public void Dispose() => _queue.CompleteAdding();
}
