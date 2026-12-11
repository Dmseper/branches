using System.Text.RegularExpressions;
using Branches.App.Git;

namespace Branches.App.Ide;

/// <summary>What to open: a repository file at a line, or the repository itself when <see cref="RelativePath"/> is empty.</summary>
public sealed record OpenRequest(string RepositoryPath, string? RelativePath = null, int Line = 1, int Column = 1)
{
    public bool IsRepository => string.IsNullOrEmpty(RelativePath);
}

public sealed record IdeCommand(string Executable, IReadOnlyList<string> Arguments);

/// <summary>
/// Expands an argument template into a command. Split the template into arguments BEFORE substitution, so paths containing spaces
/// remain a single argument, and launch without a shell to prevent filenames from becoming commands.
/// Supported placeholders: {file} {line} {column} {repo} {relative} {linuxFile} {linuxRepo} {distro}.
/// </summary>
public static partial class IdeCommandBuilder
{
    public static string DefaultTemplate(IdeKind kind, bool isRepository, bool isWsl) => (kind, isRepository) switch
    {
        // Pass the project first so the file opens in the intended project rather than lightweight mode without it.
        (IdeKind.JetBrains, true) => "{repo}",
        (IdeKind.JetBrains, false) => "{repo} --line {line} --column {column} {file}",
        (IdeKind.VsCode, true) when isWsl => "--remote wsl+{distro} {linuxRepo}",
        (IdeKind.VsCode, true) => "{repo}",
        (IdeKind.VsCode, false) when isWsl => "--remote wsl+{distro} {linuxRepo} -g {linuxFile}:{line}:{column}",
        (IdeKind.VsCode, false) => "{repo} -g {file}:{line}:{column}",
        (IdeKind.VisualStudio, true) => "{repo}",
        (IdeKind.VisualStudio, false) => "/Edit {file}",
        (IdeKind.NotepadPlusPlus, true) => "{repo}",
        (IdeKind.NotepadPlusPlus, false) => "-n{line} -c{column} {file}",
        _ => "{file}"
    };

    public static IdeCommand Build(string executable, string template, OpenRequest request)
    {
        var values = ValuesFor(request);
        var arguments = Tokenize(template).Select(token => Substitute(token, values)).Where(a => a.Length > 0).ToList();
        return new IdeCommand(executable, arguments);
    }

    /// <summary>Splits a template on spaces, keeping double-quoted text in a single argument.</summary>
    public static IReadOnlyList<string> Tokenize(string template)
    {
        var tokens = new List<string>();
        var current = new System.Text.StringBuilder();
        var inQuotes = false;
        var hasToken = false;
        foreach (var c in template)
        {
            if (c == '"')
            {
                inQuotes = !inQuotes;
                hasToken = true;
            }
            else if (char.IsWhiteSpace(c) && !inQuotes)
            {
                if (hasToken) tokens.Add(current.ToString());
                current.Clear();
                hasToken = false;
            }
            else
            {
                current.Append(c);
                hasToken = true;
            }
        }
        if (hasToken) tokens.Add(current.ToString());
        return tokens;
    }

    private static Dictionary<string, string> ValuesFor(OpenRequest request)
    {
        var location = RepositoryLocation.Parse(request.RepositoryPath);
        var relative = request.RelativePath ?? "";
        var windowsFile = relative.Length == 0 ? request.RepositoryPath : Path.Combine(request.RepositoryPath, relative.Replace('/', Path.DirectorySeparatorChar));
        var linuxRepo = location.IsWsl ? location.LinuxPath! : request.RepositoryPath;
        var linuxFile = location.IsWsl ? (relative.Length == 0 ? linuxRepo : linuxRepo.TrimEnd('/') + "/" + relative.Replace('\\', '/')) : windowsFile;

        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["{file}"] = windowsFile,
            ["{repo}"] = request.RepositoryPath,
            ["{relative}"] = relative,
            ["{line}"] = Math.Max(1, request.Line).ToString(),
            ["{column}"] = Math.Max(1, request.Column).ToString(),
            ["{linuxFile}"] = linuxFile,
            ["{linuxRepo}"] = linuxRepo,
            ["{distro}"] = location.Distro ?? ""
        };
    }

    private static string Substitute(string token, Dictionary<string, string> values) =>
        Placeholder().Replace(token, match => values.GetValueOrDefault(match.Value, match.Value));

    [GeneratedRegex(@"\{[A-Za-z]+\}")]
    private static partial Regex Placeholder();
}
