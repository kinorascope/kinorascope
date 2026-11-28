namespace Kinorascope.Domain.Catalog;

/// <summary>
/// Derives the resolution class from coded dimensions. Width decides first because cinemascope crops reduce the
/// height (e.g. 1920×804 is still 1080p); height decides for narrow 4:3 content (e.g. 1440×1080).
/// </summary>
public static class ResolutionClassifier
{
    /// <summary>Classifies the dimensions of a video stream.</summary>
    /// <param name="width">Coded width in pixels.</param>
    /// <param name="height">Coded height in pixels.</param>
    /// <returns>The resolution class.</returns>
    public static ResolutionClass Classify(int width, int height)
    {
        var byWidth = width switch
        {
            >= 3200 => ResolutionClass.Uhd2160,
            >= 1700 => ResolutionClass.Fhd1080,
            >= 1200 => ResolutionClass.Hd720,
            >= 576 => ResolutionClass.Sd,
            _ => ResolutionClass.SubSd,
        };

        var byHeight = height switch
        {
            >= 1800 => ResolutionClass.Uhd2160,
            >= 1000 => ResolutionClass.Fhd1080,
            >= 700 => ResolutionClass.Hd720,
            >= 400 => ResolutionClass.Sd,
            _ => ResolutionClass.SubSd,
        };

        return byWidth > byHeight ? byWidth : byHeight;
    }

    /// <summary>
    /// Returns the nominal line count used in labels: 2160/1080/720 for HD classes (independent of cropping),
    /// the real height for SD and below (e.g. 288).
    /// </summary>
    /// <param name="width">Coded width in pixels.</param>
    /// <param name="height">Coded height in pixels.</param>
    /// <returns>The nominal number of lines.</returns>
    public static int NominalLines(int width, int height) => Classify(width, height) switch
    {
        ResolutionClass.Uhd2160 => 2160,
        ResolutionClass.Fhd1080 => 1080,
        ResolutionClass.Hd720 => 720,
        _ => height,
    };
}
