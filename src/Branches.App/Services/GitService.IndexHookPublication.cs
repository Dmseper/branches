using Branches.App.Models;

namespace Branches.App.Services;

public sealed partial class GitService
{
    private async Task RunIndexHookThenPublishRefsAsync(string root, string index, string originalIndex, string preparedIndex,
        string scratch, (string? Commit, string Reference) source, string failure, Func<Task> publishRefs)
    {
        var token = CancellationToken.None;
        try
        {
            // Git has installed and unlocked the index at this point but has yet to move HEAD.
            // Unpack-trees calls post-index-change with worktree updated and sparse bits not refreshed explicitly.
            var hook = await RunAsync(root, ["hook", "run", "--ignore-missing", "post-index-change", "--", "1", "0"],
                LongTimeout, token);
            if (hook.TimedOut || hook.OutputTruncated) Check(hook, failure);
        }
        catch (Exception error) when (error is GitOperationException or IOException or UnauthorizedAccessException
            or InvalidOperationException or OperationCanceledException)
        {
            // An interrupted hook may have started other processes. Leave its state and our backups untouched.
            throw new SwitchPublicationUncertainException(scratch, error);
        }

        try { await publishRefs(); }
        catch (Exception error) when (error is not SwitchPublicationUncertainException &&
            error is (GitOperationException or IOException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException))
        {
            try
            {
                if (await ReadCommitTargetAsync(root, token) != source) throw CheckoutWorktreeChanged();
                // A hook can stage changes independently. Restore only the index we installed ourselves.
                await RestoreSwitchIndexAsync(index, originalIndex, preparedIndex);
            }
            catch (Exception restore) when (restore is GitOperationException or IOException or UnauthorizedAccessException
                or InvalidOperationException or OperationCanceledException)
            {
                throw new SwitchPublicationUncertainException(scratch, new AggregateException(error, restore));
            }
            throw;
        }
    }
}
