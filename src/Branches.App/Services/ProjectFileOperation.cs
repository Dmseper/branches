using System.Diagnostics;
using Branches.App.Localization;
using Microsoft.VisualBasic.FileIO;

namespace Branches.App.Services;

internal enum ProjectFileAction { NewFile, NewFolder, Move, Copy, Trash }

/// <summary>One tree edit. Paths are relative to the project that owned the selection when the action began.</summary>
internal sealed record ProjectFileOperation(string Root, ProjectFileAction Action, ProjectFileEntry? Source, string? Destination)
{
    internal static string Parent(string path) => path[..Math.Max(0, path.LastIndexOf('/'))];
    internal static string Child(string parent, string name) => parent.Length == 0 ? name : $"{parent}/{name}";

    internal static bool ValidName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name is not "." and not ".." &&
        !name.Equals(".git", StringComparison.OrdinalIgnoreCase) &&
        name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
        (!OperatingSystem.IsWindows() || (!name.EndsWith('.') && !name.EndsWith(' ')));

    internal string? RelativeToSource(string root, string path)
    {
        if (Source is null) return null;
        return PathUtil.RelativeWithin(ProjectFilesService.FullPath(Root, Source.RelativePath),
            ProjectFilesService.FullPath(root, path));
    }

    internal string? CheckDestination()
    {
        if (Destination is null) return null;
        var target = Resolve(Destination, mustExist: false);
        if (Source is { IsDirectory: true } && RelativeToSource(Root, Destination) is { Length: > 0 })
            return L.T("projectFiles.insideSelf");
        return Path.Exists(target) ? L.T("projectFiles.exists", Destination) : null;
    }

    private string Resolve(string relative, bool mustExist)
    {
        var parts = relative.Split('/');
        if (!parts.All(ValidName)) throw new IOException(L.T("projectFiles.invalidName"));
        var full = ProjectFilesService.FullPath(Root, relative);
        var current = Root;
        for (var i = 0; i < parts.Length; i++)
        {
            current = Path.Combine(current, parts[i]);
            var last = i == parts.Length - 1;
            if (last && !mustExist) break;
            var attributes = File.GetAttributes(current);
            if (attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException(L.T("projectFiles.link", relative));
            if (attributes.HasFlag(FileAttributes.Directory) != (!last || Source!.IsDirectory))
                throw new IOException(L.T("projectFiles.changed", relative));
        }
        return full;
    }

    public Task ExecuteAsync() => Task.Run(() =>
    {
        if (CheckDestination() is { } error) throw new IOException(error);
        var destination = Destination is null ? null : ProjectFilesService.FullPath(Root, Destination);
        if (Action == ProjectFileAction.NewFile)
        {
            using var file = WorkingTreeFile.CreateForEdit(destination!);
            return;
        }
        if (Action == ProjectFileAction.NewFolder)
        {
            Directory.CreateDirectory(destination!);
            return;
        }

        var source = Resolve(Source!.RelativePath, mustExist: true);
        if (Source.IsDirectory && Action != ProjectFileAction.Copy) VisitDirectory(source, null);
        switch (Action)
        {
            case ProjectFileAction.Move:
                WorkingTreeFile.MoveWithoutReplacing(source, destination!);
                break;
            case ProjectFileAction.Copy:
                Copy(source, destination!, Source.IsDirectory);
                break;
            case ProjectFileAction.Trash:
                Trash(source, Source.IsDirectory);
                break;
        }
    });

    // Also inspect hidden children. A folder can contain a repository even when the tree hides .git.
    private static void VisitDirectory(string directory, string? copyTo)
    {
        if (copyTo is not null) Directory.CreateDirectory(copyTo);
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
        {
            var name = Path.GetFileName(entry);
            if (name.Equals(".git", StringComparison.OrdinalIgnoreCase))
                throw new IOException(L.T("projectFiles.repository"));
            var attributes = File.GetAttributes(entry);
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                if (copyTo is not null) throw new IOException(L.T("projectFiles.link", entry));
                continue;
            }
            var destination = copyTo is null ? null : Path.Combine(copyTo, name);
            if (attributes.HasFlag(FileAttributes.Directory)) VisitDirectory(entry, destination);
            else if (destination is not null) CopyFile(entry, destination);
        }
    }

    private static void Copy(string source, string destination, bool directory)
    {
        // Publish only the complete copy, without replacing anything created while copying.
        var temp = Path.Combine(Path.GetDirectoryName(destination)!, $".branches-copy-{Guid.NewGuid():N}");
        try
        {
            if (directory) VisitDirectory(source, temp);
            else CopyFile(source, temp);
            WorkingTreeFile.MoveWithoutReplacing(temp, destination);
        }
        catch
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
            else if (File.Exists(temp)) File.Delete(temp);
            throw;
        }
    }

    private static void CopyFile(string source, string destination)
    {
        if (!WorkingTreeFile.IsRegular(source)) throw new IOException(L.T("fileView.notRegular"));
        File.Copy(source, destination);
    }

    private static void Trash(string path, bool directory)
    {
        if (OperatingSystem.IsWindows())
        {
            if (directory) FileSystem.DeleteDirectory(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
            else FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
            return;
        }
        var start = new ProcessStartInfo { UseShellExecute = false, RedirectStandardError = true };
        if (OperatingSystem.IsMacOS())
        {
            start.FileName = "/usr/bin/osascript";
            start.ArgumentList.Add("-e");
            start.ArgumentList.Add("on run argv\n tell application \"Finder\" to delete (POSIX file (item 1 of argv) as alias)\nend run");
        }
        else
        {
            start.FileName = "gio";
            start.ArgumentList.Add("trash");
            start.ArgumentList.Add("--");
        }
        start.ArgumentList.Add(path);
        using var process = Process.Start(start) ?? throw new IOException(L.T("projectFiles.trashFailed"));
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0) throw new IOException($"{L.T("projectFiles.trashFailed")} {error.Trim()}");
    }
}
