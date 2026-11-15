using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

public sealed class GitErrorFormatterTests
{
    private static GitOperationException Error(string stderr, bool timedOut = false) =>
        new("Общий заголовок", new GitResult(false, "", stderr, timedOut ? -1 : 1, timedOut));

    [Fact]
    public void OverwrittenFiles_AreListedOneByOne()
    {
        var text = "error: Your local changes to the following files would be overwritten by checkout:\n\tsrc/a.cs\n\tb.txt\nPlease commit your changes";

        var description = GitErrorFormatter.Describe(Error(text));

        Assert.Equal("Локальные изменения мешают операции", description.Title);
        Assert.Contains("• src/a.cs", description.Details);
        Assert.Contains("• b.txt", description.Details);
        Assert.Contains(text, description.Details);
    }

    [Theory]
    [InlineData("fatal: Authentication failed for 'https://example.com/r.git'")]
    [InlineData("fatal: could not read Username for 'https://example.com': terminal prompts disabled")]
    [InlineData("git@example.com: Permission denied (publickey).")]
    public void AuthFailures_AreRecognised(string stderr)
    {
        Assert.Equal("Не удалось авторизоваться на удалённом репозитории", GitErrorFormatter.Describe(Error(stderr)).Title);
    }

    [Fact]
    public void Timeout_ExplainsThatPromptsAreDisabled()
    {
        var description = GitErrorFormatter.Describe(Error("", timedOut: true));

        Assert.Equal("Git не ответил вовремя", description.Title);
        Assert.Contains("SSH", description.Details);
    }

    [Fact]
    public void UnknownFailure_KeepsFriendlyMessageAndRawOutput()
    {
        var description = GitErrorFormatter.Describe(Error("fatal: something odd"));

        Assert.Equal("Общий заголовок", description.Title);
        Assert.Equal("fatal: something odd", description.Details);
    }

    [Fact]
    public void EmptyOutput_StillHasDetails()
    {
        Assert.Equal("Подробности отсутствуют.", GitErrorFormatter.Describe(Error("")).Details);
    }
}
