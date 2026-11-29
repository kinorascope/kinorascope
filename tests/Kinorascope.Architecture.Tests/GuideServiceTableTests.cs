using System.IO;
using System.Text;
using Kinorascope.Application.OnlineServices;
using Kinorascope.Desktop.Services;
using Kinorascope.Domain.Common;
using Shouldly;
using Xunit;

namespace Kinorascope.Architecture.Tests;

/// <summary>
/// The guide's table of which feature works with which service (guide/online-services.md) is made from the one map of what each feature
/// needs (<see cref="FeatureNeeds"/>) and what each service supplies (<see cref="KnownServices"/>), with the app's own names — so it never
/// says something the app does not do. Set <c>KINORASCOPE_UPDATE_GUIDE=1</c> to write the table into the page.
/// </summary>
public sealed class GuideServiceTableTests
{
    private const string Start = "<!-- feature-table:start (made from the app's map by GuideServiceTableTests; do not edit) -->";
    private const string End = "<!-- feature-table:end -->";

    [Fact]
    public void The_guides_feature_table_is_the_apps_map()
    {
        var path = Path.Combine(RepositoryRoot.Find(), "guide", "online-services.md");
        var page = File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal);
        var start = page.IndexOf(Start, StringComparison.Ordinal);
        var end = page.IndexOf(End, StringComparison.Ordinal);
        start.ShouldBeGreaterThanOrEqualTo(0, "the page marks where the table goes");
        end.ShouldBeGreaterThan(start);

        var expected = Table();
        var current = page[(start + Start.Length)..end];
        if (current != expected && Environment.GetEnvironmentVariable("KINORASCOPE_UPDATE_GUIDE") == "1")
        {
            File.WriteAllText(path, page[..(start + Start.Length)] + expected + page[end..]);
            return;
        }

        current.ShouldBe(expected, "run the tests with KINORASCOPE_UPDATE_GUIDE=1 to write the table");
    }

    /// <summary>The table: a row per feature, a column per service — works alone, works together with …, helps, or not used.</summary>
    private static string Table()
    {
        var services = KnownServices.All;
        var text = new StringBuilder("\n");
        text.Append("| Feature | ").Append(string.Join(" | ", services.Select(service => ServiceTexts.Name(service.Id)))).Append(" |\n");
        text.Append("|---|").Append(string.Concat(services.Select(_ => "---|"))).Append('\n');
        foreach (var feature in FeatureNeeds.Features)
        {
            var groups = FeatureNeeds.Groups(feature, services);
            var helpers = FeatureNeeds.Helpers(feature, services);
            text.Append("| ").Append(ServiceTexts.Feature(feature)).Append(" | ")
                .Append(string.Join(" | ", services.Select(service => Cell(service.Id, groups, helpers)))).Append(" |\n");
        }

        text.Append('\n')
            .Append("✓ works with this service alone · *with …* works together with the service named ·\n")
            .Append("*helps* is used when it is on, but the feature works without it · — not used.\n\n")
            .Append(string.Join(" and ", services.Where(service => KnownServices.FullOnly.Contains(service.Id)).Select(service => ServiceTexts.Name(service.Id))))
            .Append(" are part of the Full edition only; the edition from the Microsoft Store has the others.\n");
        return text.ToString();
    }

    private static string Cell(ServiceId service, IReadOnlyList<IReadOnlyList<ServiceId>> groups, IReadOnlyList<ServiceId> helpers)
    {
        if (groups.Any(group => group.Count == 1 && group[0] == service))
        {
            return "✓";
        }

        var partners = groups.Where(group => group.Contains(service))
            .Select(group => string.Join(" + ", group.Where(other => other != service).Select(ServiceTexts.Name)))
            .ToList();
        return partners.Count > 0 ? $"*with {string.Join(" or ", partners)}*"
            : helpers.Contains(service) ? "*helps*"
            : "—";
    }
}
