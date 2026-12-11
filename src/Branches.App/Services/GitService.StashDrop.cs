using System.Text;
using Branches.App.Git;
using Branches.App.Localization;

namespace Branches.App.Services;

public sealed partial class GitService
{
    // Git's drop command works with an ordinal, so run it only against an isolated copy of the reference store.
    // The live store is updated only if its generation still matches the copy used to resolve the selected OID.
    public async Task DropStashAsync(string path, string hash, CancellationToken cancellationToken = default)
    {
        RequireHash(hash);
        var failure = L.T("git.failedDropStash");
        var common = await ReadGitPathAsync(["--git-common-dir"]);
        var objects = await ReadGitPathAsync(["--git-path", "objects"]);
        var refFormat = (await RequireAsync(path, ["rev-parse", "--show-ref-format"], failure, cancellationToken)).StandardOutput.Trim();
        var reftable = refFormat switch
        {
            "reftable" => true,
            // Older Git treats this rev-parse query as a literal. Those versions use the files backend.
            "files" or "--show-ref-format" => false,
            _ => throw new InvalidOperationException(failure)
        };
        var objectFormat = (await RequireAsync(path, ["rev-parse", "--show-object-format"], failure, cancellationToken)).StandardOutput.Trim();
        if (objectFormat is not ("sha1" or "sha256")) throw new InvalidOperationException(failure);
        var sharedConfig = await RunAsync(path, ["config", "--get", "core.sharedRepository"], _timeout, cancellationToken);
        if (!IsQuietMissing(sharedConfig)) Check(sharedConfig, failure);

        for (var attempt = 0; attempt < 3; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = "branches-stash-drop-" + Guid.NewGuid().ToString("N");
            var scratch = Path.Combine(common.Host, name);
            var nativeScratch = common.Native.TrimEnd('/') + "/" + name;
            var scratchGit = Path.Combine(scratch, ".git");
            var liveGeneration = reftable ? "reftable/tables.list" : "logs/refs/stash";
            var generationPath = Path.Combine(common.Host, liveGeneration);
            var keepRecovery = false;
            try
            {
                var original = await ReadGitFileAsync(generationPath, cancellationToken);
                if (original is null || original.Length == 0) throw new InvalidOperationException(L.T("stash.selectionChanged"));
                var top = await ReadStashTipAsync(path, [], cancellationToken);
                if (top is null) throw new InvalidOperationException(L.T("stash.selectionChanged"));

                Directory.CreateDirectory(scratch);
                string[] scope = ["-C", nativeScratch, "-c", "core.hooksPath=" + nativeScratch + "/no-hooks",
                    "-c", "hook.reference-transaction.enabled=false"];
                List<string> init = [.. scope, "-c", "init.defaultRefFormat=files", "init", "--quiet",
                    "--template=", "--initial-branch=branches-scratch", "--object-format=" + objectFormat];
                if (refFormat is "files" or "reftable") init.Add("--ref-format=" + refFormat);
                if (sharedConfig.Success) init.Add("--shared=" + sharedConfig.StandardOutput.Trim());
                await RequireAsync(path, init, failure, cancellationToken);
                await WriteAlternateAsync(scratchGit, objects.Native, cancellationToken);

                var privateGeneration = Path.Combine(scratchGit, liveGeneration);
                try
                {
                    if (reftable)
                    {
                        foreach (var table in ReadStashTableNames(original))
                            await CopyStashTableAsync(Path.Combine(common.Host, "reftable", table),
                                Path.Combine(scratchGit, "reftable", table), cancellationToken);
                    }
                    else
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(privateGeneration)!);
                        await File.WriteAllTextAsync(Path.Combine(scratchGit, "refs", "stash"), top + "\n", cancellationToken);
                    }
                }
                catch (FileNotFoundException)
                {
                    // An intervening native reftable compaction may retire files from the captured list.
                    if (!await GitFileMatchesAsync(generationPath, original, cancellationToken)) continue;
                    throw;
                }
                await File.WriteAllBytesAsync(privateGeneration, original, cancellationToken);

                var entries = await ReadStashesAsync(path, scope, cancellationToken);
                if (entries.FirstOrDefault()?.Hash != top)
                {
                    if (!await GitFileMatchesAsync(generationPath, original, cancellationToken) ||
                        top != await ReadStashTipAsync(path, [], cancellationToken)) continue;
                    throw new InvalidOperationException(L.T("stash.selectionChanged"));
                }
                var selected = SelectStash(entries, hash);
                await RequireAsync(path, [.. scope, "stash", "drop", $"refs/stash@{{{selected.Index}}}"], failure, cancellationToken);

                var nextTip = await ReadStashTipAsync(path, scope, cancellationToken);
                if (nextTip is null)
                {
                    if (await DeleteLastStashAsync(path, generationPath, original, top, cancellationToken)) return;
                }
                else if (reftable)
                {
                    if (await PublishStashTablesAsync(generationPath, privateGeneration, original, cancellationToken)) return;
                }
                else
                {
                    var updated = await File.ReadAllBytesAsync(privateGeneration, cancellationToken);
                    await File.WriteAllBytesAsync(Path.Combine(scratch, "original-log"), original, cancellationToken);
                    await File.WriteAllTextAsync(Path.Combine(scratch, "original-tip"), top + "\n", cancellationToken);
                    try
                    {
                        if (await PublishStashLogAsync(path, common.Host, generationPath, Path.Combine(scratchGit, "refs", "stash"),
                            original, updated, top, nextTip,
                            cancellationToken)) return;
                    }
                    catch (StashPublicationException ex)
                    {
                        keepRecovery = true;
                        throw new IOException(L.T("stash.dropRecovery", scratch), ex);
                    }
                }
            }
            finally
            {
                if (!keepRecovery)
                {
                    try { Directory.Delete(scratch, recursive: true); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        throw new InvalidOperationException(L.T("stash.selectionChanged"));

        async Task<(string Host, string Native)> ReadGitPathAsync(string[] query)
        {
            var result = await RequireAsync(path, ["rev-parse", "--path-format=absolute", .. query], failure, cancellationToken);
            var native = GitRecords.RemoveFinalLineFeed(result.StandardOutput);
            return (ToWindowsPath(path, native), native);
        }
    }

    private async Task<string?> ReadStashTipAsync(string path, string[] scope, CancellationToken token)
    {
        const string reference = "refs/stash";
        var failure = L.T("git.failedDropStash");
        var symbolic = await RunAsync(path, [.. scope, "symbolic-ref", "--quiet", reference], _timeout, token);
        if (!IsQuietMissing(symbolic))
        {
            Check(symbolic, failure);
            throw new InvalidOperationException(failure);
        }
        var found = await RunAsync(path, [.. scope, "rev-parse", "--verify", "--quiet", reference], _timeout, token);
        if (IsQuietMissing(found)) return null;
        Check(found, failure);
        var value = found.StandardOutput.Trim();
        RequireHash(value);
        if (value.Length is not (40 or 64)) throw new InvalidOperationException(failure);
        return value;
    }

    private static bool IsQuietMissing(Models.GitResult result) =>
        !result.Success && !result.TimedOut && result.ExitCode == 1 && result.StandardError.Length == 0;

    private static async Task WriteAlternateAsync(string directory, string objects, CancellationToken token)
    {
        var info = Path.Combine(directory, "objects", "info");
        Directory.CreateDirectory(info);
        // Git permits C-quoted entries. Preserve literal newlines and quotes in the repository path.
        var quoted = objects.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal).Replace("\r", "\\r", StringComparison.Ordinal);
        await File.WriteAllTextAsync(Path.Combine(info, "alternates"), "\"" + quoted + "\"\n", token);
    }

    private async Task<bool> DeleteLastStashAsync(string path, string generation, byte[] original, string top, CancellationToken token)
    {
        if (!await GitFileMatchesAsync(generation, original, token)) return false;
        var authorized = false;
        // Let Git delete packed refs and run its configured hooks. Confirm the generation while its locks are held.
        var result = await _runnerFor(path).RunPreparedReferenceTransactionAsync(path, $"delete refs/stash {top}\n",
            async checkToken => authorized = await GitFileMatchesAsync(generation, original, checkToken),
            LongTimeout, token);
        if (!result.Success && !result.TimedOut && !authorized && !await GitFileMatchesAsync(generation, original, token)) return false;
        Check(result, L.T("git.failedDropStash"));
        return authorized;
    }

    private async Task<bool> PublishStashLogAsync(string path, string common, string journal, string privateReference, byte[] original, byte[] updated,
        string top, string next, CancellationToken token)
    {
        var reference = Path.Combine(common, "refs", "stash");
        await using var referenceLock = new GitFileLock(reference);
        await using var logLock = new GitFileLock(journal);
        if (top != await ReadStashTipAsync(path, [], token) || !await GitFileMatchesAsync(journal, original, token)) return false;

        if (top != next) await referenceLock.PrepareAsync(Encoding.ASCII.GetBytes(next + "\n"), token, privateReference);
        await logLock.PrepareAsync(updated, token);
        if (!await GitFileMatchesAsync(journal, original, token)) return false;
        token.ThrowIfCancellationRequested();
        logLock.Publish();
        if (top == next) return true;
        try { referenceLock.Publish(); }
        catch (Exception versionError) when (versionError is IOException or UnauthorizedAccessException)
        {
            // Git's files backend updates two paths. Restore the original log while still holding the ref lock.
            try
            {
                await using var recovery = new GitFileLock(journal);
                if (!await GitFileMatchesAsync(journal, updated, CancellationToken.None))
                    throw new IOException(L.T("stash.selectionChanged"));
                await recovery.PrepareAsync(original, CancellationToken.None);
                recovery.Publish();
            }
            catch (Exception restoreError) when (restoreError is IOException or UnauthorizedAccessException)
            {
                throw new StashPublicationException(new AggregateException(versionError, restoreError));
            }
            throw;
        }
        return true;
    }

    private async Task<bool> PublishStashTablesAsync(string stack, string replacement, byte[] original, CancellationToken token)
    {
        var updated = await File.ReadAllBytesAsync(replacement, token);
        var currentTables = ReadStashTableNames(original).ToHashSet(StringComparer.Ordinal);
        var nextTables = ReadStashTableNames(updated);
        var created = new List<string>();
        await using var tableLock = new GitFileLock(stack);
        if (!await GitFileMatchesAsync(stack, original, token)) return false;

        var published = false;
        try
        {
            foreach (var name in nextTables.Where(name => !currentTables.Contains(name)))
            {
                var source = Path.Combine(Path.GetDirectoryName(replacement)!, name);
                var destination = Path.Combine(Path.GetDirectoryName(stack)!, name);
                await CopyStashTableAsync(source, destination, token, created);
            }
            await tableLock.PrepareAsync(updated, token);
            token.ThrowIfCancellationRequested();
            tableLock.Publish();
            published = true;
            // Tables retired by this generation may still be open in another Git reader. Git owns their later cleanup.
            return true;
        }
        finally
        {
            if (!published)
                foreach (var createdTable in created) File.Delete(createdTable);
        }
    }

    private static string[] ReadStashTableNames(byte[] data)
    {
        var tables = Encoding.ASCII.GetString(data).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (tables.Length == 0 || tables.Any(name => !name.EndsWith(".ref", StringComparison.Ordinal) ||
            !name.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-')) || tables.Distinct(StringComparer.Ordinal).Count() != tables.Length)
            throw new InvalidOperationException(L.T("git.failedDropStash"));
        return tables;
    }

    private static async Task CopyStashTableAsync(string source, string destination, CancellationToken token,
        List<string>? created = null)
    {
        await using var input = File.Open(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        await using var output = File.Open(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        created?.Add(destination);
        await input.CopyToAsync(output, token);
        output.Flush(flushToDisk: created is not null);
        if (created is not null && !OperatingSystem.IsWindows()) File.SetUnixFileMode(destination, File.GetUnixFileMode(source));
    }

    private sealed class StashPublicationException(Exception cause) : IOException(cause.Message, cause);

    private sealed class GitFileLock(string target) : IAsyncDisposable
    {
        private readonly FileStream _stream = File.Open(target + ".lock", FileMode.CreateNew, FileAccess.Write, FileShare.None);
        private bool _published;

        public async Task PrepareAsync(byte[] contents, CancellationToken token, string? fallbackMode = null)
        {
            if (!OperatingSystem.IsWindows() && (File.Exists(target) ? target : fallbackMode) is { } modeSource)
                File.SetUnixFileMode(_stream.Name, File.GetUnixFileMode(modeSource));
            await _stream.WriteAsync(contents, token);
            _stream.Flush(flushToDisk: true);
            _stream.Dispose();
        }

        public void Publish()
        {
            File.Move(_stream.Name, target, overwrite: true);
            _published = true;
        }

        public async ValueTask DisposeAsync()
        {
            await _stream.DisposeAsync();
            if (!_published) File.Delete(_stream.Name);
        }
    }
}
