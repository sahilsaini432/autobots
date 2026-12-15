using Autobots.Supervisor;

namespace Autobots.Supervisor.Tests;

public class KeyedLockTests
{
    [Fact]
    public async Task The_same_key_runs_one_task_after_another()
    {
        using var keyedLock = new KeyedLock();
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = false;

        var first = keyedLock.RunAsync("computer", async () =>
        {
            firstStarted.TrySetResult();
            await firstRelease.Task;
        });

        await firstStarted.Task;

        var second = keyedLock.RunAsync("computer", () =>
        {
            secondStarted = true;
            return Task.CompletedTask;
        });

        // The second task waits for the first to release the key.
        await Task.Delay(50);
        Assert.False(secondStarted);

        firstRelease.TrySetResult();
        await first;
        await second;
        Assert.True(secondStarted);
    }

    [Fact]
    public async Task Different_keys_run_together()
    {
        using var keyedLock = new KeyedLock();
        var aWaiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bWaiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var a = keyedLock.RunAsync("a", async () =>
        {
            aWaiting.TrySetResult();
            await bWaiting.Task;
        });
        var b = keyedLock.RunAsync("b", async () =>
        {
            bWaiting.TrySetResult();
            await aWaiting.Task;
        });

        // Together they complete. One after another they would wait on each other forever.
        var all = Task.WhenAll(a, b);
        await all.WaitAsync(TimeSpan.FromSeconds(5)); // throws if the keys did not run together
        await all;
    }

    [Fact]
    public async Task The_result_of_the_task_comes_back()
    {
        using var keyedLock = new KeyedLock();
        var value = await keyedLock.RunAsync("k", () => Task.FromResult(42));
        Assert.Equal(42, value);
    }
}
