using RDCore.SDK.Platform.Protocol;
using RDCore.SDK.Runtime.Hosting;
using System.Collections.Concurrent;

namespace RDCore.Web.Machines;

// what the pool and the kept machines do with their machines, and the work of theirs that their disposal waits for.
internal sealed class MachineWork
{
    private readonly ConcurrentDictionary<Task, bool> _pending = new();

    public void Track(Task work)
    {
        _pending.TryAdd(work, true);
        _ = work.ContinueWith(done => _pending.TryRemove(done, out _), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    public Task WhenAllAsync() => Task.WhenAll(_pending.Keys);

    // a machine that throws as it is called is a machine whose invocation threw.
    public static async Task<ProgramInvocationResult> InvokeOnAsync(IProgramMachine machine, ProgramInvocation invocation, CancellationToken token)
        => await machine.InvokeAsync(invocation, token).ConfigureAwait(false);

    public static async Task DisposeOnceEndedAsync(IProgramMachine machine, Task pending)
    {
        try
        {
            await pending.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // how the abandoned machine's work ended does not matter: the machine goes either way.
        }

        await DisposeQuietlyAsync(machine).ConfigureAwait(false);
    }

    // a machine that fails as it is disposed is gone all the same: nothing of it is used again. A machine still being made has nothing to dispose.
    public static async Task DisposeQuietlyAsync(IProgramMachine? machine)
    {
        if (machine is null)
        {
            return;
        }

        try
        {
            await machine.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
        }
    }
}
