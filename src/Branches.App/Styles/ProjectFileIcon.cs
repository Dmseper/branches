using Avalonia.Media;
using Avalonia.Media.Immutable;
using Branches.App.Services;
using FolderPalette = Branches.App.Styles.ThemePalette.FolderIcons;
using Palette = Branches.App.Styles.ThemePalette.FileIcons;

namespace Branches.App.Styles;

/// <summary>Shared vector glyphs drawn on the project tree's 24-unit icon canvas.</summary>
internal sealed class ProjectFileIcon(string path, Color color)
{
    // Avalonia geometries belong to the dispatcher that creates them.
    private readonly ThreadLocal<Geometry> _geometry = new(() => StreamGeometry.Parse(path));
    public Geometry Geometry => _geometry.Value!;
    public IBrush Brush { get; } = new ImmutableSolidColorBrush(color);

    private const string Folder = "M20 20a2 2 0 0 0 2-2V8a2 2 0 0 0-2-2h-7.9a2 2 0 0 1-1.69-.9L9.6 3.9A2 2 0 0 0 7.93 3H4a2 2 0 0 0-2 2v13a2 2 0 0 0 2 2z ";

    private static readonly Dictionary<string, ProjectFileIcon> ByFolderName = CreateLookup(
        (new(Folder + "M10 10l5 3-5 3z", FolderPalette.App), ["app", "apps"]),
        (new(Folder + "M8 11h8M8 15h8", FolderPalette.Services), ["service", "services"]),
        (new(Folder + "M8 13h8M8 13l2-2M8 13l2 2M16 13l-2-2M16 13l-2 2", FolderPalette.Api), ["api", "apis", "routes", "endpoints", "controllers"]),
        (new(Folder + "M7 16l3-4 2 2 2-3 3 5", FolderPalette.Assets), ["assets", "images", "media", "public", "static"]),
        (new(Folder + "M8 10h8v6H8zM8 13h8", FolderPalette.Pages), ["pages", "views", "screens"]),
        (new(Folder + "M10 10H9v2l-1 1 1 1v2h1M14 10h1v2l1 1-1 1v2h-1", FolderPalette.Types), ["types", "models", "schemas"]),
        (new(Folder + "M8 16l6-6m-2 0h2v2m2 2v2h-2", FolderPalette.Utils), ["util", "utils", "helpers"]),
        (new(Folder + "M10 11l-3 2 3 2m4-4 3 2-3 2", FolderPalette.Source), ["src", "source", "lib"]),
        (new(Folder + "M9 11h.1m5.9 0h.1M9 15h.1m5.9 0h.1", FolderPalette.Components), ["components", "widgets", "ui"]),
        (new(Folder + "M8 13l3 3 5-6", FolderPalette.Tests), ["test", "tests", "spec", "specs", "__tests__"]),
        (new(Folder + "M8 11h8M8 15h8M10 10v2m4 2v2", FolderPalette.Config), ["config", "configs", "settings"]),
        (new(Folder + "M12 11v5m0-5-4-1v5l4 1 4-1v-5z", FolderPalette.Docs), ["doc", "docs", "documentation"]),
        (new(Folder + "M8 16l4-6 4 6m-6-2h4", FolderPalette.Styles), ["style", "styles", "css", "themes"]),
        (new(Folder + "M8 11l3 2-3 2m5 1h3", FolderPalette.Scripts), ["script", "scripts", "tools"]),
        (new(Folder + "M8 11l4-2 4 2v4l-4 2-4-2z M8 11l4 2 4-2m-4 2v4", FolderPalette.Packages), ["package", "packages", "pkgs", "modules"]),
        (new(Folder + "M9 16v-6l6 6v-6", FolderPalette.Nginx), ["nginx", ".nginx"]),
        (new(Folder + "M11 15l-1 1a2.1 2.1 0 0 1-3-3l2-2a2.1 2.1 0 0 1 3 0m1 1 1-1a2.1 2.1 0 0 1 3 3l-2 2a2.1 2.1 0 0 1-3 0", FolderPalette.Dependencies), ["deps", "dependencies", "node_modules", "vendor"]),
        (new(Folder + "M7 14h10l-2 3h-6z M9 11h2m3 0h2", FolderPalette.Containers), ["docker", ".docker", "containers", "podman"]),
        (new(Folder + "M12 10v3 M8 16v-3h8v3", FolderPalette.Infrastructure), ["infra", "infrastructure", "deploy", "deployment", "deployments", "k8s", "kubernetes", "helm", "terraform", "ansible"]),
        (new(Folder + "M8 11a4 1.5 0 1 0 8 0 4 1.5 0 1 0-8 0v4c0 2 8 2 8 0v-4", FolderPalette.Database), ["db", "database", "databases"]),
        (new(Folder + "M7 11h9m-2-2 2 2-2 2 M17 15H8m2-2-2 2 2 2", FolderPalette.Migrations), ["migration", "migrations", "seed", "seeds", "seeders"]),
        (new(Folder + "M9 14h6l2 3H7z M12 9v4m-2-2 2-2 2 2", FolderPalette.Build), ["build", "dist", "out", "bin", "obj", "target"]),
        (new(Folder + "M12 9a4 4 0 1 0 0 8 4 4 0 1 0 0-8z m-4 4h8m-4-4v8", FolderPalette.Locales), ["locale", "locales", "i18n", "l10n", "translations"]),
        (new(Folder + "M10 12h4m0 0 2 3M9 12h.2 M16 15h.2", FolderPalette.Ci), [".github", ".gitlab", ".circleci", "ci", "workflows"]));

