using Branches.App.Git;
using Branches.App.Localization;
using Branches.App.Models;

namespace Branches.App.Services;

public sealed partial class GitService
{
    public async Task<TrackingCheckoutState> ReadTrackingCheckoutStateAsync(string path, string localName,
        CancellationToken cancellationToken = default)
    {
        var state = await GetStateAsync(path, cancellationToken);
        var config = await ReadCheckoutConfigurationAsync(path, localName, cancellationToken);
        var branch = state.Branches.FirstOrDefault(entry => entry.Kind == BranchKind.Local && entry.Name == localName);
        var reflog = branch is null ? null : await RequireAsync(path,
            ["reflog", "show", "--date=raw", "--format=%H%x00%gD%x00%gs", "-2", branch.FullRef, "--"],
            L.T("project.trackingCheckoutChanged", localName), cancellationToken);
        return new(state, config, reflog?.StandardOutput);
    }

    public async Task RemoveCreatedTrackingBranchAsync(string path, string name, string expectedTip, TrackingCheckoutState before,
        TrackingCheckoutState after, CancellationToken cancellationToken = default)
    {
        await RequireValidNameAsync(path, name, cancellationToken);
        RequireHash(expectedTip);
        var changed = L.T("project.trackingCheckoutChanged", name);
        if (before.LocalBranch(name) is not null || after.LocalBranch(name)?.Tip != expectedTip)
            throw new InvalidOperationException(changed);

        var result = await RequireAsync(path, ["rev-parse", "--path-format=absolute", "--git-path", "config"], changed, cancellationToken);
        var nativeConfig = GitRecords.RemoveFinalLineFeed(result.StandardOutput);
        var config = ToWindowsPath(path, nativeConfig);
        if ((File.GetAttributes(config) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException(changed);

        var files = new CheckoutRollbackFiles(config);
        using var lease = files.OpenLease();
        var journal = files.Start(name, expectedTip);
        var copy = files.Prepared(journal);
        var nativeCopy = nativeConfig[..(nativeConfig.LastIndexOf('/') + 1)] + Path.GetFileName(copy);
        var keepRecovery = false;
        try
        {
            var original = CheckoutConfigSnapshot.Read(config);
            var actualConfig = await ReadCheckoutConfigurationAsync(path, name, cancellationToken);
            if (!actualConfig.SequenceEqual(after.Configuration))
                throw new InvalidOperationException(changed);

            var configChanged = !before.Configuration.SequenceEqual(after.Configuration);
            CheckoutConfigSnapshot? prepared = null;
            if (configChanged)
            {
                File.Copy(config, copy);
                await RestoreCheckoutConfigurationAsync(path, nativeCopy, before.Configuration, after.Configuration, changed, cancellationToken);
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(copy, File.GetUnixFileMode(config));
                using (var staged = WorkingTreeFile.OpenForEdit(copy)) staged.Flush(flushToDisk: true);
                prepared = CheckoutConfigSnapshot.Read(copy);
            }

            var actual = await ReadTrackingCheckoutStateAsync(path, name, cancellationToken);
            if (actual.LocalBranch(name) is not { IsCurrent: false, WorktreePath: null } candidate || candidate.Tip != expectedTip ||
                actual.LocalReflog != after.LocalReflog)
                throw new InvalidOperationException(changed);

            // A symbolic ref can resolve to the expected OID but is not the branch we created.
            var symbolic = await RunAsync(path, ["symbolic-ref", "--quiet", "--no-recurse", candidate.FullRef], _timeout, cancellationToken);
            if (symbolic.ExitCode != 1 || symbolic.TimedOut || symbolic.OutputTruncated || symbolic.StandardError.Length != 0)
                throw new InvalidOperationException(changed);

            cancellationToken.ThrowIfCancellationRequested();
            // Arm recovery only after Git has locked the expected ref and accepted the deletion.
            Exception? preparationError = null;
            var deletion = await _runnerFor(path).RunPreparedReferenceTransactionAsync(path,
                $"delete {candidate.FullRef} {expectedTip}\n", _ =>
                {
                    try
                    {
                        if (CheckoutConfigSnapshot.Read(config) != original) throw new InvalidOperationException(changed);
                        if (prepared is not null)
                        {
                            journal = journal with { OriginalConfig = original, PreparedConfig = prepared };
                            files.Write(journal);
                            keepRecovery = true;
                        }
                        return Task.FromResult(true);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
                    {
                        preparationError = error;
                        return Task.FromResult(false);
                    }
                }, _timeout, CancellationToken.None);
            if (preparationError is not null) throw preparationError;
            Check(deletion, changed);
            if (configChanged)
            {
                try
                {
                    await PublishTrackingCheckoutConfigAsync(path, files, journal, CancellationToken.None);
                    keepRecovery = false;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    throw new IOException(L.T("project.trackingCheckoutConfigPublishFailed", name, copy) + "\n" + error.Message, error);
                }
            }
        }
        finally
        {
            if (!keepRecovery)
            {
                try { files.Complete(journal); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { AppLog.Write(error); }
            }
        }
    }

    private async Task<IReadOnlyList<KeyValuePair<string, string?>>> ReadCheckoutConfigurationAsync(string path, string name,
        CancellationToken token)
    {
        var config = await RunAsync(path, ["config", "--local", "--no-includes", "--null", "--get-regexp", @"^branch\."], _timeout, token);
        if (!config.Success && (config.ExitCode != 1 || config.TimedOut || config.OutputTruncated || config.StandardError.Length != 0))
            throw new GitOperationException(L.T("project.trackingCheckoutChanged", name), config);

        var section = "branch." + name;
        var entries = new List<KeyValuePair<string, string?>>();
        foreach (var record in config.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var lineBreak = record.IndexOf('\n');
            var key = lineBreak < 0 ? record : record[..lineBreak];
            var dot = key.LastIndexOf('.');
            if (dot > 0 && key[..dot] == section)
                entries.Add(new(key, lineBreak < 0 ? null : record[(lineBreak + 1)..]));
        }
        return entries.OrderBy(entry => entry.Key, StringComparer.Ordinal).ToList();
    }

    private async Task RestoreCheckoutConfigurationAsync(string path, string nativeCopy, IReadOnlyList<KeyValuePair<string, string?>> before,
        IReadOnlyList<KeyValuePair<string, string?>> after, string failure, CancellationToken token)
    {
        var previous = before.ToLookup(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
        var current = after.ToLookup(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
        foreach (var key in previous.Select(group => group.Key).Union(current.Select(group => group.Key)))
        {
            if (current[key].SequenceEqual(previous[key])) continue;

            // These are the only variables Git switch --track can change. Other edits belong to the user.
            var setting = key[(key.LastIndexOf('.') + 1)..];
            if (setting is not ("remote" or "merge" or "rebase") || previous[key].Any(value => value is null))
                throw new InvalidOperationException(failure);
            if (current.Contains(key)) await RequireAsync(path, ["config", "--file", nativeCopy, "--unset-all", "--", key], failure, token);
            foreach (var value in previous[key])
                await RequireAsync(path, ["config", "--file", nativeCopy, "--add", "--", key, value!], failure, token);
        }
    }
}
