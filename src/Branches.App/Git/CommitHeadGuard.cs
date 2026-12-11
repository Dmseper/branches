namespace Branches.App.Git;

/// <summary>Per-command hooks that bind native git commit to the HEAD read during preparation.</summary>
internal static class CommitHeadGuard
{
    private static readonly string[] Hooks =
    [
        "pre-commit", "prepare-commit-msg", "commit-msg", "post-commit", "post-rewrite",
        "post-index-change", "pre-auto-gc", "reference-transaction"
    ];

    private const string RejectedFile = "head-changed";

    public static async Task<string[]> WriteAsync(string folder, string nativeFolder, string reference, string? commit, CancellationToken token)
    {
        var directory = Path.Combine(folder, "hooks");
        Directory.CreateDirectory(directory);
        var nativeHooks = nativeFolder + "/hooks";
        var script = GitHookScript.Render($$"""
            #!/bin/sh
            directory={{GitHookScript.Literal(nativeHooks)}}
            expected_git_dir={{GitHookScript.Literal(nativeFolder[..nativeFolder.LastIndexOf('/')])}}
            expected_ref={{GitHookScript.Literal(reference)}}
            expected_old={{GitHookScript.Literal(commit ?? "")}}

            # Drop only our last command-line setting before finding and invoking the user's hook.
            # Git passes every other setting, including the temporary index, through as usual.
            {{GitHookScript.ForwardOriginal(nativeHooks)}}

            # A configured hook may run Git in a different repository. It inherits our config
            # override, but its native hooks still belong to that repository and have no guard.
            if [ "$hook" = pre-commit ] || [ "$hook" = reference-transaction ]; then
                git_dir=$(git rev-parse --absolute-git-dir && printf '.') || exit 125
                newline='
            '
                git_dir=${git_dir%.}
                git_dir=${git_dir%"$newline"}
                if [ "$git_dir" != "$expected_git_dir" ]; then
                    if [ -x "$original" ]; then exec "$original" "$@"; fi
                    exit 0
                fi
            fi

            owner="$directory/commit-parent.${PPID:-unknown}"

            reject() {
                : > "$directory/{{RejectedFile}}"
                exit 1
            }

            if [ "$hook" = pre-commit ]; then
                current_ref=$(git symbolic-ref --quiet HEAD) || {
                    [ "$?" -eq 1 ] || exit 125
                    current_ref=HEAD
                }
                [ "$current_ref" = "$expected_ref" ] || reject
                current_old=$(git rev-parse --verify --quiet "$current_ref") || {
                    [ "$?" -eq 1 ] || exit 125
                    current_old=
                }
                [ "$current_old" = "$expected_old" ] || reject
                : > "$owner" || exit 125
            fi

            if [ "$hook" = reference-transaction ] && [ "${1:-}" = prepared ] && [ -f "$owner" ]; then
                # The branch is locked by Git here. Preserve the original stdin for its own hook.
                input=$(mktemp "$directory/ref-input.XXXXXXXX") || exit 125
                trap 'rm -f -- "$input"' EXIT
                cat > "$input" || exit 125
                while IFS=' ' read -r old new ref; do
                    case "$ref" in
                        HEAD|refs/heads/*)
                            [ "$ref" = "$expected_ref" ] || reject
                            if [ -z "$expected_old" ]; then
                                case "$old" in ''|*[!0]*) reject ;; esac
                            else
                                [ "$old" = "$expected_old" ] || reject
                            fi ;;
                    esac
                done < "$input"
                if [ -x "$original" ]; then "$original" "$@" < "$input"; fi
                exit $?
            fi

            if [ -x "$original" ]; then exec "$original" "$@"; fi
            exit 0
            """);

        foreach (var hook in Hooks)
        {
            var path = Path.Combine(directory, hook);
            await GitHookScript.WriteAsync(path, script, token);
        }
        return Hooks.Select(hook => nativeHooks + "/" + hook).ToArray();
    }

    public static string ConfigArgument(string nativeFolder) => "core.hooksPath=" + nativeFolder + "/hooks";

    public static bool WasRejected(string folder) => File.Exists(Path.Combine(folder, "hooks", RejectedFile));
}
