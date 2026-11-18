using Branches.App.Models;
using Branches.App.ViewModels;

namespace Branches.Tests;

public sealed class ProjectOperationExecutorTests
{
    [Fact]
    public async Task ParallelOperations_StartAtMostThreeAndReportInInputOrder()
    {
        var targets = Enumerable.Range(0, 5)
            .Select(index => (new ProjectMember($"repo-{index}", $"repo-{index}", index), index)).ToArray();
        var started = targets.Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        var finish = targets.Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        var execution = ProjectOperationExecutor.ExecuteAsync(targets, async (_, index, token) =>
        {
            started[index].SetResult();
            await finish[index].Task.WaitAsync(token);
            return new OperationOutcome(false, index.ToString());
        }, parallel: true, CancellationToken.None);

        try
        {
            await Task.WhenAll(started.Take(3).Select(gate => gate.Task)).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.All(started.Skip(3), gate => Assert.False(gate.Task.IsCompleted));
            finish[2].SetResult();
            await started[3].Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(started[4].Task.IsCompleted);
        }
        finally
        {
            foreach (var gate in finish) gate.TrySetResult();
        }

        var results = await execution;
        Assert.Equal(targets.Select(target => target.Item1), results.Select(result => result.Member));
    }
}
