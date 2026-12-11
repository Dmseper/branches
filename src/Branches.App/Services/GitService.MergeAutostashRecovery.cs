using System.Globalization;
using System.Text;
using Branches.App.Git;
using Branches.App.Localization;
using Branches.App.Models;

namespace Branches.App.Services;

public sealed partial class GitService
{
    private const string MergeAutostashRefPrefix = "refs/branches/merge-autostash/";
    private const string MergeAutostashOperationPrefix = MergeFolder + "-operation-";
    private const string MergeAutostashShelfPrefix = "merge-autostash-";

    private sealed record MergeAutostashPin(string Operation, string ObjectId, DateTimeOffset Date, string Base, string Index)
    {
        public string ShelfId => MergeAutostashShelfPrefix + Operation[MergeAutostashOperationPrefix.Length..] + "-" + ObjectId;
    }

    private async Task AddRecoveredMergeAutostashesAsync(string path, List<ShelfEntry> shelves, CancellationToken token)
    {
        var pins = await ReadMergeAutostashPinsAsync(path, MergeAutostashRefPrefix, token);
        if (pins.Count == 0) return;
        var common = await GetMergeAutostashCommonDirectoryAsync(path, token);
        var saved = (await ReadStashesAsync(path, [], token)).Select(entry => entry.Hash).ToHashSet(StringComparer.Ordinal);
        foreach (var pin in pins)
        {
            if (saved.Contains(pin.ObjectId) || !TryOpenMergeAutostashLease(common, pin.Operation, create: false, out var lease)) continue;
            using (lease)
            {
                // A publisher may have finished between ref enumeration and acquiring its lease.
                var current = await ReadMergeAutostashPinsAsync(path, MergeAutostashRefPrefix + pin.Operation, token);
                if (!current.Any(candidate => candidate.Operation == pin.Operation && candidate.ObjectId == pin.ObjectId)) continue;
                var working = await ReadCheckoutTreeChangesAsync(path, pin.Base, pin.ObjectId, token);
                var staged = await ReadCheckoutTreeChangesAsync(path, pin.Base, pin.Index, token);
                shelves.Add(new ShelfEntry(pin.ShelfId, L.T("stash.recoveredMergeAutostash"), pin.Date,
                    working.Concat(staged).Select(change => change.Path).Distinct(StringComparer.Ordinal).ToArray(), pin.Base));
            }
        }
    }

    private async Task<List<MergeAutostashPin>> ReadMergeAutostashPinsAsync(string path, string prefix, CancellationToken token)
    {
        var result = await RequireAsync(path,
            ["for-each-ref", "--format=%(refname)%00%(objectname)%00%(objecttype)%00%(committerdate:unix)%00%(parent)%00%(symref)", prefix],
            L.T("git.failedReadStashes"), token);
        var pins = new List<MergeAutostashPin>();
        foreach (var line in result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = line.Split('\0');
            if (fields.Length != 6 || fields[2] != "commit" || fields[5].Length != 0 ||
                !fields[0].StartsWith(MergeAutostashRefPrefix + MergeAutostashOperationPrefix, StringComparison.Ordinal) ||
                !Guid.TryParseExact(fields[0].AsSpan(MergeAutostashRefPrefix.Length + MergeAutostashOperationPrefix.Length), "N", out _) ||
                !IsFullMergeAutostashHash(fields[1]) ||
                !long.TryParse(fields[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) ||
                seconds is < -62135596800 or > 253402300799)
                continue;
            var parents = fields[4].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parents.Length != 2 || parents.Any(parent => !IsFullMergeAutostashHash(parent))) continue;
            pins.Add(new(fields[0][MergeAutostashRefPrefix.Length..], fields[1], DateTimeOffset.FromUnixTimeSeconds(seconds), parents[0], parents[1]));
        }
        return pins;
    }

