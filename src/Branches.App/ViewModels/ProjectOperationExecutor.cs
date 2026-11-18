using Branches.App.Models;

namespace Branches.App.ViewModels;

/// <summary>Result of an action in one project repository.</summary>
public sealed record MemberResult(ProjectMember Member, bool Success, OperationOutcome? Outcome, Exception? Error, bool Skipped, string? Note);

internal static class ProjectOperationExecutor
{
    private const string SkipMarker = "\u0001skip:";

    public static OperationOutcome Skip(string note) => new(false, SkipMarker + note);

    public static async Task<IReadOnlyList<MemberResult>> ExecuteAsync<T>(
        IReadOnlyList<(ProjectMember Member, T Item)> targets,
        Func<ProjectMember, T, CancellationToken, Task<OperationOutcome?>> action,
        bool parallel, CancellationToken token)
    {
        if (targets.Count == 1)
        {
            var (member, item) = targets[0];
            return [CreateResult(member, await action(member, item, token))];
        }

        async Task<MemberResult> RunOne(ProjectMember member, T item)
        {
            try { return CreateResult(member, await action(member, item, token)); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex) { return new MemberResult(member, false, null, ex, false, null); }
        }

        if (!parallel)
        {
            var results = new List<MemberResult>(targets.Count);
            foreach (var (member, item) in targets) results.Add(await RunOne(member, item));
            return results;
        }

        using var limit = new SemaphoreSlim(3);
        return await Task.WhenAll(targets.Select(async target =>
        {
            await limit.WaitAsync(token);
            try { return await RunOne(target.Member, target.Item); }
            finally { limit.Release(); }
        }));
    }

    private static MemberResult CreateResult(ProjectMember member, OperationOutcome? outcome) =>
        outcome?.Output.StartsWith(SkipMarker, StringComparison.Ordinal) == true
            ? new MemberResult(member, true, null, null, true, outcome.Output[SkipMarker.Length..])
            : new MemberResult(member, true, outcome, null, false, null);
}
