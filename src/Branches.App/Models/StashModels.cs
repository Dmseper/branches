namespace Branches.App.Models;

/// <summary>A stash entry: <c>stash@{n}</c>, commit, message ("On main: …" / "WIP on main: …"), and date.</summary>
public sealed record StashEntry(int Index, string Hash, string Message, DateTimeOffset Date)
{
    public string Ref => $"stash@{{{Index}}}";

    /// <summary>The branch where the stash was created (from git's "On main: …" message).</summary>
    public string? Branch
    {
        get
        {
            var text = Message.StartsWith("WIP on ", StringComparison.Ordinal) ? Message[7..] : Message.StartsWith("On ", StringComparison.Ordinal) ? Message[3..] : null;
            var colon = text?.IndexOf(':') ?? -1;
            return colon > 0 ? text![..colon] : null;
        }
    }

    /// <summary>The message without the "On main: " prefix.</summary>
    public string Title
    {
        get
        {
            var colon = Message.IndexOf(": ", StringComparison.Ordinal);
            return Branch is not null && colon > 0 ? Message[(colon + 2)..] : Message;
        }
    }
}

/// <param name="IncludeUntracked">Also stash new (untracked) files (<c>-u</c>).</param>
/// <param name="KeepIndex">Keep staged changes in the index (<c>--keep-index</c>).</param>
/// <param name="Paths">Only these files; empty means all changes.</param>
public sealed record StashRequest(string Message, bool IncludeUntracked, bool KeepIndex, IReadOnlyList<string>? Paths = null);

/// <summary>Shelved changes (Shelf in IDEA): a patch in <c>.git/branches-shelf/&lt;id&gt;</c>.</summary>
public sealed record ShelfEntry(string Id, string Name, DateTimeOffset Date, IReadOnlyList<string> Files, string? BaseCommit);
