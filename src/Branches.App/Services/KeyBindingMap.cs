using Avalonia.Input;
using Branches.App.Localization;

namespace Branches.App.Services;

/// <summary>Commands with configurable keyboard shortcuts and their IDEA-style defaults.</summary>
public static class KeyCommand
{
    public const string Find = "find";
    public const string Refresh = "refresh";
    public const string Update = "update";
    public const string Fetch = "fetch";
    public const string Push = "push";
    public const string BranchPopup = "branchPopup";
    public const string NewBranch = "newBranch";
    public const string Settings = "settings";
    public const string Commit = "commit";
    public const string ToggleTerminal = "toggleTerminal";
    public const string NewTerminalTab = "newTerminalTab";
    public const string SplitTerminalRight = "splitTerminalRight";
    public const string SplitTerminalDown = "splitTerminalDown";
    public const string CloseTerminal = "closeTerminal";
    public const string NextTerminal = "nextTerminal";

    /// <summary>Terminal commands also work when the terminal has focus; other shortcuts are not intercepted there.</summary>
    public static bool IsTerminalCommand(string id) =>
        id is ToggleTerminal or NewTerminalTab or SplitTerminalRight or SplitTerminalDown or CloseTerminal or NextTerminal;

    public static IReadOnlyList<(string Id, string Title, string Default)> All =>
    [
        (Find, L.T("projectFiles.searchProject"), Primary("Ctrl+F")),
        (Refresh, L.T("common.refresh"), "F5"),
        (Update, L.T("keys.updateFetchBringChanges"), Primary("Ctrl+T")),
        (Fetch, "Fetch", ""),
        (Push, L.T("keys.pushCurrentBranch"), Primary("Ctrl+Shift+K")),
        (BranchPopup, L.T("common.quickBranchList"), Primary("Ctrl+Shift+OemTilde")),
        (NewBranch, L.T("common.newBranch"), Primary("Ctrl+Shift+N")),
        (Settings, L.T("common.settings"), Primary("Ctrl+OemComma")),
        (Commit, L.T("keys.commit"), Primary("Ctrl+K")),
        // As in IDEA (Alt+F12) and Windows Terminal (Alt+Shift+Plus and Minus for splits).
        (ToggleTerminal, L.T("keys.toggleTerminal"), "Alt+F12"),
        (NewTerminalTab, L.T("keys.newTerminalTab"), Primary("Ctrl+Shift+T")),
        (SplitTerminalRight, L.T("keys.splitTerminalRight"), "Alt+Shift+OemPlus"),
        (SplitTerminalDown, L.T("keys.splitTerminalDown"), "Alt+Shift+OemMinus"),
        (CloseTerminal, L.T("keys.closeTerminal"), Primary("Ctrl+Shift+W")),
        (NextTerminal, L.T("keys.nextTerminal"), "")
    ];

    /// <summary>On macOS, commands use Cmd as in IDEA for Mac; Ctrl is reserved for the system and terminal.</summary>
    public static string Primary(string gesture) => Platform.OsPlatform.IsMac ? gesture.Replace("Ctrl+", "Meta+", StringComparison.Ordinal) : gesture;
}

/// <summary>
/// Parsed shortcuts from <c>settings.json</c>. Invalid shortcuts fall back to defaults; duplicates
/// (one shortcut assigned to two commands) are ignored. Reasons are collected in <see cref="Problems"/>; an empty string disables a command.
/// </summary>
public sealed class KeyBindingMap
{
    private readonly List<(string Command, KeyGesture Gesture)> _bindings = [];
    private readonly Dictionary<string, string> _text = new(StringComparer.Ordinal);

    public KeyBindingMap(IReadOnlyDictionary<string, string>? configured = null)
    {
        var problems = new List<string>();
        foreach (var (id, title, defaultText) in KeyCommand.All)
        {
            var text = configured is not null && configured.TryGetValue(id, out var value) ? value?.Trim() ?? "" : defaultText;
            if (text.Length == 0)
            {
                _text[id] = "";
                continue;
            }

            if (!TryParse(text, out var gesture))
            {
                problems.Add(defaultText.Length > 0
                    ? L.T("keys.couldNotParseShortcut", title, text, Pretty(defaultText))
                    : L.T("keys.couldNotParseShortcutCommand", title, text));
                text = defaultText;
                if (text.Length == 0 || !TryParse(text, out gesture))
                {
                    _text[id] = "";
                    continue;
                }
            }

            var clash = _bindings.FirstOrDefault(b => b.Gesture.Equals(gesture));
            if (clash.Gesture is not null)
            {
                problems.Add(L.T("keys.shortcutAlreadyUsedCommand", title, Pretty(text), TitleOf(clash.Command)));
                _text[id] = "";
                continue;
            }

            _bindings.Add((id, gesture!));
            _text[id] = text;
        }
        Problems = problems;
    }

    public IReadOnlyList<string> Problems { get; }

    private static string TitleOf(string id) => KeyCommand.All.First(c => c.Id == id).Title;

    private static bool TryParse(string text, out KeyGesture? gesture)
    {
        try
        {
            gesture = KeyGesture.Parse(text);
            return gesture.Key != Key.None;
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            gesture = null;
            return false;
        }
    }

    /// <summary>The command assigned to the pressed shortcut, or null.</summary>
    public string? Match(KeyEventArgs e)
    {
        foreach (var (command, gesture) in _bindings)
            if (gesture.Matches(e)) return command;
        return null;
    }

    public KeyGesture? Gesture(string command) => _bindings.FirstOrDefault(b => b.Command == command).Gesture;

    /// <summary>The shortcut for tooltips and menus, such as "Ctrl+Shift+`"; empty if the command is unassigned.</summary>
    public string Describe(string command) => _text.TryGetValue(command, out var text) ? Pretty(text) : "";

    /// <summary>All commands with their assigned shortcuts for Settings.</summary>
    public IReadOnlyList<(string Title, string Gesture)> DescribeAll() =>
        KeyCommand.All.Select(c => (c.Title, Describe(c.Id) is { Length: > 0 } text ? text : L.T("keys.notAssigned"))).ToList();

    /// <summary>Tooltip text such as "Ctrl+Shift+`", using symbols on macOS: "⇧⌘`".</summary>
    public static string Pretty(string text)
    {
        var plain = text.Replace("OemTilde", "`").Replace("OemComma", ",").Replace("OemPlus", "=").Replace("OemMinus", "-");
        if (!Platform.OsPlatform.IsMac) return plain;
        var parts = plain.Split('+');
        var key = parts[^1];
        var modifiers = parts[..^1].Select(m => m.ToLowerInvariant()).ToHashSet();
        // Use macOS menu symbol order: ⌃⌥⇧⌘.
        return (modifiers.Contains("ctrl") ? "⌃" : "") + (modifiers.Contains("alt") ? "⌥" : "") + (modifiers.Contains("shift") ? "⇧" : "") +
               (modifiers.Contains("meta") || modifiers.Contains("cmd") ? "⌘" : "") + key;
    }
}
