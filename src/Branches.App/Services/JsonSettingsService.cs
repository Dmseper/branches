using System.Text.Json;
using System.Text.Json.Serialization;
using Branches.App.Models;

namespace Branches.App.Services;

public sealed class JsonSettingsService : ISettingsService
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private static readonly JsonSerializerOptions LoadOptions = new() { Converters = { new StringDictionaryConverter() } };
    private readonly string _filePath;
    private readonly SemaphoreSlim _lock = new(1, 1);

    /// <summary>The default settings file, which can be opened from Settings and edited manually, for example to change shortcuts.</summary>
    public static string DefaultFilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Branches", "settings.json");

    public JsonSettingsService(string? filePath = null)
    {
        _filePath = filePath ?? DefaultFilePath;
    }

    /// <summary>Reads only the UI language synchronously before creating windows. Missing or invalid files use "auto".</summary>
    public static string ReadLanguage(string? filePath = null)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(filePath ?? DefaultFilePath));
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                   document.RootElement.TryGetProperty(nameof(AppSettings.Language), out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? "auto"
                : "auto";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return "auto";
        }
    }

    /// <summary>Reads only appearance settings synchronously before creating windows, giving the first window the correct accent and density.</summary>
    public static AppearanceSettings ReadAppearance(string? filePath = null)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(filePath ?? DefaultFilePath));
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                   document.RootElement.TryGetProperty(nameof(AppSettings.Appearance), out var value) && value.ValueKind == JsonValueKind.Object
                ? value.Deserialize<AppearanceSettings>(Options) ?? new AppearanceSettings()
                : new AppearanceSettings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new AppearanceSettings();
        }
    }

    public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_filePath)) return new AppSettings();
        try
        {
            await using var stream = File.OpenRead(_filePath);
            var loaded = await JsonSerializer.DeserializeAsync<AppSettings>(stream, LoadOptions, cancellationToken);
            return Normalize(loaded);
        }
        catch (JsonException) { return new AppSettings(); }
        catch (IOException) { return new AppSettings(); }
        catch (UnauthorizedAccessException) { return new AppSettings(); }
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            var directory = Path.GetDirectoryName(_filePath)!;
            Directory.CreateDirectory(directory);
            var temp = _filePath + ".tmp";
            await using (var stream = File.Create(temp))
                await JsonSerializer.SerializeAsync(stream, settings, Options, cancellationToken);
            File.Move(temp, _filePath, true);
        }
        finally
        {
            _lock.Release();
        }
    }

    private static LayoutSettings NormalizeLayout(LayoutSettings? layout)
    {
        layout ??= new LayoutSettings();
        // An invalid or outdated value must not hide the panel beyond the window bounds.
        if (double.IsNaN(layout.BranchesPanelWidth))
            layout.BranchesPanelWidth = new LayoutSettings().BranchesPanelWidth;
        layout.BranchesPanelWidth = Math.Clamp(layout.BranchesPanelWidth, LayoutSettings.MinPanelWidth, LayoutSettings.MaxPanelWidth);
        if (double.IsNaN(layout.DetailsPanelWidth))
            layout.DetailsPanelWidth = new LayoutSettings().DetailsPanelWidth;
        layout.DetailsPanelWidth = Math.Clamp(layout.DetailsPanelWidth, LayoutSettings.MinPanelWidth, LayoutSettings.MaxPanelWidth);
        return layout;
    }

    private static EditorSettings NormalizeEditor(EditorSettings? editor)
    {
        editor ??= new EditorSettings();
        if (string.IsNullOrWhiteSpace(editor.CustomArguments)) editor.CustomArguments = "{file}";
        // If a hand-edited file repeats a repository, its last editor choice wins.
        var repositoryIdes = new Dictionary<string, string>(PathUtil.Comparer);
        foreach (var (repo, ide) in editor.RepositoryIdes ?? [])
            repositoryIdes[repo] = ide;
        editor.RepositoryIdes = repositoryIdes;
        return editor;
    }

    private static OperationSettings NormalizeOperations(OperationSettings? operations)
    {
        operations ??= new OperationSettings();
        // An invalid numeric value must not select a nonexistent mode.
        if (!Enum.IsDefined(operations.UpdateMode)) operations.UpdateMode = PullMode.Merge;
        return operations;
    }

    private const int MaxTerminalDepth = 8;

    /// <summary>Invalid terminal layouts must neither break loading nor open hundreds of shells; discard invalid nodes.</summary>
    private static TerminalSettings NormalizeTerminal(TerminalSettings? terminal)
    {
        terminal ??= new TerminalSettings();
        var defaults = new TerminalSettings();
        terminal.Height = double.IsFinite(terminal.Height) ? Math.Clamp(terminal.Height, TerminalSettings.MinHeight, TerminalSettings.MaxHeight) : defaults.Height;
        terminal.FontSize = double.IsFinite(terminal.FontSize) ? Math.Clamp(terminal.FontSize, TerminalSettings.MinFontSize, TerminalSettings.MaxFontSize) : defaults.FontSize;
        terminal.Tabs = (terminal.Tabs ?? []).Where(t => t is not null)
            .Select(t => NormalizeTerminalNode(t.Root, 0) is { } root ? new TerminalTabState { Root = root } : null)
            .OfType<TerminalTabState>().Take(32).ToList();
        terminal.SelectedTab = terminal.Tabs.Count == 0 ? 0 : Math.Clamp(terminal.SelectedTab, 0, terminal.Tabs.Count - 1);
        return terminal;
    }

    private static TerminalNodeState? NormalizeTerminalNode(TerminalNodeState? node, int depth)
    {
        if (node is null || depth > MaxTerminalDepth) return null;
        var children = (node.Children ?? []).Select(c => NormalizeTerminalNode(c, depth + 1)).OfType<TerminalNodeState>().ToList();
        if (children.Count == 0)
            return new TerminalNodeState { ProfileId = node.ProfileId, Folder = string.IsNullOrWhiteSpace(node.Folder) ? null : node.Folder };
        // A split containing a single node reduces to that node.
        if (children.Count == 1) return children[0];
        var ratios = node.Ratios ?? [];
        if (ratios.Count != children.Count || ratios.Any(r => !double.IsFinite(r) || r <= 0))
            ratios = Enumerable.Repeat(1.0, children.Count).ToList();
        var sum = ratios.Sum();
        return new TerminalNodeState { Horizontal = node.Horizontal, Children = children, Ratios = ratios.Select(r => r / sum).ToList() };
    }

    /// <summary>Always includes the full command list with defaults in the file, making shortcuts visible and easy to edit.</summary>
    private static Dictionary<string, string> NormalizeKeyBindings(Dictionary<string, string>? loaded)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (command, gesture) in loaded ?? [])
            if (gesture is not null) result[command] = gesture;
        foreach (var (id, _, defaultGesture) in KeyCommand.All) result.TryAdd(id, defaultGesture);
        return result;
    }

    private static bool IsValidRepositoryPath(string? path)
    {
        if (path is null) return false;
        try
        {
            _ = PathUtil.Normalize(path);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static AppSettings Normalize(AppSettings? loaded)
    {
        var selectedRepository = loaded?.SelectedRepository;
        var result = new AppSettings
        {
            Repositories = (loaded?.Repositories ?? []).Where(IsValidRepositoryPath).ToList(),
            PinnedRepositories = (loaded?.PinnedRepositories ?? []).Where(IsValidRepositoryPath).ToList(),
            SelectedRepository = IsValidRepositoryPath(selectedRepository) ? selectedRepository : null,
            Layout = NormalizeLayout(loaded?.Layout),
            Editor = NormalizeEditor(loaded?.Editor),
            FileViewing = loaded?.FileViewing ?? new FileViewingSettings(),
            Operations = NormalizeOperations(loaded?.Operations),
            KeyBindings = NormalizeKeyBindings(loaded?.KeyBindings),
            Language = string.IsNullOrWhiteSpace(loaded?.Language) ? "auto" : loaded.Language,
            Appearance = loaded?.Appearance ?? new AppearanceSettings(),
            CloseToTray = loaded?.CloseToTray ?? true,
            Terminal = NormalizeTerminal(loaded?.Terminal)
        };
        // Merge equivalent repository keys while rebuilding dictionaries with platform path comparison.
        foreach (var (project, exclusions) in loaded?.ProjectExclusions ?? [])
        {
            if (exclusions is null) continue;
            if (!result.ProjectExclusions.TryGetValue(project, out var merged))
                result.ProjectExclusions[project] = merged = new HashSet<string>(PathUtil.Comparer);
            merged.UnionWith(exclusions);
        }
        foreach (var (repo, set) in loaded?.Favorites ?? [])
        {
            if (!result.Favorites.TryGetValue(repo, out var merged))
                result.Favorites[repo] = merged = new HashSet<string>(StringComparer.Ordinal);
            merged.UnionWith(set ?? []);
        }
        return result;
    }

    private sealed class StringDictionaryConverter : JsonConverter<Dictionary<string, string>>
    {
        // Keep valid entries in hand-edited shortcut and editor dictionaries.
        public override Dictionary<string, string> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using var document = JsonDocument.ParseValue(ref reader);
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return result;

            foreach (var property in document.RootElement.EnumerateObject())
                if (property.Value.ValueKind == JsonValueKind.String)
                    result[property.Name] = property.Value.GetString()!;
            return result;
        }

        public override void Write(Utf8JsonWriter writer, Dictionary<string, string> value, JsonSerializerOptions options) =>
            throw new NotSupportedException();
    }
}
