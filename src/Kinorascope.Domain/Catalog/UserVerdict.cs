namespace Kinorascope.Domain.Catalog;

/// <summary>The user's manual decision about an item. Overrides the displayed status, never the AI verdict.</summary>
/// <param name="Kind">The decision.</param>
/// <param name="Note">Optional free-text note.</param>
/// <param name="DecidedAtUtc">When the decision was made (UTC).</param>
public sealed record UserVerdict(UserVerdictKind Kind, string? Note, DateTime DecidedAtUtc);

/// <summary>
/// How the user's verdict changes the displayed CAM-suspect status: "confirmed OK" and "ignore" clear it in
/// lists, filters and counts; the stored AI verdict and flag never change. Pure.
/// </summary>
public static class SuspectStatus
{
    /// <summary>Returns whether an item is shown as a CAM/TS suspect.</summary>
    /// <param name="isCamSuspect">The analysis flag.</param>
    /// <param name="verdict">The user's verdict, if any.</param>
    /// <returns><see langword="true"/> when the item is listed as a suspect.</returns>
    public static bool IsShown(bool isCamSuspect, UserVerdictKind? verdict) =>
        isCamSuspect && verdict is not (UserVerdictKind.ConfirmedOk or UserVerdictKind.Ignore);
}

