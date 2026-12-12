using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

public sealed class CheckoutIndexHookTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("branches-checkout-index-hook");

    [Theory]
    [InlineData("switch", "files", false)]
    [InlineData("force", "files", false)]
    [InlineData("reset", "files", false)]
    [InlineData("switch", "reftable", false)]
    [InlineData("force", "reftable", false)]
    [InlineData("reset", "reftable", false)]
    [InlineData("switch", "files", true)]
    [InlineData("force", "files", true)]
    [InlineData("reset", "files", true)]
    [InlineData("switch", "reftable", true)]
    [InlineData("force", "reftable", true)]
    [InlineData("reset", "reftable", true)]
    public async Task PostIndexChangeHookDoesNotDisableWorktreeProtection(string operation, string format, bool executable)
    {
        if (!executable && OperatingSystem.IsWindows())
        {
            Assert.Skip("Git for Windows does not require Unix executable bits.");
            return;
        }
        var (repo, original, target) = PrepareCheckout(format);
        var hook = Output(repo, "rev-parse", "--path-format=absolute", "--git-path", "hooks/post-index-change");
        var hookLog = Path.Combine(_root, "hook-ran");
        var quote = GitHookScript.Literal(hookLog.Replace('\\', '/'));
        await GitHookScript.WriteAsync(hook, $"#!/bin/sh\nprintf yes > {quote}\n", default);
        if (!executable && !OperatingSystem.IsWindows())
            File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite);

        var file = Path.Combine(repo, "b.txt");
        var originalIndex = Output(repo, "ls-files", "--stage");
        var quotedFile = GitHookScript.Literal(file.Replace('\\', '/'));
        TestGit.Run(repo, "config", "filter.index-hook.smudge", $"printf 'late draft' > {quotedFile} && cat");

        await Assert.ThrowsAsync<InvalidOperationException>(() => RunOperation(repo, operation, target));

        Assert.Equal("late draft", File.ReadAllText(file));
        Assert.Equal("old a", File.ReadAllText(Path.Combine(repo, "a.txt")));
        Assert.Equal(originalIndex, Output(repo, "ls-files", "--stage"));
        Assert.Equal(original, Output(repo, "rev-parse", "HEAD"));
        Assert.False(File.Exists(hookLog));
    }

    [Theory]
    [InlineData("switch", "files")]
    [InlineData("force", "files")]
    [InlineData("reset", "files")]
    [InlineData("switch", "reftable")]
    [InlineData("force", "reftable")]
    [InlineData("reset", "reftable")]
    public async Task ActiveIndexHookKeepsNativeArgumentsSourceHeadAndItsWrites(string operation, string format)
    {
        var (repo, original, target) = PrepareCheckout(format);
        var hook = Output(repo, "rev-parse", "--path-format=absolute", "--git-path", "hooks/post-index-change");
        var hookLog = Path.Combine(_root, "hook-observation");
        var quote = GitHookScript.Literal(hookLog.Replace('\\', '/'));
        await GitHookScript.WriteAsync(hook, $$"""
            #!/bin/sh
            test ! -e "$(git rev-parse --git-path index.lock)" || exit 91
            test ! -e "$(git rev-parse --git-path HEAD.lock)" || exit 92
            test ! -e "$(git rev-parse --git-path refs/heads/main.lock)" || exit 93
            { printf '%s\n' "$@"; git rev-parse HEAD; git show :b.txt; printf '\n'; cat b.txt; printf '\n'; } >> {{quote}}
            git update-ref refs/heads/hook-wrote-ref HEAD || exit 94
            printf 'hook draft' > b.txt
            git -c core.hooksPath=.git/no-hooks add -A || exit 95
            exit 37
            """, default);

        await RunOperation(repo, operation, target);

        Assert.Equal(["1", "0", original, "target b", "target b"], File.ReadAllLines(hookLog));
        Assert.Equal(target, Output(repo, "rev-parse", "HEAD"));
        Assert.Equal(original, Output(repo, "rev-parse", "refs/heads/hook-wrote-ref"));
        Assert.Equal("hook draft", Output(repo, "show", ":b.txt"));
        Assert.Equal("hook draft", File.ReadAllText(Path.Combine(repo, "b.txt")));
        Assert.Equal("b.txt", Output(repo, "diff", "--cached", "--name-only"));
    }

    [Theory]
    [InlineData("switch", "files")]
    [InlineData("force", "reftable")]
    public async Task CheckoutRestoresItsUnmodifiedIndexWhenIndexHookMovesDestination(string operation, string format)
    {
        var (repo, original, target) = PrepareCheckout(format);
        var hook = Output(repo, "rev-parse", "--path-format=absolute", "--git-path", "hooks/post-index-change");
        var originalIndex = File.ReadAllBytes(Output(repo, "rev-parse", "--path-format=absolute", "--git-path", "index"));
        await GitHookScript.WriteAsync(hook, "#!/bin/sh\ngit update-ref refs/heads/topic HEAD\n", default);

        var error = await Record.ExceptionAsync(() => RunOperation(repo, operation, target));

        Assert.NotNull(error);
        Assert.Equal("refs/heads/main", Output(repo, "symbolic-ref", "HEAD"));
        Assert.Equal(original, Output(repo, "rev-parse", "refs/heads/topic"));
        Assert.Equal(originalIndex, File.ReadAllBytes(Output(repo, "rev-parse", "--path-format=absolute", "--git-path", "index")));
        Assert.Equal("old a", File.ReadAllText(Path.Combine(repo, "a.txt")));
        Assert.Equal("old b", File.ReadAllText(Path.Combine(repo, "b.txt")));
    }

    [Theory]
    [InlineData("switch", "files")]
    [InlineData("reset", "reftable")]
    public async Task IndexHookChangesAndOriginalFilesStayReachableWhenHeadMoves(string operation, string format)
    {
        var (repo, original, target) = PrepareCheckout(format);
        TestGit.Run(repo, "branch", "hook-branch");
        var hook = Output(repo, "rev-parse", "--path-format=absolute", "--git-path", "hooks/post-index-change");
        await GitHookScript.WriteAsync(hook, """
            #!/bin/sh
            printf 'hook draft' > b.txt
            git -c core.hooksPath=.git/no-hooks add b.txt || exit 95
            git symbolic-ref HEAD refs/heads/hook-branch
            """, default);

        var error = await Assert.ThrowsAsync<IOException>(() => RunOperation(repo, operation, target));

        Assert.Equal("refs/heads/hook-branch", Output(repo, "symbolic-ref", "HEAD"));
        Assert.Equal(original, Output(repo, "rev-parse", "HEAD"));
        Assert.Equal("hook draft", Output(repo, "show", ":b.txt"));
        Assert.Equal("hook draft", File.ReadAllText(Path.Combine(repo, "b.txt")));
        var git = Output(repo, "rev-parse", "--absolute-git-dir");
        var message = OperatingSystem.IsWindows() ? error.Message.Replace('\\', '/') : error.Message;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        Assert.Contains(Directory.EnumerateFiles(git, "*", SearchOption.AllDirectories),
            file => message.Contains(OperatingSystem.IsWindows() ? file.Replace('\\', '/') : file, comparison) &&
                File.ReadAllText(file) == "old b");
    }

    private (string Repo, string Source, string Target) PrepareCheckout(string format)
    {
        var repo = Path.Combine(_root, "repo");
        Directory.CreateDirectory(repo);
        TestGit.Run(repo, "init", "-q", "-b", "main", $"--ref-format={format}");
        TestGit.Run(repo, "config", "user.name", "Checkout Test");
        TestGit.Run(repo, "config", "user.email", "checkout-test@example.invalid");
        File.WriteAllText(Path.Combine(repo, ".gitattributes"), "a.txt filter=index-hook\n");
        File.WriteAllText(Path.Combine(repo, "a.txt"), "old a");
        File.WriteAllText(Path.Combine(repo, "b.txt"), "old b");
        TestGit.Run(repo, "add", "--all");
        TestGit.Run(repo, "commit", "-m", "original");
        var source = Output(repo, "rev-parse", "HEAD");
        TestGit.Run(repo, "switch", "-c", "topic");
        File.WriteAllText(Path.Combine(repo, "a.txt"), "target a");
        File.WriteAllText(Path.Combine(repo, "b.txt"), "target b");
        TestGit.Run(repo, "commit", "-am", "target");
        var target = Output(repo, "rev-parse", "HEAD");
        TestGit.Run(repo, "switch", "main");
        return (repo, source, target);
    }

    private static Task RunOperation(string path, string operation, string target)
    {
        var git = new GitService();
        var topic = new BranchInfo("topic", BranchKind.Local);
        return operation switch
        {
            "switch" => git.CheckoutAsync(path, topic),
            "force" => git.ForceCheckoutAsync(path, topic),
            "reset" => git.ResetAsync(path, target, ResetMode.Hard),
            _ => throw new ArgumentException(operation)
        };
    }

    private static string Output(string repo, params string[] args) => TestGit.TryRun(repo, args).Stdout.Trim();

    public void Dispose() => TestGit.DeleteDirectory(_root);
}
