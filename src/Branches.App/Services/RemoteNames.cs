namespace Branches.App.Services;

public static class RemoteNames
{
    /// <summary>Splits "origin/feature/x" into remote and branch using the longest matching remote name.</summary>
    public static (string Remote, string Branch)? Split(string name, IReadOnlyList<string> remotes)
    {
        var remote = remotes.Where(r => name.StartsWith(r + "/", StringComparison.Ordinal)).OrderByDescending(r => r.Length).FirstOrDefault();
        return remote is null ? null : (remote, name[(remote.Length + 1)..]);
    }
}
