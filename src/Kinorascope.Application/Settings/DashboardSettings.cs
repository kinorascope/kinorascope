using Kinorascope.Domain.Catalog;

namespace Kinorascope.Application.Settings;

/// <summary>
/// The dashboard's cards in their order ("unpin what I do not need, add new ones — more
/// combinations of the score distribution, the source types, the worst per library; ideally I make the cards myself"). Without a
/// layout of their own the dashboard shows <see cref="Reports.DashboardCards.DefaultLayout"/>.
/// </summary>
public sealed class DashboardSettings
{
    /// <summary>Gets or sets the cards, or <see langword="null"/> for the default layout.</summary>
    public List<DashboardCardSettings>? Cards { get; set; }
}

/// <summary>One card of the dashboard.</summary>
public sealed class DashboardCardSettings
{
    /// <summary>Most lines or bars a card lists.</summary>
    public const int MaximumTop = 50;

    /// <summary>Gets or sets the card's id (stable while it is moved or edited).</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>Gets or sets what the card shows.</summary>
    public DashboardCardKind Kind { get; set; }

    /// <summary>Gets or sets the card's width.</summary>
    public DashboardCardSize Size { get; set; } = DashboardCardSize.Third;

    /// <summary>Gets or sets the library it is limited to (the library id), or <see langword="null"/> for all libraries.</summary>
    public string? LibraryId { get; set; }

    /// <summary>Gets or sets the kind of items it counts (films or episodes), or <see langword="null"/> for both.</summary>
    public MediaItemKind? ItemKind { get; set; }

    /// <summary>Gets or sets what an own card measures.</summary>
    public DashboardMeasure Measure { get; set; } = DashboardMeasure.Count;

    /// <summary>Gets or sets how an own card groups the items.</summary>
    public DashboardGrouping Grouping { get; set; } = DashboardGrouping.SourceType;

    /// <summary>Gets or sets how an own card shows its numbers.</summary>
    public DashboardDisplay Display { get; set; } = DashboardDisplay.Bars;

    /// <summary>Gets or sets how many lines or bars it lists (the rest is folded into <i>Other</i>).</summary>
    public int Top { get; set; } = 8;

    /// <summary>Gets or sets its own title, or <see langword="null"/> for the generated one.</summary>
    public string? Title { get; set; }

    /// <summary>Returns a copy (the editor changes the copy until the user saves it).</summary>
    /// <returns>The copy.</returns>
    public DashboardCardSettings Copy() => (DashboardCardSettings)MemberwiseClone();
}

/// <summary>What a dashboard card shows.</summary>
public enum DashboardCardKind
{
    /// <summary>The number of present titles.</summary>
    Items = 0,

    /// <summary>The share analysed.</summary>
    Analysed = 1,

    /// <summary>The CAM / TS suspects.</summary>
    CamSuspects = 2,

    /// <summary>The titles marked <i>To replace</i>.</summary>
    ToReplace = 3,

    /// <summary>One line per library.</summary>
    Libraries = 4,

    /// <summary>The score distribution, per library side by side or of one library.</summary>
    ScoreDistribution = 5,

    /// <summary>The source types of the assessed titles.</summary>
    SourceTypes = 6,

    /// <summary>The Claude quota.</summary>
    Quota = 7,

    /// <summary>The last analysis job.</summary>
    LastJob = 8,

    /// <summary>The worst series seasons.</summary>
    WorstSeasons = 9,

    /// <summary>The lowest scored titles.</summary>
    WorstTitles = 10,

    /// <summary>The best scored titles.</summary>
    BestTitles = 11,

    /// <summary>The user's own card: a measure of the titles grouped as he chooses.</summary>
    Custom = 12,
}

/// <summary>The width of a dashboard card (twelfths of the page).</summary>
public enum DashboardCardSize
{
    /// <summary>A quarter.</summary>
    Quarter = 3,

    /// <summary>A third.</summary>
    Third = 4,

    /// <summary>A half.</summary>
    Half = 6,

    /// <summary>Two thirds.</summary>
    TwoThirds = 8,

    /// <summary>Three quarters.</summary>
    ThreeQuarters = 9,

    /// <summary>The whole width.</summary>
    Full = 12,
}

/// <summary>What an own card measures.</summary>
public enum DashboardMeasure
{
    /// <summary>The number of titles.</summary>
    Count = 0,

    /// <summary>Their size on disk.</summary>
    Size = 1,

    /// <summary>Their average final score (scored titles only).</summary>
    AverageScore = 2,
}

/// <summary>How an own card groups the titles.</summary>
public enum DashboardGrouping
{
    /// <summary>By library.</summary>
    Library = 0,

    /// <summary>By the AI's source type.</summary>
    SourceType = 1,

    /// <summary>By quality tier.</summary>
    Tier = 2,

    /// <summary>By whole score (0–1 … 9–10).</summary>
    ScoreBand = 3,

    /// <summary>By resolution.</summary>
    Resolution = 4,

    /// <summary>By HDR format.</summary>
    Hdr = 5,

    /// <summary>By video codec.</summary>
    VideoCodec = 6,

    /// <summary>By decade of the year.</summary>
    Decade = 7,

    /// <summary>By the user's decision.</summary>
    Verdict = 8,

    /// <summary>Films and episodes.</summary>
    ItemKind = 9,
}

/// <summary>How an own card shows its numbers.</summary>
public enum DashboardDisplay
{
    /// <summary>One bar per group.</summary>
    Bars = 0,

    /// <summary>The groups as lines, largest first.</summary>
    List = 1,

    /// <summary>One number for all titles of the card.</summary>
    Figure = 2,
}
