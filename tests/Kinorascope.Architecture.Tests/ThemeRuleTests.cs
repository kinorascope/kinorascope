using System.IO;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Shouldly;
using Xunit;

namespace Kinorascope.Architecture.Tests;

/// <summary>
/// every colour of the desktop app lives in one palette per theme (<c>Themes/Palette.*.xaml</c>, like CSS variables) and
/// the palettes have the same roles, so a new theme or a changed colour is one place. A source-level scan, like Rule #1's.
/// </summary>
public sealed partial class ThemeRuleTests
{
    private const string Desktop = @"src\Kinorascope.Desktop";

    /// <summary>The only places that may write a colour: the palettes, other parties' marks, and the theme classes themselves.</summary>
    private static readonly string[] ColourFiles =
    [
        @"src\Kinorascope.Desktop\Themes\Palette.Light.xaml",
        @"src\Kinorascope.Desktop\Themes\Palette.Dark.xaml",
        @"src\Kinorascope.Desktop\Themes\Brand.xaml",
    ];

    [Fact]
    public void No_colour_is_written_outside_the_palettes()
    {
        var root = RepositoryRoot.Find();
        var violations = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, Desktop), "*.*", SearchOption.AllDirectories)
                     .Where(file => file.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)))
        {
            var relative = Path.GetRelativePath(root, file);
            if (relative.Contains(@"\obj\", StringComparison.OrdinalIgnoreCase) || relative.Contains(@"\bin\", StringComparison.OrdinalIgnoreCase) ||
                ColourFiles.Contains(relative, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            var xaml = file.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase);
            var lineNumber = 0;
            var inComment = false;
            foreach (var line in File.ReadLines(file))
            {
                lineNumber++;
                var code = xaml ? StripXamlComment(line, ref inComment) : StripComment(line);
                if (HexColour().IsMatch(code) || (xaml ? NamedXamlColour().IsMatch(code) : CodeColour().IsMatch(code)))
                {
                    violations.Add($"{relative}:{lineNumber}: {line.Trim()}");
                }
            }
        }

        violations.ShouldBeEmpty("Colours belong in Themes/Palette.Light.xaml and Palette.Dark.xaml (a role used with DynamicResource or AppTheme.Brush)");
    }

    [Fact]
    public void Both_palettes_have_the_same_roles()
    {
        var root = RepositoryRoot.Find();
        var light = Keys(Path.Combine(root, ColourFiles[0]));
        var dark = Keys(Path.Combine(root, ColourFiles[1]));

        light.Except(dark).ShouldBeEmpty("roles only in the light palette");
        dark.Except(light).ShouldBeEmpty("roles only in the dark palette");
        light.Count.ShouldBeGreaterThan(40);
    }

    [Fact]
    public void Every_role_the_code_names_is_in_the_palettes()
    {
        var root = RepositoryRoot.Find();
        var roles = Keys(Path.Combine(root, ColourFiles[0]));
        var used = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, Desktop), "*.*", SearchOption.AllDirectories)
                     .Where(file => !file.Contains(@"\obj\", StringComparison.OrdinalIgnoreCase) && !file.Contains(@"\bin\", StringComparison.OrdinalIgnoreCase) &&
                                    (file.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))))
        {
            foreach (Match match in AppRole().Matches(File.ReadAllText(file)))
            {
                used.Add(match.Groups[1].Value);
            }
        }

        used.Except(roles).ShouldBeEmpty("roles named in views or code but missing from the palettes");
    }

    /// <summary>
    /// WPF-UI 4.3 has no implicit style for a DataGrid's parts (row, cell, headers): its DataGrid style hands them out by name
    /// (<c>DefaultDataGridRowStyle</c> …). A view's row style based on <c>{x:Type DataGridRow}</c> therefore fell to Windows' own row —
    /// white in both themes, its white text unreadable in dark. Every grid's row is <c>TableRow</c> (App.xaml:
    /// WPF-UI's row, the selected row's 3 px accent bar given back), set for every DataGrid by the app's DataGrid style; a view's own
    /// row style is based on it. (Only App.xaml's own dictionary sees WPF-UI's keys — <c>Themes/Styles.xaml</c> does not, measured.)
    /// </summary>
    [Fact]
    public void Every_table_row_is_the_app_table_row()
    {
        var root = RepositoryRoot.Find();
        var violations = new List<string>();
        foreach (var file in XamlFiles(root).Where(file => !file.EndsWith(@"\App.xaml", StringComparison.OrdinalIgnoreCase)))
        {
            var text = File.ReadAllText(file);
            violations.AddRange(TablePartBase().Matches(text).Select(match => $"{Path.GetRelativePath(root, file)}: BasedOn {{x:Type {match.Groups[1].Value}}}"));
            violations.AddRange(RowStyle().Matches(text).Where(match => !match.Value.Contains("BasedOn=\"{StaticResource TableRow}\"", StringComparison.Ordinal))
                .Select(match => $"{Path.GetRelativePath(root, file)}: {match.Value}"));
        }

        violations.ShouldBeEmpty("a row style is based on {StaticResource TableRow} (App.xaml); WPF-UI has no implicit row, a type base falls to Windows' white row");

        var app = File.ReadAllText(Path.Combine(root, Desktop, "App.xaml"));
        app.ShouldContain("<Style x:Key=\"TableRow\" TargetType=\"DataGridRow\" BasedOn=\"{StaticResource DefaultDataGridRowStyle}\">");
        app.ShouldContain("<Style TargetType=\"DataGrid\" BasedOn=\"{StaticResource DefaultDataGridStyle}\">");
        app.ShouldContain("<Setter Property=\"RowStyle\" Value=\"{StaticResource TableRow}\" />");
    }

    /// <summary>
    /// An implicit style in App.xaml based on its own type (<c>TargetType="DataGrid" BasedOn="{StaticResource {x:Type DataGrid}}"</c>)
    /// finds itself once compiled and falls to Windows' own look — the tables of an early version: white headers, black text in dark.
    /// A text parse of the same XAML found WPF-UI's style, so only this rule (and a harness that compiles App.xaml) sees it.
    /// It is based on WPF-UI's named style instead.
    /// </summary>
    [Fact]
    public void An_app_style_is_not_based_on_its_own_type()
    {
        var app = File.ReadAllText(Path.Combine(RepositoryRoot.Find(), Desktop, "App.xaml"));
        SelfBase().Matches(app).Select(match => match.Value).ShouldBeEmpty("base it on WPF-UI's named style (DefaultXStyle)");
    }

    /// <summary>
    /// A style for a control WPF-UI styles is based on a style or brings its own template; without either the control takes Windows'
    /// own look (light scroll bars, white rows) whatever the theme.
    /// </summary>
    [Fact]
    public void A_control_style_keeps_the_theme_look()
    {
        var root = RepositoryRoot.Find();
        var violations = new List<string>();
        foreach (var file in XamlFiles(root))
        {
            foreach (var style in XDocument.Load(file, LoadOptions.SetLineInfo).Descendants().Where(element => element.Name.LocalName == "Style"))
            {
                var type = TypeName((string?)style.Attribute("TargetType") ?? string.Empty);
                var ownTemplate = style.Elements().Any(setter => setter.Name.LocalName == "Setter" && (string?)setter.Attribute("Property") == "Template");
                if (ThemedControls.Contains(type) && style.Attribute("BasedOn") is null && !ownTemplate)
                {
                    violations.Add($"{Path.GetRelativePath(root, file)}:{((System.Xml.IXmlLineInfo)style).LineNumber}: Style TargetType=\"{type}\"");
                }
            }
        }

        violations.ShouldBeEmpty("add BasedOn=\"{StaticResource {x:Type …}}\" (or the named WPF-UI style)");
    }

    /// <summary>Controls WPF-UI gives a look (an explicit style without a base loses it).</summary>
    private static readonly HashSet<string> ThemedControls = new(StringComparer.Ordinal)
    {
        "Button", "ToggleButton", "RepeatButton", "CheckBox", "RadioButton", "TextBox", "PasswordBox", "ComboBox", "ComboBoxItem", "ListBox",
        "ListBoxItem", "ListView", "ListViewItem", "TreeView", "TreeViewItem", "TabControl", "TabItem", "Expander", "Menu", "MenuItem",
        "ContextMenu", "ToolTip", "Slider", "ProgressBar", "ScrollViewer", "ScrollBar", "DataGrid", "DataGridRow", "DataGridCell",
        "DataGridColumnHeader", "NumberBox", "CardExpander", "CardControl", "CardAction", "ToggleSwitch", "InfoBar",
    };

    private static IEnumerable<string> XamlFiles(string root) =>
        Directory.EnumerateFiles(Path.Combine(root, Desktop), "*.xaml", SearchOption.AllDirectories)
            .Where(file => !file.Contains(@"\obj\", StringComparison.OrdinalIgnoreCase) && !file.Contains(@"\bin\", StringComparison.OrdinalIgnoreCase));

    /// <summary><c>DataGridRow</c>, <c>{x:Type DataGridRow}</c>, <c>ui:Button</c>, <c>{x:Type primitives:DataGridColumnHeader}</c> → the type's name.</summary>
    private static string TypeName(string targetType)
    {
        var name = targetType.Replace("{x:Type", string.Empty, StringComparison.Ordinal).Trim(' ', '{', '}');
        var colon = name.IndexOf(':', StringComparison.Ordinal);
        return colon >= 0 ? name[(colon + 1)..] : name;
    }

    private static HashSet<string> Keys(string path)
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        return XDocument.Load(path).Root!.Elements().Select(element => (string?)element.Attribute(x + "Key")).OfType<string>().ToHashSet(StringComparer.Ordinal);
    }

    private static string StripComment(string line)
    {
        var index = line.IndexOf("//", StringComparison.Ordinal);
        return index >= 0 ? line[..index] : line;
    }

    private static string StripXamlComment(string line, ref bool inComment)
    {
        var kept = new System.Text.StringBuilder();
        var rest = line;
        while (rest.Length > 0)
        {
            if (inComment)
            {
                var end = rest.IndexOf("-->", StringComparison.Ordinal);
                if (end < 0)
                {
                    return kept.ToString();
                }

                rest = rest[(end + 3)..];
                inComment = false;
            }
            else
            {
                var start = rest.IndexOf("<!--", StringComparison.Ordinal);
                if (start < 0)
                {
                    kept.Append(rest);
                    break;
                }

                kept.Append(rest[..start]);
                rest = rest[(start + 4)..];
                inComment = true;
            }
        }

        return kept.ToString();
    }

    /// <summary>A hex colour literal (<c>#RGB</c>, <c>#RRGGBB</c>, <c>#AARRGGBB</c>) in a value.</summary>
    [GeneratedRegex(@"[""'=\s(]#(?:[0-9A-Fa-f]{8}|[0-9A-Fa-f]{6}|[0-9A-Fa-f]{3})\b")]
    private static partial Regex HexColour();

    /// <summary>A named colour on a brush property in XAML (<c>Foreground="White"</c>, a setter's <c>Value="Black"</c>); <c>Transparent</c> is no colour.</summary>
    [GeneratedRegex(@"(?:\b(?:Foreground|Background|BorderBrush|Stroke|Fill|Color)=""|Property=""(?:Foreground|Background|BorderBrush|Stroke|Fill|Color)""\s+Value="")(?!\{|Transparent"")[A-Za-z]+""")]
    private static partial Regex NamedXamlColour();

    /// <summary>A colour made in code (<c>Color.FromRgb</c>, <c>Colors.Red</c>, <c>Brushes.Gray</c> — <c>Brushes.Transparent</c> is no colour).</summary>
    [GeneratedRegex(@"\bColor\.From(?:Rgb|Argb|ScRgb)\b|\bColors\.[A-Z]|\bBrushes\.(?!Transparent\b)[A-Z]|BrushConverter\(\)")]
    private static partial Regex CodeColour();

    /// <summary>A style based on a DataGrid part by type (<c>BasedOn="{StaticResource {x:Type DataGridRow}}"</c>).</summary>
    [GeneratedRegex(@"BasedOn=""\{StaticResource \{x:Type (?:\w+:)?(DataGridRow|DataGridCell|DataGridColumnHeader|DataGridRowHeader|DataGridColumnHeadersPresenter)\}\}""")]
    private static partial Regex TablePartBase();

    /// <summary>A type-keyed style based on its own type (<c>TargetType="X" BasedOn="{StaticResource {x:Type X}}"</c>).</summary>
    [GeneratedRegex(@"<Style\s+TargetType=""(?:\{x:Type )?([\w:]+)\}?""\s+BasedOn=""\{StaticResource \{x:Type \1\}\}""")]
    private static partial Regex SelfBase();

    /// <summary>The opening tag of a style for a DataGrid's row.</summary>
    [GeneratedRegex(@"<Style\b[^>]*TargetType=""(?:\{x:Type )?DataGridRow\}?""[^>]*>")]
    private static partial Regex RowStyle();

    /// <summary>A palette role named in a view or in code.</summary>
    [GeneratedRegex(@"\b(App[A-Z][A-Za-z]*(?:Brush|Palette))\b")]
    private static partial Regex AppRole();
}