    private async Task TransferSavedAutostashAsync(IGitRunner runner, string root, string commonDirectory, bool reftable,
        string recovery, string stash, string failure)
    {
        // Git uses a different reflog message for the stash. Keep a reference from the merge
        // transaction until a second native transaction moves it into the normal stash stack.
        var none = CancellationToken.None;
        var absent = new string('0', stash.Length);
        var stack = Path.Combine(commonDirectory, "reftable", "tables.list");
        var looseStash = Path.Combine(commonDirectory, MergeStashRef);
        try
        {
            for (var attempt = 0; attempt < 3; attempt++)
            {
                var generation = reftable ? await File.ReadAllBytesAsync(stack, none) : null;
                var tip = await ReadStashTipAsync(root, [], none);
                var transfer = await runner.RunPreparedReferenceTransactionAsync(root,
                    $"update {MergeStashRef} {stash} {tip ?? absent}\ndelete {recovery} {stash}\n",
                    checkToken => MatchesMergeAutostashReferenceAsync(stack, generation, looseStash, tip, checkToken),
                    LongTimeout, none, reflogMessage: "autostash", createReflog: true);
                if (transfer is { Success: true, StandardOutput: "commit: ok" }) return;
                if (transfer is { Success: true, StandardOutput: "abort: ok" }) continue;
                if (await ReadExactMergeRefAsync(root, recovery, failure, none) is null)
                {
                    var log = await RunAsync(root, ["reflog", "--format=%H", MergeStashRef], _timeout, none);
                    if (log.Success && log.StandardOutput.Split('\n').Any(hash => hash.TrimEnd('\r') == stash)) return;
                    Check(transfer, failure);
                }
                if (tip == await ReadStashTipAsync(root, [], none)) Check(transfer, failure);
            }
            throw CheckoutWorktreeChanged();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or
            GitOperationException or OperationCanceledException)
        {
            throw new IOException(L.T("git.mergeAutostashRecovery", recovery), error);
        }
    }

    private static bool IsFullMergeAutostashHash(string value) => value.Length is 40 or 64 && HashPattern.IsMatch(value);

    private static bool TryParseMergeAutostashShelf(string id, out string operation, out string snapshot)
    {
        operation = "";
        snapshot = "";
        var separator = MergeAutostashShelfPrefix.Length + 32;
        if (!id.StartsWith(MergeAutostashShelfPrefix, StringComparison.Ordinal) || id.Length <= separator || id[separator] != '-' ||
            !Guid.TryParseExact(id.AsSpan(MergeAutostashShelfPrefix.Length, 32), "N", out _) ||
            !IsFullMergeAutostashHash(id[(separator + 1)..])) return false;
        operation = MergeAutostashOperationPrefix + id[MergeAutostashShelfPrefix.Length..separator];
        snapshot = id[(separator + 1)..];
        return true;
    }

    private async Task<string> GetMergeAutostashCommonDirectoryAsync(string path, CancellationToken token)
    {
        var result = await RequireAsync(path, ["rev-parse", "--path-format=absolute", "--git-common-dir"], L.T("git.failedReadStashes"), token);
        return ToWindowsPath(path, GitRecords.RemoveFinalLineFeed(result.StandardOutput));
    }

    private static string MergeAutostashLeasePath(string common, string operation) => Path.Combine(common, operation + ".lease");

