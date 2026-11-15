using System.Text.RegularExpressions;

namespace Branches.App.Services;

/// <summary>
/// Builds a commit URL in the hosting provider's web interface from a remote URL (View in Browser):
/// <c>git@github.com:owner/repo.git</c> → <c>https://github.com/owner/repo/commit/&lt;hash&gt;</c>. GitLab — <c>/-/commit/</c>,
/// Bitbucket uses <c>/commits/</c>. Local paths and unrecognized URLs return null.
/// </summary>
public static partial class CommitWebUrl
{
    public static string? Build(string? remoteUrl, string hash)
    {
        if (string.IsNullOrWhiteSpace(remoteUrl) || !HashPattern().IsMatch(hash)) return null;
        var url = remoteUrl.Trim();
        string host, repoPath;

        if (ScpPattern().Match(url) is { Success: true } scp)
        {
            // git@host:owner/repo.git
            host = scp.Groups["host"].Value;
            repoPath = scp.Groups["path"].Value;
        }
        else if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" or "ssh" or "git")
        {
            host = uri.Host;
            repoPath = uri.AbsolutePath;
        }
        else return null;

        repoPath = repoPath.Trim('/');
        if (repoPath.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) repoPath = repoPath[..^4];
        // Azure DevOps over SSH: ssh.dev.azure.com:v3/org/project/repo → dev.azure.com/org/project/_git/repo.
        if (host.Equals("ssh.dev.azure.com", StringComparison.OrdinalIgnoreCase) && repoPath.StartsWith("v3/", StringComparison.Ordinal))
        {
            var parts = repoPath[3..].Split('/');
            if (parts.Length != 3) return null;
            return $"https://dev.azure.com/{parts[0]}/{parts[1]}/_git/{parts[2]}/commit/{hash}";
        }
        if (repoPath.Length == 0 || host.Length == 0) return null;

        var commitPath = host.Contains("gitlab", StringComparison.OrdinalIgnoreCase) ? "-/commit"
            : host.Contains("bitbucket", StringComparison.OrdinalIgnoreCase) ? "commits"
            : "commit";
        return $"https://{host}/{repoPath}/{commitPath}/{hash}";
    }

    // The host must have more than one letter: "C:/repo" is a Windows path rather than an scp address.
    [GeneratedRegex(@"^(?:[\w.-]+@)?(?<host>[\w.-]{2,}):(?!//)(?<path>[^\\]+)$")]
    private static partial Regex ScpPattern();

    [GeneratedRegex("^[0-9a-fA-F]{7,64}$")]
    private static partial Regex HashPattern();
}
