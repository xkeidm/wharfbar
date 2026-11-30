using WharfBeing.Models;

namespace WharfBeing.Services;

internal enum NotificationKind
{
    Info,
    Success,
    Warning,
    Critical,
}

internal sealed record AppNotification(string Title, string Body, NotificationKind Kind, DateTime AtUtc)
{
    internal bool IsUrgent => Kind is NotificationKind.Warning or NotificationKind.Critical;
}

/// <summary>
/// One notification path for limits, focus sessions, breaks and bedtime: an in-app InfoBar plus a
/// tray balloon, so a warning is visible whether or not the window is open.
/// </summary>
internal sealed class AlertService
{
    internal event Action<AppNotification>? Raised;

    /// <summary>Set by the shell once the tray icon exists; null keeps in-app notifications only.</summary>
    internal TrayIconService? Tray { get; set; }

    internal AppNotification Notify(string title, string body, NotificationKind kind = NotificationKind.Info)
    {
        var notification = new AppNotification(title, body, kind, DateTime.UtcNow);
        try
        {
            Raised?.Invoke(notification);
            Tray?.ShowBalloon(title, body, notification.IsUrgent);
        }
        catch (Exception ex)
        {
            CrashLog.Write("alert", ex);
        }

        return notification;
    }
}
