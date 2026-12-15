namespace Autobots.Supervisor;

/// <summary>
/// A lock per key, as <c>withKeyedLock</c> in the TypeScript supervisor. Tasks for one key run
/// one after another; tasks for different keys run together. The supervisor uses it so a screen
/// claim and a screen release of one computer cannot race. An entry leaves the table when its
/// last task ends, so the table stays as small as the computers that are in use.
/// </summary>
public sealed class KeyedLock : IDisposable
{
    private readonly Dictionary<string, Entry> _entries = new();

    public async Task<T> RunAsync<T>(string key, Func<Task<T>> action)
    {
        Entry entry;
        lock (_entries)
        {
            if (!_entries.TryGetValue(key, out entry!))
            {
                entry = new Entry();
                _entries[key] = entry;
            }

            entry.Waiters++;
        }

        await entry.Semaphore.WaitAsync();
        try
        {
            return await action();
        }
        finally
        {
            entry.Semaphore.Release();
            lock (_entries)
            {
                // The last task leaves, so the next task for this key starts with a fresh lock.
                if (--entry.Waiters == 0 && _entries[key] == entry)
                {
                    _entries.Remove(key);
                }
            }
        }
    }

    /// <summary>Runs an action that has no result under the lock of the key.</summary>
    public Task RunAsync(string key, Func<Task> action) =>
        RunAsync(key, async () =>
        {
            await action();
            return 0;
        });

    public void Dispose()
    {
        // The semaphores are not disposed: a task that is still running holds its own reference.
        lock (_entries)
        {
            _entries.Clear();
        }
    }

    private sealed class Entry
    {
        public SemaphoreSlim Semaphore { get; } = new(1, 1);
        public int Waiters;
    }
}