    private static readonly Dictionary<string, ProjectFileIcon> ByName = CreateLookup(
        (new("M3 13h14l3-3h2l-1 5c-1 4-5 5-9 5H8c-3 0-5-2-5-7z M6 10V7h3v3z M12 10V7h3v3z M12 4V2h3v2z", Palette.Docker), ["Dockerfile"]),
        (new("M4 18l8-8 M5 16l3 3 M12 10l-3-3 4-4 7 7-4 4z", Palette.Make), ["Makefile"]),
        (new("M12 2l10 10-10 10L2 12z M8 6l8 8 M11 9v7", Palette.Git), [".gitignore", ".gitattributes"]));

    private static readonly Dictionary<string, ProjectFileIcon> ByExtension = CreateLookup(
        (new("M10 7a5 5 0 1 0 0 10 M15 8l-1 8 M20 8l-1 8 M12 11h10 M12 14h10", Palette.CSharp), [".cs"]),
        (new("M3 7h9 M7.5 7v10 M21 8c-2-2-7-2-7 1 0 3 7 2 7 5 0 3-5 4-8 2", Palette.TypeScript), [".ts", ".mts", ".cts"]),
        (new("M10 7v7a3 3 0 0 1-6 1 M21 8c-2-2-7-2-7 1 0 3 7 2 7 5 0 3-5 4-8 2", Palette.JavaScript), [".js", ".mjs", ".cjs"]),
        (new("M7 6l-5 6 5 6 M17 6l5 6-5 6 M9 10h6 M12 10v6", Palette.Tsx), [".tsx"]),
        (new("M7 6l-5 6 5 6 M17 6l5 6-5 6 M14 9v5a2 2 0 0 1-4 0", Palette.Jsx), [".jsx"]),
        (new("M3 5l9 15 9-15 M8 5l4 7 4-7", Palette.Vue), [".vue"]),
        (new("M17 4l-8 5a3 3 0 0 0 3 5l3-2a3 3 0 0 1 3 5l-8 5 M14 2L6 7a5 5 0 0 0-1 7 M10 22l8-5a5 5 0 0 0 1-7", Palette.Svelte), [".svelte"]),
        (new("M4 17l5-13h6l5 13 M8 13h8 M9 18l3 3 3-3", Palette.Astro), [".astro"]),
        (new("M11 4l-8 12h15l3-5h-5l-3 5-3 4", Palette.Razor), [".razor", ".cshtml"]),
        (new("M8 8V6a3 3 0 0 1 3-3h4a3 3 0 0 1 3 3v3a3 3 0 0 1-3 3h-5a3 3 0 0 0-3 3v3H5a3 3 0 0 1-3-3v-4a3 3 0 0 1 3-3z M17 9h2a3 3 0 0 1 3 3v3a3 3 0 0 1-3 3h-3v1a2 2 0 0 1-2 2h-4a3 3 0 0 1-3-3 M12 6h.2 M12 18h.2", Palette.Python), [".py", ".pyw", ".pyi"]),
        (new("M10 8a4 4 0 1 0 0 8v-3H7 M22 12a4 5 0 1 1-8 0 4 5 0 1 1 8 0z", Palette.Go), [".go"]),
        (new("M5 10h11v3a4 4 0 0 1-4 4H9a4 4 0 0 1-4-4z M16 10h3a2 2 0 0 1 0 4h-3 M3 20h17 M11 7c-4-3 3-3 1-5", Palette.Java), [".java"]),
        (new("M5 20V4h8a4 4 0 0 1 0 8H5 M12 12l6 8h3 M2 7h3M2 17h3", Palette.Rust), [".rs"]),
        (new("M18 6a8 8 0 1 0 0 12", Palette.C), [".c", ".h"]),
        (new("M10 7a5.5 5.5 0 1 0 0 10 M12 12h4 M14 10v4 M18 12h4 M20 10v4", Palette.Cpp), [".cc", ".cpp", ".cxx", ".c++", ".hh", ".hpp", ".hxx", ".h++", ".ipp", ".tpp", ".ixx", ".cppm"]),
        (new("M3 12l4-6h10l4 6-4 6H7z M15 9a4 4 0 1 0 0 6", Palette.ObjectiveC), [".m", ".mm"]),
        (new("M5 4l7 8-7 8 M10 4l7 8-7 8 M14 14h7m-7 4h7", Palette.Haskell), [".hs", ".lhs"]),
        (new("M5 6v12 M5 12l9-6 M5 12l9 6 M16 6h3v12h-3", Palette.Kotlin), [".kt", ".kts"]),
        (new("M3 13l6 3-5-8 12 8L12 5l9 11-2 4c-6 2-13-1-16-7z", Palette.Swift), [".swift"]),
        (new("M6 7l4-3h7l4 5-9 12L3 9z M3 9h18 M10 4l2 17 5-17", Palette.Ruby), [".rb", ".rake", ".gemspec", ".ru"]),
        (new("M3 17V7h4a3 3 0 0 1 0 6H3 M12 7v10m0-5h3m0-5v10 M19 17V7h2", Palette.Php), [".php", ".phtml"]),
        (new("M4 12l6-8h6l5 5v9l-4 2H9z M4 12h8l5 8 M12 12V4", Palette.Dart), [".dart"]),
        (new("M11 6h9 M11 6v12 M11 12h6 M2 12l5-5m-5 5l5 5", Palette.FSharp), [".fs", ".fsi", ".fsx"]),
        (new("M4 8l8-4 8 2-8 4z M4 13l8-2 8 1-8 4z M4 18l8-2 8 1-8 4z", Palette.Scala), [".scala", ".sc"]),
        (new("M12 3l2.5 6.5 7 .5-5.5 4.5 1.8 6.5-5.8-4-5.8 4 1.8-6.5L2.5 10l7-.5z", Palette.Groovy), [".groovy", ".gradle", ".gvy"]),
        (new("M6 19h7a4 4 0 0 0 0-8H6m0-6h10 M12 11l5 7 M6 5v14", Palette.Perl), [".pl", ".pm", ".pod"]),
        (new("M4 5v14h9 M16 10a4 4 0 1 1 0 8 4 4 0 1 1 0-8z M22 5h.2", Palette.Lua), [".lua", ".luau"]),
        (new("M5 19V5h8a4 4 0 0 1 0 8H5 M12 13l6 6 M19 4h2v2", Palette.R), [".r", ".rmd", ".qmd"]),
        (new("M8 5h.2 M16 5h.2 M12 10h.2 M17 9v7a4 4 0 0 1-8 0", Palette.Julia), [".jl"]),
        (new("M12 3c-2 5-7 7-7 12a7 7 0 0 0 14 0c0-4-4-6-7-12z M9 15l3 3 3-3", Palette.Elixir), [".ex", ".exs", ".heex", ".eex"]),
        (new("M7 7h12 M7 12h9 M7 17h12 M4 4v16", Palette.Erlang), [".erl", ".hrl"]),
        (new("M7 5c-6 4-6 10 0 14 M17 5c6 4 6 10 0 14 M9 15l2-6 4 6", Palette.Lisp), [".lisp", ".lsp", ".cl", ".el", ".scm", ".ss", ".rkt"]),
        (new("M12 3a9 9 0 1 0 0 18 9 9 0 1 0 0-18z M7 15l3-6 3 5 3-3 2 2", Palette.Clojure), [".clj", ".cljs", ".cljc", ".edn"]),
        (new("M3 17l4-10 5 6 5-6 4 10 M3 17h6m6 0h6", Palette.OCaml), [".ml", ".mli", ".re", ".rei"]),
        (new("M4 6h16L4 18h16 M7 9l-4 3 4 3 M17 9l4 3-4 3", Palette.Zig), [".zig"]),
        (new("M4 18V6l8 12V6 M15 14h6 M18 11v6", Palette.Nim), [".nim", ".nims", ".nimble"]),
        (new("M12 3l8 5v8l-8 5-8-5V8z M4 8l8 5 8-5 M12 13v8", Palette.Crystal), [".cr"]),
        (new("M4 5v14h7a7 7 0 0 0 0-14z M20 18h1", Palette.D), [".d", ".di"]),
        (new("M5 19V5h8a4 4 0 0 1 0 8H5 M15 19h5", Palette.Pascal), [".pas", ".pp", ".dpr", ".lpr"]),
        (new("M2 7l4 10 4-10 M14 7v10h4a2.5 2.5 0 0 0 0-5h-4m0-5h4a2.5 2.5 0 0 1 0 5", Palette.VisualBasic), [".vb", ".vbs"]),
        (new("M6 20V4h12 M6 11h9 M15 20h5 M17.5 17v6", Palette.Fortran), [".f", ".for", ".f77", ".f90", ".f95", ".f03", ".f08"]),
        (new("M3 4h18v16H3z M6 9h2m3 0h7 M6 14h2m3 0h7", Palette.Cobol), [".cob", ".cbl"]),
        (new("M3 17l9-12 9 12 M7 13h10 M7 20h10", Palette.Assembly), [".asm", ".s", ".nasm"]),
        (new("M6 6c0-4 12-4 12 0s-12 4-12 0v12c0 4 12 4 12 0V6 M6 12c0 4 12 4 12 0", Palette.Sql), [".sql", ".psql"]),
        (new("M12 3l9 5v8l-9 5-9-5V8z M12 3L3 16h18z", Palette.Graphql), [".graphql", ".gql"]),
        (new("M7 17V7h6a3 3 0 0 1 0 6H7 M17 10h4 M17 15h4 M4 4v16", Palette.Proto), [".proto"]),
        (new("M5 5h4 M5 5v14h4 M19 5h-4 M19 5v14h-4 M9 10h6 M9 14h6", Palette.Config), [".toml", ".ini", ".cfg", ".conf", ".env", ".hcl", ".tf", ".tfvars"]),
        (new("M4 5h16v14H4z M7 8l4 4-4 3 M13 16h4", Palette.PowerShell), [".ps1", ".psm1", ".psd1"]),
        (new("M4 4h16l-2 15-6 2-6-2z M9 10l-2 2 2 2 M15 10l2 2-2 2", Palette.Html), [".html", ".htm", ".xhtml"]),
        (new("M12 3l9 5-9 5-9-5z M3 12l9 5 9-5 M3 16l9 5 9-5", Palette.Css), [".css", ".scss", ".sass", ".less"]),
        (new("M9 4H7a2 2 0 0 0-2 2v3c0 2-1 3-3 3 2 0 3 1 3 3v3a2 2 0 0 0 2 2h2 M15 4h2a2 2 0 0 1 2 2v3c0 2 1 3 3 3-2 0-3 1-3 3v3a2 2 0 0 1-2 2h-2", Palette.Json), [".json", ".jsonc"]),
        (new("M12 6v12 M6 9l12 6 M6 15l12-6 M12 3h.2 M12 21h.2", Palette.Yaml), [".yaml", ".yml"]),
        (new("M7 8l-4 4 4 4 M17 8l4 4-4 4 M14 6l-4 12", Palette.Xml), [".xml", ".xaml", ".axaml", ".csproj", ".props", ".targets"]),
        (new("M3 17V7l5 5 5-5v10 M18 7v10 M15 14l3 3 3-3", Palette.Markdown), [".md", ".markdown", ".mdx"]),
        (new("M3 5h18v14H3z M3 16l6-6 5 5 3-3 4 4 M16 8h.2", Palette.Image), [".png", ".jpg", ".jpeg", ".gif", ".webp", ".svg", ".ico", ".bmp", ".avif", ".tif", ".tiff", ".heic", ".heif"]),
        (new("M4 4h16v16H4z M11 6h2 M11 9h2 M11 12h2 M10 15h4v3h-4z", Palette.Archive), [".zip", ".tar", ".gz", ".tgz", ".bz2", ".xz", ".7z", ".rar", ".zst"]),
        (new("M5 3h10l4 4v14H5z M9 10h6 M9 13h6 M9 16h4", Palette.Text), [".txt", ".log", ".rst"]),
        (new("M3 5h18v14H3z M7 9l3 3-3 3 M13 15h4", Palette.Shell), [".sh", ".bash", ".zsh", ".fish", ".bashrc", ".zshrc", ".bat", ".cmd"]));

    internal static ProjectFileIcon? ForEntry(ProjectFileEntry entry)
    {
        var name = entry.Name;
        if (entry.IsDirectory) return ByFolderName.GetValueOrDefault(name);
        return ByName.TryGetValue(name, out var icon) ? icon : ByExtension.GetValueOrDefault(Path.GetExtension(name));
    }

    private static Dictionary<string, ProjectFileIcon> CreateLookup(params (ProjectFileIcon Icon, string[] Keys)[] groups)
    {
        var lookup = new Dictionary<string, ProjectFileIcon>(StringComparer.OrdinalIgnoreCase);
        foreach (var (icon, keys) in groups)
        {
            foreach (var key in keys)
                lookup.Add(key, icon);
        }

        return lookup;
    }
}
