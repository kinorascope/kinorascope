using System.IO;
using System.Xml.Linq;
using Shouldly;
using Xunit;

namespace Kinorascope.Architecture.Tests;

/// <summary>
/// The Settings page has a fixed command bar under its tabs, so a tab taller than the window is cut off unless it scrolls itself:
/// the Encode tab grew past a 1080p screen and its lower settings could no longer be reached.
/// </summary>
public sealed class SettingsViewRuleTests
{
    private const string SettingsView = @"src\Kinorascope.Desktop\Views\SettingsView.xaml";

    [Fact]
    public void Every_settings_tab_scrolls_its_own_content()
    {
        var document = XDocument.Load(Path.Combine(RepositoryRoot.Find(), SettingsView), LoadOptions.SetLineInfo);
        var tabs = document.Descendants().Where(element => element.Name.LocalName == "TabItem").ToList();
        tabs.Count.ShouldBeGreaterThan(5);

        var cut = tabs
            .Where(tab => tab.Elements().Count() != 1 || tab.Elements().Single().Name.LocalName != "ScrollViewer")
            .Select(tab => $"line {((System.Xml.IXmlLineInfo)tab).LineNumber}: {(string?)tab.Attribute("Header")}")
            .ToList();
        cut.ShouldBeEmpty(string.Join(Environment.NewLine, cut));
    }
}
