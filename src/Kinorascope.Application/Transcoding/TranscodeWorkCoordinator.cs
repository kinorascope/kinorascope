namespace Kinorascope.Application.Transcoding;

/// <summary>How an encode and <em>Analyse &amp; suggest</em> share the processor when both have work.</summary>
public enum HeavyWorkMode
{
    /// <summary>Both run at the same time (each slower; the analysis's encode times come out too long).</summary>
    Together = 0,

    /// <summary>
    /// One after the other at film boundaries: the analysis waits while a film is being encoded (and verified), the queue waits
    /// before its next film until the analysis line is empty — the analyses go first.
    /// </summary>
    OneAfterTheOther = 1,
}

/// <summary>
/// Lets the encode queue and the analysis line of <em>Analyse &amp; suggest</em> take turns: the
/// user chooses the mode when one starts while the other works; both runners report here what they are doing.
/// </summary>
public sealed class TranscodeWorkCoordinator
{
    private volatile bool _encoding;
    private volatile bool _analysisWork;
    private volatile int _mode = (int)HeavyWorkMode.Together;

    /// <summary>Gets or sets how both share the processor (chosen by the user when one starts while the other works).</summary>
    public HeavyWorkMode Mode
    {
        get => (HeavyWorkMode)_mode;
        set => _mode = (int)value;
    }

    /// <summary>Gets a value indicating whether a film is being encoded or verified now (not paused).</summary>
    public bool IsEncoding => _encoding;

    /// <summary>Gets a value indicating whether the analysis line has a film running or waiting.</summary>
    public bool HasAnalysisWork => _analysisWork;

    /// <summary>Gets a value indicating whether the analysis line must wait before its next film.</summary>
    public bool AnalysisMustWait => Mode == HeavyWorkMode.OneAfterTheOther && _encoding;

    /// <summary>Gets a value indicating whether the queue must wait before its next film.</summary>
    public bool EncodeMustWait => Mode == HeavyWorkMode.OneAfterTheOther && _analysisWork;

    /// <summary>Reports whether a film is being encoded (set by the queue runner; a paused encode leaves the processor free).</summary>
    /// <param name="value">Whether an encode works now.</param>
    public void SetEncoding(bool value) => _encoding = value;

    /// <summary>Reports whether the analysis line has work (set by the analysis line).</summary>
    /// <param name="value">Whether a film is analysed or waits.</param>
    public void SetAnalysisWork(bool value) => _analysisWork = value;
}
