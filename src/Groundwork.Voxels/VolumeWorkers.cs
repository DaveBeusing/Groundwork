using System.Runtime.ExceptionServices;

namespace Groundwork.Voxels;

/// <summary>Runs independent items of one job on the calling thread and a bounded number of pool threads.</summary>
internal static class VolumeWorkers
{
    /// <summary>Returns when no item runs any more. The first failure stops the remaining items and keeps its own type.</summary>
    internal static void ForEach(int count, int workers, Action<int> run)
    {
        workers = Math.Min(workers, count);
        if (workers <= 1)
        {
            for (var index = 0; index < count; index++)
                run(index);
            return;
        }

        var next = -1;
        ExceptionDispatchInfo? failure = null;
        Parallel.For(0, workers, new ParallelOptions { MaxDegreeOfParallelism = workers }, _ =>
        {
            int index;
            while (Volatile.Read(ref failure) is null && (index = Interlocked.Increment(ref next)) < count)
            {
                try
                {
                    run(index);
                }
                catch (Exception error)
                {
                    Interlocked.CompareExchange(ref failure, ExceptionDispatchInfo.Capture(error), null);
                }
            }
        });
        failure?.Throw();
    }
}
