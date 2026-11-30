namespace WharfBeing.Models;

/// <summary>Row kinds in the <c>usage_event</c> table.</summary>
public enum UsageEventKind
{
    Unlock = 0,
    Lock = 1,
    Sleep = 2,
    Resume = 3,
    FocusStart = 4,
    FocusEnd = 5,
    LimitHit = 6,
    Snooze = 7,
}
