namespace WharfBar.Services;

/// <summary>
/// Level-aware speaker glyph for the volume readouts (the top-bar status item and the island's
/// volume HUD). Segoe Fluent Icons / Segoe MDL2 Assets ship four wave counts — <c>E992</c> (speaker
/// only), <c>E993</c> (one wave), <c>E994</c> (two), <c>E995</c> (three) — plus <c>E74F</c> for
/// mute. The old mapping jumped from one wave straight to three, so the icon looked wrong against
/// the actual level (and a 0 % level painted the mute glyph even when the device was not muted).
/// </summary>
internal static class SpeakerGlyph
{
    internal const string Muted = "\uE74F";
    internal const string Level0 = "\uE992";
    internal const string Level1 = "\uE993";
    internal const string Level2 = "\uE994";
    internal const string Level3 = "\uE995";

    /// <summary>
    /// Mute wins over the level. A 0 % level is the speaker with no waves (not the mute glyph);
    /// the waves then follow the same thirds Windows uses (1–32 / 33–66 / 67–100).
    /// </summary>
    internal static string For(int percent, bool muted)
    {
        if (muted)
        {
            return Muted;
        }

        percent = Math.Clamp(percent, 0, 100);
        if (percent <= 0)
        {
            return Level0;
        }

        if (percent < 33)
        {
            return Level1;
        }

        return percent < 67 ? Level2 : Level3;
    }
}
