using Branches.App.Git;

namespace Branches.App.Services;

public sealed partial class GitService
{
    private enum RegistrationPolicy { RequireMatchingPaths, KeepCurrentNames, ReadRemainingNames }

    private sealed class SubmoduleConfig(GitService git, string root, string failure)
    {
        private const string SubmodulePathPattern = @"^submodule\..*\.path$";

        public async Task<(Dictionary<string, string> Source, Dictionary<string, string> Destination)?> ReadMappingsAsync(
            bool hasFile, CommitIndexStatus indexed, CommitIndexEntry sourceModules, CommitIndexEntry targetModules,
            RegistrationPolicy policy, CancellationToken token)
        {
            string[]? live;
            if (hasFile)
                live = await ReadPathsAsync("--file", SubmoduleRegistrationFile, token);
            else
            {
                // An unmerged .gitmodules has no stage-zero registration.
                if (indexed.Flag == 'M') return null;
                var entry = indexed.Entry.Mode is null ? sourceModules : indexed.Entry;
                if (entry.Mode is not ("100644" or "100755")) return null;
                live = await ReadPathsAsync("--blob", entry.ObjectId, token);
            }
            if (live is null) return null;

            if (policy == RegistrationPolicy.RequireMatchingPaths)
            {
                // A forced update reloads .gitmodules. Compare all records independent of order and line endings.
                var committed = await ReadPathsAsync("--blob", targetModules.ObjectId, token);
                if (committed is null || !live.Order(StringComparer.Ordinal).SequenceEqual(
                    committed.Order(StringComparer.Ordinal), StringComparer.Ordinal)) return null;
            }

            if (ReadSubmoduleNames(live) is not { } original) return null;
            if (policy != RegistrationPolicy.ReadRemainingNames) return (original, original);
            if (targetModules.Mode is not (null or "100644" or "100755")) return null;
            var remaining = targetModules.Mode is null ? null : await ReadPathsAsync("--blob", targetModules.ObjectId, token);
            return ReadSubmoduleNames(remaining ?? []) is { } destination ? (original, destination) : null;
        }

        public async Task<string[]?> ReadPathsAsync(string sourceKind, string location, CancellationToken checkToken)
        {
            var records = await OptionalConfigAsync(["--null", sourceKind, location, "--get-regexp", SubmodulePathPattern], checkToken);
            return records?.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        }

        public Task<string?> ActivePathsAsync(CancellationToken token) =>
            OptionalConfigAsync(["--null", "--get-all", "submodule.active"], token);

        public Task<string?> ActiveFlagAsync(string name, CancellationToken token) =>
            OptionalConfigAsync(["--type=bool", "--get", $"submodule.{name}.active"], token);

        public async Task<bool> HasUrlAsync(string name, CancellationToken token) =>
            await OptionalConfigAsync(["--null", "--get", $"submodule.{name}.url"], token) is not null;

        public Task<string?> ReadSettingsAsync(CancellationToken checkToken) =>
            OptionalConfigAsync(["--null", "--get-regexp", @"^submodule\.(active|recurse|.*\.(active|url))$"], checkToken);

        private async Task<string?> OptionalConfigAsync(string[] arguments, CancellationToken checkToken)
        {
            var result = await git.RunAsync(root, ["config", .. arguments], git._timeout, checkToken);
            if (IsQuietMissing(result)) return null;
            Check(result, failure);
            return result.StandardOutput;
        }
    }

    private static Dictionary<string, string>? ReadSubmoduleNames(IEnumerable<string> records)
    {
        const string prefix = "submodule.";
        const string suffix = ".path";
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var record in records)
        {
            var separator = record.IndexOf('\n');
            if (separator <= prefix.Length + suffix.Length ||
                !names.TryAdd(record[(separator + 1)..], record[prefix.Length..(separator - suffix.Length)])) return null;
        }
        return names;
    }
}
