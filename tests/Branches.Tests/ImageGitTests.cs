using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

public sealed class ImageGitTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("Branches.Image.Tests");
    private readonly GitService _git = new();
    private static readonly byte[] Old = [0, 255, 254, 128, 10, 13, 0];
    private static readonly byte[] New = [137, 80, 78, 71, 255, 0, 200];

    private string Repo()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        File.WriteAllBytes(Path.Combine(repo, "old.PNG"), Old);
        TestGit.Run(repo, "add", ".");
        TestGit.Run(repo, "commit", "-m", "old image");
        return repo;
    }
    private static string Head(string repo) => TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout.Trim();
    private static void Commit(string repo) { TestGit.Run(repo, "add", "-A"); TestGit.Run(repo, "commit", "-m", "image change"); }

    [Fact]
    public async Task NativeBinaryReader_PreservesEveryByteAndEnforcesLimit()
    {
        var repo = Repo();
        var runner = new NativeGitRunner();
        var result = await runner.RunBinaryAsync(repo, ["show", "HEAD:old.PNG"], TimeSpan.FromSeconds(10), default, 100);
        Assert.True(result.Success);
        Assert.Equal(Old, result.StandardOutput);
        var limited = await runner.RunBinaryAsync(repo, ["show", "HEAD:old.PNG"], TimeSpan.FromSeconds(10), default, 3);
        Assert.True(limited.OutputTruncated);
        Assert.False(limited.Success);
        Assert.True(limited.StandardOutput.Length <= 3);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunBinaryAsync(repo, ["show", "HEAD:old.PNG"], TimeSpan.FromSeconds(10), cts.Token, 100));
    }

    [Fact]
    public async Task ModifiedAndRevisionView_ReadTheActualVersions()
    {
        var repo = Repo();
        File.WriteAllBytes(Path.Combine(repo, "old.PNG"), New); Commit(repo);
        var hash = Head(repo);
        var result = await _git.GetImageDiffContentAsync(repo, new DiffRequest(hash, new ChangedFile(ChangeKind.Modified, "old.PNG")));
        Assert.Equal(Old, result.Before.Bytes);
        Assert.Equal(New, result.After.Bytes);
        Assert.Equal(New, (await _git.GetImageFileContentAsync(repo, hash, "old.PNG")).Bytes);
        Assert.Equal(Old, (await _git.GetImageFileContentAsync(repo, hash, "old.PNG", true)).Bytes);
    }

    [Fact]
    public async Task RenameAndDelete_UseOldPathAndMissingSide()
    {
        var repo = Repo();
        TestGit.Run(repo, "mv", "old.PNG", "new.png"); Commit(repo);
        var rename = await _git.GetImageDiffContentAsync(repo, new DiffRequest(Head(repo), new ChangedFile(ChangeKind.Renamed, "new.png", "old.PNG")));
        Assert.Equal(Old, rename.Before.Bytes); Assert.Equal(Old, rename.After.Bytes);
        File.Delete(Path.Combine(repo, "new.png")); Commit(repo);
        var deleted = await _git.GetImageDiffContentAsync(repo, new DiffRequest(Head(repo), new ChangedFile(ChangeKind.Deleted, "new.png")));
        Assert.Equal(Old, deleted.Before.Bytes); Assert.Equal(ImageContentState.Missing, deleted.After.State);
    }

    [Fact]
    public async Task RootAndAddedFiles_HaveNoBeforeImage()
    {
        var repo = Repo();
        var added = await _git.GetImageDiffContentAsync(repo, new DiffRequest(Head(repo), new ChangedFile(ChangeKind.Added, "old.PNG")));
        Assert.Equal(ImageContentState.Missing, added.Before.State); Assert.Equal(Old, added.After.Bytes);
        var root = TestGit.TryRun(repo, "rev-list", "--max-parents=0", "HEAD").Stdout.Trim();
        var result = await _git.GetImageDiffContentAsync(repo, new DiffRequest(root, new ChangedFile(ChangeKind.Added, "file.txt")));
        Assert.Equal(ImageContentState.Missing, result.Before.State);
        Assert.Equal("initial"u8.ToArray(), result.After.Bytes);
    }

    [Fact]
    public async Task WorkingTree_IgnoresIndexSnapshotAndSupportsUntrackedAndEmptyRepository()
    {
        var repo = Repo(); var hash = Head(repo);
        File.WriteAllBytes(Path.Combine(repo, "old.PNG"), New); TestGit.Run(repo, "add", ".");
        byte[] disk = [42, 255, 0]; File.WriteAllBytes(Path.Combine(repo, "old.PNG"), disk);
        var result = await _git.GetImageDiffContentAsync(repo, new DiffRequest(hash, new ChangedFile(ChangeKind.Modified, "old.PNG"), WorkingTree: true));
        Assert.Equal(Old, result.Before.Bytes); Assert.Equal(disk, result.After.Bytes);
        File.WriteAllBytes(Path.Combine(repo, "new.png"), New);
        var fresh = await _git.GetImageDiffContentAsync(repo, new DiffRequest(DiffRequest.EmptyTree, new ChangedFile(ChangeKind.Added, "new.png"), Untracked: true));
        Assert.Equal(ImageContentState.Missing, fresh.Before.State); Assert.Equal(New, fresh.After.Bytes);
        var unborn = await _git.GetImageDiffContentAsync(repo, new DiffRequest(DiffRequest.EmptyTree, new ChangedFile(ChangeKind.Added, "new.png"), WorkingTree: true));
        Assert.Equal(ImageContentState.Missing, unborn.Before.State); Assert.Equal(New, unborn.After.Bytes);
    }

    [Fact]
    public async Task RangeAndStash_ReadSpecifiedBaseRatherThanCurrentDisk()
    {
        var repo = Repo(); var hash = Head(repo);
        File.WriteAllBytes(Path.Combine(repo, "old.PNG"), New); Commit(repo);
        TestGit.Run(repo, "commit", "--allow-empty", "-m", "unrelated");
        var range = await _git.GetImageDiffContentAsync(repo, new DiffRequest(Head(repo), new ChangedFile(ChangeKind.Modified, "old.PNG"), BaseRevision: hash));
        Assert.Equal(Old, range.Before.Bytes); Assert.Equal(New, range.After.Bytes);
        File.WriteAllBytes(Path.Combine(repo, "old.PNG"), Old); TestGit.Run(repo, "stash", "push", "-m", "image");
        var stashHash = TestGit.TryRun(repo, "rev-parse", "refs/stash").Stdout.Trim();
        var stash = await _git.GetImageDiffContentAsync(repo, new DiffRequest(stashHash, new ChangedFile(ChangeKind.Modified, "old.PNG")));
        Assert.Equal(New, stash.Before.Bytes); Assert.Equal(Old, stash.After.Bytes);
    }

    [Fact]
    public async Task Merge_UsesSelectedParent()
    {
        var repo = Repo(); var first = Head(repo);
        TestGit.Run(repo, "switch", "-c", "side");
        File.WriteAllBytes(Path.Combine(repo, "old.PNG"), New); Commit(repo); var second = Head(repo);
        // Make a merge with a known tree and two parents without touching the working tree.
        var tree = TestGit.TryRun(repo, "rev-parse", "HEAD^{tree}").Stdout.Trim();
        var merge = TestGit.TryRun(repo, "commit-tree", tree, "-p", first, "-p", second, "-m", "merge").Stdout.Trim();
        var result = await _git.GetImageDiffContentAsync(repo, new DiffRequest(merge, new ChangedFile(ChangeKind.Modified, "old.PNG"), ParentIndex: 1));
        Assert.Equal(New, result.Before.Bytes); Assert.Equal(New, result.After.Bytes);
    }

    [Fact]
    public async Task OversizedAndMissingFiles_LeaveOtherSideAvailable()
    {
        var repo = Repo(); var hash = Head(repo);
        using (var stream = File.Create(Path.Combine(repo, "old.PNG"))) stream.SetLength(20 * 1024 * 1024 + 1);
        var result = await _git.GetImageDiffContentAsync(repo, new DiffRequest(hash, new ChangedFile(ChangeKind.Modified, "old.PNG"), WorkingTree: true));
        Assert.Equal(Old, result.Before.Bytes); Assert.Equal(ImageContentState.TooLarge, result.After.State); Assert.Null(result.After.Bytes);
        File.Delete(Path.Combine(repo, "old.PNG"));
        var missing = await _git.GetImageDiffContentAsync(repo, new DiffRequest(hash, new ChangedFile(ChangeKind.Modified, "old.PNG"), WorkingTree: true));
        Assert.Equal(Old, missing.Before.Bytes); Assert.Equal(ImageContentState.Error, missing.After.State);
    }

    [Fact]
    public async Task StagedDeletion_PreviewsRecreatedDiskImageAndActualDeletionIsAbsent()
    {
        var repo = Repo(); var hash = Head(repo);
        TestGit.Run(repo,"rm","--cached","old.PNG");
        File.WriteAllBytes(Path.Combine(repo,"old.PNG"),New);
        var request = new DiffRequest(hash,new(ChangeKind.Deleted,"old.PNG"),WorkingTree:true);
        var recreated = await _git.GetImageDiffContentAsync(repo,request);
        Assert.Equal(Old,recreated.Before.Bytes); Assert.Equal(New,recreated.After.Bytes);
        File.Delete(Path.Combine(repo,"old.PNG"));
        var deleted = await _git.GetImageDiffContentAsync(repo,request);
        Assert.Equal(Old,deleted.Before.Bytes); Assert.Equal(ImageContentState.Missing,deleted.After.State);
    }

    [Fact]
    public async Task AddedRenamedAndDeletedRevisions_UseCorrectPathsAndSingleFileSource()
    {
        var repo = Repo(); var first = Head(repo);
        var added = await _git.GetImageDiffContentAsync(repo,new(first,new(ChangeKind.Added,"old.PNG")));
        Assert.Equal(ImageContentState.Missing,added.Before.State); Assert.Equal(Old,added.After.Bytes);
        TestGit.Run(repo,"mv","old.PNG","renamed.webp"); Commit(repo); var renamedHash = Head(repo);
        var renamed = await _git.GetImageDiffContentAsync(repo,new(renamedHash,new(ChangeKind.Renamed,"renamed.webp","old.PNG")));
        Assert.Equal(Old,renamed.Before.Bytes); Assert.Equal(Old,renamed.After.Bytes);
        Assert.Equal("old.PNG",renamed.Before.Path); Assert.Equal("renamed.webp",renamed.After.Path);
        var single = await _git.GetImageFileContentAsync(repo,renamedHash,"renamed.webp"); Assert.Equal(Old,single.Bytes);
        TestGit.Run(repo,"rm","renamed.webp"); Commit(repo); var deletedHash = Head(repo);
        var deleted = await _git.GetImageDiffContentAsync(repo,new(deletedHash,new(ChangeKind.Deleted,"renamed.webp")));
        Assert.Equal(Old,deleted.Before.Bytes); Assert.Equal(ImageContentState.Missing,deleted.After.State);
        var parentFile = await _git.GetImageFileContentAsync(repo,deletedHash,"renamed.webp",fromParent:true);
        Assert.Equal(Old,parentFile.Bytes);
    }

    public void Dispose() => TestGit.DeleteDirectory(_root);
}