    private static bool TryOpenMergeAutostashLease(string common, string operation, bool create, out FileStream? lease)
    {
        var file = MergeAutostashLeasePath(common, operation);
        lease = null;
        try
        {
            if (!Path.Exists(file))
            {
                // A recovery ref written before leases were introduced is readable without creating a file.
                if (!create) return true;
                try { lease = WorkingTreeFile.CreatePrivate(file); return true; }
                catch (IOException) when (File.Exists(file)) { }
            }
            if (!WorkingTreeFile.IsRegular(file)) return false;
            lease = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (FileNotFoundException) when (!create) { return true; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private async Task RequireRetainedMergeAutostashAsync(string path, string id, string operation, string snapshot, CancellationToken token)
    {
        var pins = await ReadMergeAutostashPinsAsync(path, MergeAutostashRefPrefix + operation, token);
        if (!pins.Any(pin => pin.Operation == operation && pin.ObjectId == snapshot) ||
            (await ReadStashesAsync(path, [], token)).Any(stash => stash.Hash == snapshot))
            throw new InvalidOperationException(L.T("stash.shelfNotFound", id));
    }

    private async Task<OperationOutcome> RestoreMergeAutostashAsync(string path, string id, string operation, string snapshot,
        bool remove, CancellationToken token)
    {
        var common = await GetMergeAutostashCommonDirectoryAsync(path, token);
        if (!TryOpenMergeAutostashLease(common, operation, create: true, out var lease))
            throw new InvalidOperationException(L.T("stash.shelfNotFound", id));
        OperationOutcome outcome;
        using (lease)
        {
            await RequireRetainedMergeAutostashAsync(path, id, operation, snapshot, token);
            outcome = await ApplyShelfSnapshotWithPublicationAsync(path, id, snapshot, ["--index"], token);
            if (remove && !outcome.HasConflicts)
                await DeleteRetainedMergeAutostashRefAsync(path, common, id, operation, snapshot, CancellationToken.None);
        }
        if (remove && !outcome.HasConflicts) DeleteMergeAutostashLease(common, operation);
        return outcome;
    }

    private async Task DeleteMergeAutostashAsync(string path, string id, string operation, string snapshot, CancellationToken token)
    {
        var common = await GetMergeAutostashCommonDirectoryAsync(path, token);
        if (!TryOpenMergeAutostashLease(common, operation, create: true, out var lease))
            throw new InvalidOperationException(L.T("stash.shelfNotFound", id));
        using (lease)
            await DeleteRetainedMergeAutostashRefAsync(path, common, id, operation, snapshot, token);
        DeleteMergeAutostashLease(common, operation);
    }

    private async Task DeleteRetainedMergeAutostashRefAsync(string path, string common, string id, string operation,
        string snapshot, CancellationToken token)
    {
        var tables = Path.Combine(common, "reftable", "tables.list");
        var reftable = (await RequireAsync(path, ["rev-parse", "--show-ref-format"], L.T("git.failedReadStashes"), token))
            .StandardOutput.Trim() == "reftable";
        var generation = reftable ? await File.ReadAllBytesAsync(tables, token) : null;
        await RequireRetainedMergeAutostashAsync(path, id, operation, snapshot, token);
        var reference = MergeAutostashRefPrefix + operation;
        var loose = Path.Combine(common, reference);
        var result = await _runnerFor(path).RunPreparedReferenceTransactionAsync(path, $"delete {reference} {snapshot}\n", checkToken =>
            MatchesMergeAutostashReferenceAsync(tables, generation, loose, snapshot, checkToken), LongTimeout, token);
        if (result is not { Success: true, StandardOutput: "commit: ok" })
            throw new InvalidOperationException(L.T("stash.shelfNotFound", id));
    }

    // The resolved OID alone cannot distinguish a direct reference from a symbolic one.
    private static async Task<bool> MatchesMergeAutostashReferenceAsync(string tables, byte[]? generation, string loose,
        string? expected, CancellationToken token)
    {
        if (generation is not null) return await GitFileMatchesAsync(tables, generation, token);
        if (new FileInfo(loose).LinkTarget is not null) return false;
        var bytes = await ReadGitFileAsync(loose, token);
        return bytes is null || Encoding.ASCII.GetString(bytes).TrimEnd() == expected;
    }

    private static void DeleteMergeAutostashLease(string common, string operation)
    {
        try { File.Delete(MergeAutostashLeasePath(common, operation)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { AppLog.Write(error); }
    }
}
