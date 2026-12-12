using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Branches.Tests;

/// <summary>Inspect both XAML attributes and setters; a raw value in a style must not bypass the contract.</summary>
public sealed class DesignSourceTests
{
    internal static string Root
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Branches.sln"))) dir = dir.Parent;
            return dir?.FullName ?? throw new InvalidOperationException("Branches.sln not found");
        }
    }

    private static readonly HashSet<string> TokenProperties =
        ["Margin", "Padding", "Spacing", "FontSize", "CornerRadius", "BorderThickness", "StrokeThickness", "LetterSpacing", "LineHeight",
         "Width", "Height", "MinWidth", "MinHeight"];

    internal static IEnumerable<string> Violations(string xaml)
    {
        var doc = XDocument.Parse(xaml, LoadOptions.SetLineInfo);
        foreach (var element in doc.Descendants())
        {
            foreach (var attribute in element.Attributes())
            {
                var property = attribute.Name.LocalName.Split('.').Last();
                // Window dimensions are persisted/content-specific defaults, listed in the audit's geometry policy.
                if (element.Name.LocalName == "Window" && property is "Width" or "Height" or "MinWidth" or "MinHeight") continue;
                if (TokenProperties.Contains(property) && IsLiteral(attribute.Value, includeZero: property == "FontSize"))
                    yield return $"{((IXmlLineInfo)element).LineNumber}: {property}={attribute.Value}";
                if (Regex.IsMatch(attribute.Value, @"#[0-9a-fA-F]{3,8}\b"))
                    yield return $"{((IXmlLineInfo)element).LineNumber}: color in {attribute.Name}";
            }
            var setterProperty = (string?)element.Attribute("Property") ?? "";
            if (element.Name.LocalName == "Setter" && TokenProperties.Contains(setterProperty) &&
                IsLiteral((string?)element.Attribute("Value") ?? "", includeZero: setterProperty == "FontSize"))
                yield return $"{((IXmlLineInfo)element).LineNumber}: {element}";
        }
    }

    private static bool IsLiteral(string value, bool includeZero = false) => Regex.IsMatch(value, @"^-?\d") &&
        value.Split(',').Any(part => double.TryParse(part, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var number) && (includeZero || number != 0));

    [Theory]
    [InlineData("<Border Margin='8,4' />")]
    [InlineData("<Style><Setter Property='FontSize' Value='9' /></Style>")]
    [InlineData("<TextBlock FontSize='0' />")]
    [InlineData("<Style><Setter Property='BoxShadow' Value='0 4 16 0 #60000000' /></Style>")]
    [InlineData("<Border Background='#FFFFFF' />")]
    [InlineData("<Button Height='18' />")]
    public void GuardRejectsLiteralBypasses(string xaml) => Assert.NotEmpty(Violations(xaml));

    [Fact]
    public void EveryViewAndSharedStyleUsesTheDesignContract()
    {
        var app = Path.Combine(Root, "src", "Branches.App");
        var offenders = new[] { "Views", "Styles" }.SelectMany(dir => Directory.EnumerateFiles(Path.Combine(app, dir), "*.axaml", SearchOption.AllDirectories))
            .Where(path => Path.GetFileName(path) is not "Tokens.axaml" and not "Icons.axaml")
            .SelectMany(path => Violations(File.ReadAllText(path)).Select(v => $"{Path.GetRelativePath(app, path)}:{v}"));
        Assert.Empty(offenders);
    }

    [Fact]
    public void CodeBuiltViewsUseResourcesForTypographyAndInsets()
    {
        var pattern = new Regex(@"\bFontSize\s*=\s*\d|\b(?:Margin|Padding|CornerRadius|BorderThickness)\s*=\s*new\s+(?:Avalonia\.)?(?:Thickness|CornerRadius)\(\d", RegexOptions.Compiled);
        var root = Path.Combine(Root, "src", "Branches.App", "Views");
        var offenders = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .SelectMany(path => File.ReadLines(path).Select((line, index) => (path, line, index)))
            .Where(item => pattern.IsMatch(item.line))
            .Select(item => $"{Path.GetFileName(item.path)}:{item.index + 1}: {item.line.Trim()}");
        Assert.Empty(offenders);
    }

    internal static string GeometryKey(string path, XElement element, XAttribute attribute) =>
        $"{Path.GetFileName(path)}:{string.Join('/', element.AncestorsAndSelf().Reverse().Select(e => e.Name.LocalName + '[' + e.ElementsBeforeSelf(e.Name).Count() + ']'))}@{attribute.Name.LocalName}={attribute.Value}";

    internal static IEnumerable<string> GeometryExceptions()
    {
        foreach (var path in Directory.EnumerateFiles(Path.Combine(Root, "src", "Branches.App", "Views"), "*.axaml"))
        foreach (var element in XDocument.Load(path).Descendants())
        foreach (var attribute in element.Attributes())
            if (IsLiteral(attribute.Value) && (attribute.Name.LocalName is "MaxWidth" or "MaxHeight" ||
                element.Name.LocalName == "Window" && attribute.Name.LocalName is "Width" or "Height" or "MinWidth" or "MinHeight"))
                yield return GeometryKey(path, element, attribute);
    }

    [Fact]
    public void ContentConstraintsAndWindowDefaultsMatchReviewedExceptions()
    {
        var path = Path.Combine(Root, "docs", "design", "geometry-exceptions.json");
        var approved = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))!;
        Assert.All(approved.Values, reason => Assert.True(reason.Length >= 20));
        Assert.Equal(GeometryExceptions().Order(), approved.Keys.Order());
    }
}
