namespace Branches.App.Models;

/// <summary>A line in the working file and its original location. An uncommitted line has no hash.</summary>
public sealed record FileBlameLine(int Number, int OriginalNumber, string Text, string? Hash, string Path,
    string Author, DateTimeOffset Date, string Subject);
