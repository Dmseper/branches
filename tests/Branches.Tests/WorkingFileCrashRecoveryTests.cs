using System.Runtime.Versioning;
using System.Security.Cryptography;
using Branches.App.Services;

namespace Branches.Tests;

public sealed class WorkingFileCrashRecoveryTests
{
    [Fact]
    public async Task PlainFolderStagesDisplacedFileUnderApplicationData()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Requires the Linux descriptor path.");
        using var folder = new TemporaryRoot(Directory.CreateTempSubdirectory("branches-plain-autosave-"));
        var data = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Assert.SkipUnless(Directory.Exists(data) &&
            WorkingTreeFile.CapturePathIdentity(folder.Path)?.Device == WorkingTreeFile.CapturePathIdentity(data)?.Device,
            "Application data and the test worktree must be on the same volume.");
        var path = Path.Combine(folder.Path, "file.txt");
        await File.WriteAllTextAsync(path, "external original");
        using var external = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        var editor = await WorkingFileEdit.OpenAsync(folder.Path, "file.txt", CancellationToken.None);

        await editor.SaveAsync("application draft");

        var descriptor = new FileInfo($"/proc/self/fd/{external.SafeFileHandle.DangerousGetHandle()}");
        var backup = Assert.IsType<string>(descriptor.LinkTarget);
        var expected = Path.Combine(PathUtil.Canonical(data), "Branches", "autosave-recovery");
        Assert.NotNull(PathUtil.RelativeWithin(expected, backup));
        Assert.Equal("external original", await File.ReadAllTextAsync(backup));
        Assert.Equal("application draft", await File.ReadAllTextAsync(path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GitRepositoryKeepsTheDisplacedFileInItsAdministrativeDirectory(bool linkedWorktree)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(), "Requires Unix file exchange.");
        using var folder = new TemporaryRoot(Directory.CreateTempSubdirectory("branches-persistent-autosave-"));
        var main = TestGit.CreateRepository(folder.Path, "repository");
        var repo = main;
        var git = Path.Combine(main, ".git");
        if (linkedWorktree)
        {
            repo = Path.Combine(folder.Path, "linked");
            TestGit.Run(main, "worktree", "add", "-b", "linked", repo);
            git = Path.Combine(git, "worktrees", "linked");
        }
        var path = Path.Combine(repo, "file.txt");
        await using var external = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        var original = File.ReadAllText(path);
        var editor = await WorkingFileEdit.OpenAsync(repo, "file.txt", CancellationToken.None);

        await editor.SaveAsync("application draft");

        var stage = Assert.Single(Directory.EnumerateDirectories(git, "branches-autosave-*"));
        var backup = Assert.Single(Directory.EnumerateFiles(stage, ".branches-save-*.tmp"));
        Assert.Equal(original, File.ReadAllText(backup));
        Assert.Equal("application draft", File.ReadAllText(path));
        Assert.Equal(" M file.txt", TestGit.TryRun(repo, "status", "--porcelain", "--untracked-files=all").Stdout.TrimEnd());
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task SaveDoesNotReuseAStageAfterItsOwnershipFileWasRemoved()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(), "Requires Unix file modes.");
        using var folder = new TemporaryRoot(Directory.CreateTempSubdirectory("branches-closed-autosave-"));
        var repo = TestGit.CreateRepository(folder.Path, "repository");
        var git = Path.Combine(repo, ".git");
        var mode = File.GetUnixFileMode(git);
        var editor = await WorkingFileEdit.OpenAsync(repo, "file.txt", CancellationToken.None);
        try
        {
            await Assert.ThrowsAsync<IOException>(() => editor.SaveAsync("first draft", () =>
            {
                File.SetUnixFileMode(git, mode & ~(UnixFileMode.UserWrite | UnixFileMode.GroupWrite | UnixFileMode.OtherWrite));
                throw new IOException("Stop before exchanging the working file.");
            }));
            var abandoned = Directory.GetDirectories(git, "branches-autosave-*");
            Assert.SkipUnless(abandoned.Length == 1, "Requires a Git directory whose mode prevents deleting its child.");
            Assert.Empty(Directory.EnumerateFileSystemEntries(abandoned[0]));

            await editor.SaveAsync("second draft");

            Assert.Empty(Directory.EnumerateFileSystemEntries(abandoned[0]));
            Assert.Equal("second draft", File.ReadAllText(Path.Combine(repo, "file.txt")));
        }
        finally { File.SetUnixFileMode(git, mode); }
    }

    [Fact]
    public async Task ReopenReportsLateExternalWritesInAnAbandonedBackup()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(), "Requires Unix file exchange.");
        using var fixture = new RecoveryFixture();
        using var external = File.Open(fixture.Live, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        fixture.Exchange();
        external.SetLength(0);
        external.Write("late external draft"u8);
        external.Flush();

        var error = await Assert.ThrowsAsync<IOException>(fixture.ReopenAsync);

        Assert.Contains(fixture.Backup, error.Message);
        Assert.Equal("application draft", File.ReadAllText(fixture.Live));
        Assert.Equal("late external draft", File.ReadAllText(fixture.Backup));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReopenReportsThePreparedDraftBeforeTheExchange(bool replaceWorkingFile)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(), "Requires Unix recovery.");
        using var fixture = new RecoveryFixture();
        if (replaceWorkingFile)
        {
            var external = fixture.Live + ".external";
            File.WriteAllText(external, "external replacement");
            File.Move(external, fixture.Live, overwrite: true);
        }
        var expectedLive = replaceWorkingFile ? "external replacement" : "original content";

        var error = await Assert.ThrowsAsync<IOException>(fixture.ReopenAsync);

        Assert.Contains(fixture.Backup, error.Message);
        Assert.Equal(expectedLive, File.ReadAllText(fixture.Live));
        Assert.Equal("application draft", File.ReadAllText(fixture.Backup));
        File.Move(fixture.Backup, fixture.Backup + ".reviewed");
        Assert.Equal(expectedLive, (await fixture.ReopenAsync()).Text);
    }

    [Fact]
    public async Task ReopenDoesNotClaimAnotherRunningInstancesRecovery()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(), "Requires Unix file exchange.");
        using var fixture = new RecoveryFixture();
        using var owner = File.Open(fixture.Owner, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        fixture.Exchange();
        File.WriteAllText(fixture.Backup, "external draft");

        var snapshot = await fixture.ReopenAsync();

        Assert.Equal("application draft", snapshot.Text);
        Assert.Equal("external draft", File.ReadAllText(fixture.Backup));
    }

    [Fact]
    public async Task ReopenIgnoresAJournalInAPublicDirectory()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(), "Requires Unix recovery.");
        using var fixture = new RecoveryFixture();
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(Path.GetDirectoryName(fixture.Backup)!, (UnixFileMode)0x1FF);
        fixture.Exchange();
        File.WriteAllText(fixture.Backup, "external draft");

        Assert.Equal("application draft", (await fixture.ReopenAsync()).Text);
        Assert.Equal("external draft", File.ReadAllText(fixture.Backup));
    }

    [Fact]
    public async Task ReopenCanReclaimAnUnchangedDisplacedFileUnderALease()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Requires Linux file leases.");
        using var fixture = new RecoveryFixture();
        fixture.Exchange();
        using (var file = WorkingTreeFile.OpenRead(fixture.Backup))
            Assert.SkipUnless(LinuxFileLease.Run(file, static () => { }) == LinuxFileLease.Result.Acquired,
                "The test volume must support Linux file leases.");

        var snapshot = await fixture.ReopenAsync();

        Assert.Equal("application draft", snapshot.Text);
        Assert.False(File.Exists(fixture.Backup));
        Assert.False(Directory.Exists(Path.GetDirectoryName(fixture.Backup)));
    }

    [Fact]
    public async Task AutosavePressureDoesNotUnlinkAnUnleasedBackupThatStillHasAWriter()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(), "Requires Unix file exchange.");
        using var first = new RecoveryFixture();
        using var second = new RecoveryFixture();
        using var third = new RecoveryFixture();
        using var fourth = new RecoveryFixture();
        using var external = File.Open(first.Live, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        var session = new UnixAutosaveRecovery.Session();
        foreach (var fixture in new[] { first, second, third, fourth })
        {
            fixture.Exchange();
            session.Track(fixture.Live, fixture.Backup, fixture.Checkpoint,
                WorkingTreeFile.CapturePathIdentity(fixture.Backup)!.Value,
                SHA256.HashData(await File.ReadAllBytesAsync(fixture.Backup)), guardCleanup: false);
        }

        session.MakeRoom("next draft".Length);
        external.SetLength(0);
        external.Write("late external draft"u8);
        external.Flush();

        Assert.True(File.Exists(first.Backup));
        Assert.True(File.Exists(first.Checkpoint));
        Assert.Equal("late external draft", await File.ReadAllTextAsync(first.Backup));
        var error = await Assert.ThrowsAsync<IOException>(first.ReopenAsync);
        Assert.Contains(first.Backup, error.Message);
        Assert.Equal("application draft", await File.ReadAllTextAsync(first.Live));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [UnsupportedOSPlatform("windows")]
    public void UnleasedBudgetIncludesACopyFromAnEarlierSession(bool fileCount)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(), "Requires Unix file modes.");
        using var storage = new TemporaryRoot(Directory.CreateTempSubdirectory("branches-unleased-quota-"));
        const UnixFileMode privateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        var previous = Directory.CreateDirectory(Path.Combine(storage.Path, "branches-autosave-previous"), privateMode);
        var current = Directory.CreateDirectory(Path.Combine(storage.Path, "branches-autosave-current"), privateMode);
        var staged = Path.Combine(current.FullName, $".branches-save-{Guid.NewGuid():N}.tmp");
        File.WriteAllText(staged, "next draft");
        for (var i = 0; i < 5; i++) File.WriteAllText(BackupName(), "older draft");

        UnixAutosaveRecovery.EnsureUnleasedSpace(staged, "previous text".Length);
        var largest = BackupName();
        if (fileCount)
        {
            File.WriteAllText(largest, "another draft");
            for (var i = 0; i < 1024; i++) File.WriteAllText(BackupName(), "older draft");
        }
        else
        {
            using var sparse = File.Create(largest);
            sparse.SetLength(1L << 30);
        }
        var error = Assert.Throws<IOException>(() => UnixAutosaveRecovery.EnsureUnleasedSpace(staged, "previous text".Length));

        Assert.Contains(storage.Path, error.Message);
        Assert.True(File.Exists(largest));
        Assert.Equal("next draft", File.ReadAllText(staged));

        string BackupName() => Path.Combine(previous.FullName, $".branches-save-{Guid.NewGuid():N}.tmp");
    }

    private sealed class TemporaryRoot(DirectoryInfo directory) : IDisposable
    {
        public string Path => directory.FullName;

        public void Dispose() => TestGit.DeleteDirectory(Path);
    }

    private sealed class RecoveryFixture : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("branches-recovery-fixture-");
        private readonly DirectoryInfo _staging = Directory.CreateTempSubdirectory("branches-autosave-");

        public string Live { get; }
        public string Backup { get; }
        public string Checkpoint { get; }
        public string Owner { get; }

        public RecoveryFixture()
        {
            Live = Path.Combine(_root.FullName, "file.txt");
            Backup = Path.Combine(_staging.FullName, $".branches-save-{Guid.NewGuid():N}.tmp");
            Owner = Path.Combine(_staging.FullName, UnixAutosaveRecovery.OwnerName);
            using (WorkingTreeFile.CreatePrivate(Owner)) { }
            var original = "original content"u8.ToArray();
            File.WriteAllBytes(Live, original);
            File.WriteAllText(Backup, "application draft");
            using var source = WorkingTreeFile.OpenForEdit(Live);
            var prepared = WorkingTreeFile.PrepareReplacement(Backup, Live, source, WorkingTreeFile.CaptureIdentity(source));
            Checkpoint = UnixAutosaveRecovery.WriteCheckpoint(Live, Backup, prepared, SHA256.HashData(original));
        }

        public void Exchange() => WorkingTreeFile.PublishReplacement(Backup, Live);

        public Task<WorkingFileEdit> ReopenAsync() => WorkingFileEdit.OpenAsync(_root.FullName, "file.txt", CancellationToken.None);

        public void Dispose()
        {
            _root.Delete(recursive: true);
            if (Directory.Exists(_staging.FullName)) _staging.Delete(recursive: true);
        }
    }
}
