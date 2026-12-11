using System.Globalization;
using System.Text;

namespace Branches.App.Git;

/// <summary>Utilities for temporary Git hooks that preserve the repository's configured hooks.</summary>
internal static class GitHookScript
{
    public static string ForwardOriginal(string nativeHooks) => Render($$"""
        hook=${0##*/}
        restored=no
        for override in {{Literal(GitLiteral("core.hooksPath") + "=" + GitLiteral(nativeHooks))}} {{Literal(GitLiteral("core.hooksPath=" + nativeHooks))}}; do
            case "${GIT_CONFIG_PARAMETERS:-}" in
                "$override") unset GIT_CONFIG_PARAMETERS; restored=yes; break ;;
                *" $override") export GIT_CONFIG_PARAMETERS="${GIT_CONFIG_PARAMETERS%" $override"}"; restored=yes; break ;;
            esac
        done
        [ "$restored" = yes ] || exit 125

        original=$(git rev-parse --git-path "hooks/$hook" && printf '.') || exit 125
        newline='
        '
        original=${original%.}
        original=${original%"$newline"}
        case "$original" in */*) ;; *) original=./$original ;; esac
        """);

    public static string Render(FormattableString template) =>
        string.Format(CultureInfo.InvariantCulture, template.Format.ReplaceLineEndings("\n"), template.GetArguments());

    public static async Task WriteAsync(string path, string script, CancellationToken token)
    {
        await File.WriteAllTextAsync(path, script + "\n", new UTF8Encoding(false), token);
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    public static string Literal(string value) => "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    // Git's GIT_CONFIG_PARAMETERS quoting also escapes '!'.
    private static string GitLiteral(string value) => Literal(value).Replace("!", "'\\!'", StringComparison.Ordinal);
}
