namespace WharfBar.Services;

/// <summary>
/// Motion constants for the clock panel (<see cref="WharfBar.Views.ClockPanelFlyout"/>), kept pure so
/// the timing and direction rules are testable without WPF.
/// <para>
/// Every animation is reduced-motion gated: with <c>SystemParameters.ClientAreaAnimation</c> off the
/// callers ask for the not-animated flavour and get zero durations/offsets, so the panel simply
/// snaps to its final state (the same policy the dock, island and flyouts follow).
/// </para>
/// </summary>
internal static class ClockPanelMotion
{
    /// <summary>Horizontal travel of the day grid when the month slides in.</summary>
    internal const int MonthSlideOffsetDip = 18;

    /// <summary>Vertical rise of a section/row that fades in.</summary>
    internal const int RiseDip = 8;

    /// <summary>Stagger between the notification rows' entrance animations.</summary>
    internal const int RowStaggerMs = 26;

    /// <summary>Only the first few rows stagger; a long list must not animate for a second.</summary>
    internal const int MaxStaggeredRows = 6;

    /// <summary>How far a day cell grows under the pointer.</summary>
    internal const double DayHoverScale = 1.06;

    /// <summary>Pure: the slide-in start offset for a month change. 0 when animations are off.</summary>
    internal static double MonthSlideFrom(int direction, bool animated) =>
        animated ? Math.Sign(direction) * MonthSlideOffsetDip : 0;

    /// <summary>
    /// Pure: which way the month grid travels — next month comes from the right (+1), previous from
    /// the left (-1), a jump to an arbitrary month fades in from the right (0 input still maps to 1).
    /// </summary>
    internal static int MonthDirection(int fromMonthNumber, int toMonthNumber) =>
        toMonthNumber >= fromMonthNumber ? 1 : -1;

    internal static TimeSpan MonthDuration(bool animated) =>
        animated ? TimeSpan.FromMilliseconds(170) : TimeSpan.Zero;

    internal static TimeSpan TitleDuration(bool animated) =>
        animated ? TimeSpan.FromMilliseconds(120) : TimeSpan.Zero;

    internal static TimeSpan HoverDuration(bool animated) =>
        animated ? TimeSpan.FromMilliseconds(90) : TimeSpan.Zero;

    internal static TimeSpan PressDuration(bool animated) =>
        animated ? TimeSpan.FromMilliseconds(60) : TimeSpan.Zero;

    /// <summary>Pure: the entrance delay of the notification row at <paramref name="index"/>.</summary>
    internal static TimeSpan RowDelay(int index, bool animated) =>
        animated && index is >= 0 and < MaxStaggeredRows
            ? TimeSpan.FromMilliseconds(index * RowStaggerMs)
            : TimeSpan.Zero;

    /// <summary>Pure: the scale a day cell reaches while hovered (1 when animations are off).</summary>
    internal static double DayHoverTarget(bool animated) => animated ? DayHoverScale : 1.0;
}
