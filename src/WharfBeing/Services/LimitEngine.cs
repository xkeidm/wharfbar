using WharfBeing.Models;

namespace WharfBeing.Services;

/// <summary>Live state of one limit rule today.</summary>
internal sealed record LimitStatus(
    LimitRule Rule,
    double UsedSeconds,
    double LimitSeconds,
    DateTime? SnoozedUntilLocal)
{
    internal double UsedPercent => LimitSeconds <= 0 ? 0 : UsedSeconds / LimitSeconds * 100d;

    internal bool Exceeded => UsedSeconds >= LimitSeconds && LimitSeconds > 0;

    internal bool NearLimit => !Exceeded && UsedPercent >= Rule.WarnPercent;

    internal bool IsSnoozed => SnoozedUntilLocal is { } until && until > DateTime.Now;

    internal double RemainingSeconds => Math.Max(0, LimitSeconds - UsedSeconds);
}

/// <summary>Request from the limits engine to show the full-screen gentle block.</summary>
internal sealed record ShieldRequest(
    string RuleId,
    string TargetName,
    int LimitMinutes,
    double UsedSeconds,
    string Symbol,
    AppCategory? Category,
    string? AppKey);

/// <summary>
/// Evaluates daily limits (per app, per category, total) against today's usage and decides when to
/// warn and when to show the soft block. State is per-day and in memory: a limit warns once, blocks
/// once, and resets at midnight.
/// </summary>
internal sealed class LimitEngine
{
    private readonly SettingsService _settings;
    private readonly UsageAggregator _aggregator;
    private readonly UsageRepository _repository;
    private readonly AlertService _alerts;

    private readonly Dictionary<string, DateTime> _warnedOn = [];
    private readonly Dictionary<string, DateTime> _exceededOn = [];
    private readonly Dictionary<string, DateTime> _snoozedUntil = [];
    private readonly Dictionary<string, DateTime> _lastShieldAt = [];

    private TodaySnapshot? _cachedToday;
    private DateTime _cachedAt = DateTime.MinValue;

    internal LimitEngine(
        SettingsService settings,
        UsageAggregator aggregator,
        UsageRepository repository,
        AlertService alerts)
    {
        _settings = settings;
        _aggregator = aggregator;
        _repository = repository;
        _alerts = alerts;
    }

    /// <summary>Raised when the shell should show the soft block window.</summary>
    internal event Action<ShieldRequest>? ShieldRequested;

    internal void Snooze(string ruleId, int minutes)
    {
        _snoozedUntil[ruleId] = DateTime.Now.AddMinutes(minutes);
        _repository.RecordEvent(UsageEventKind.Snooze, DateTime.Now);
    }

    internal LimitStatus? GetStatus(string ruleId)
    {
        TodaySnapshot today = GetToday(force: true);
        foreach (LimitRule rule in _settings.Current.Limits)
        {
            if (rule.Id == ruleId)
            {
                return BuildStatus(rule, today);
            }
        }

        return null;
    }

    internal IReadOnlyList<LimitStatus> CurrentStatuses()
    {
        SettingsModel settings = _settings.Current;
        TodaySnapshot today = GetToday(force: false);
        var result = new List<LimitStatus>();
        foreach (LimitRule rule in settings.Limits.Where(r => r.Enabled))
        {
            result.Add(BuildStatus(rule, today));
        }

        return result;
    }

    /// <summary>
    /// Checks every enabled rule. Called on foreground changes and on a 20 s heartbeat; the today
    /// snapshot is cached for a few seconds so app switching does not hammer the database.
    /// </summary>
    internal void Evaluate(bool allowShield = true)
    {
        SettingsModel settings = _settings.Current;
        if (!settings.TrackingEnabled || settings.Limits.Count == 0)
        {
            return;
        }

        TodaySnapshot today = GetToday(force: false);
        DateTime now = DateTime.Now;
        DateOnly todayKey = DateOnly.FromDateTime(now);

        foreach (LimitRule rule in settings.Limits.Where(r => r.Enabled))
        {
            LimitStatus status = BuildStatus(rule, today);
            if (status.LimitSeconds <= 0 || status.UsedSeconds < 1)
            {
                continue;
            }

            if (status.Exceeded)
            {
                if (!_exceededOn.TryGetValue(rule.Id, out DateTime notified) || DateOnly.FromDateTime(notified) != todayKey)
                {
                    _exceededOn[rule.Id] = now;
                    _repository.RecordEvent(UsageEventKind.LimitHit, now, rule.AppKey);

                    if (settings.LimitNotificationsEnabled && rule.Action is LimitAction.Notify or LimitAction.NotifyAndShield)
                    {
                        _alerts.Notify(
                            "Günlük sınır aşıldı",
                            $"{DescribeTarget(rule)} için belirlediğin {rule.DailyMinutes} dakikalık sınırı aştın.",
                            NotificationKind.Warning);
                    }
                }

                if (!allowShield || !settings.ShieldEnabled || rule.Action is LimitAction.Notify)
                {
                    continue;
                }

                if (status.IsSnoozed)
                {
                    continue;
                }

                if (_lastShieldAt.TryGetValue(rule.Id, out DateTime lastShield) && (now - lastShield).TotalSeconds < 30)
                {
                    continue;
                }

                _lastShieldAt[rule.Id] = now;
                ShieldRequested?.Invoke(new ShieldRequest(
                    rule.Id,
                    DescribeTarget(rule),
                    rule.DailyMinutes,
                    status.UsedSeconds,
                    RuleSymbol(rule),
                    rule.Scope == LimitScope.Category ? rule.Category : null,
                    rule.AppKey));
            }
            else if (status.NearLimit
                     && settings.LimitNotificationsEnabled
                     && (!_warnedOn.TryGetValue(rule.Id, out DateTime warned) || DateOnly.FromDateTime(warned) != todayKey))
            {
                _warnedOn[rule.Id] = now;
                _alerts.Notify(
                    "Sınıra yaklaştın",
                    $"{DescribeTarget(rule)} için günlük {rule.DailyMinutes} dakikanın %{status.UsedPercent:0} kısmını kullandın.",
                    NotificationKind.Warning);
            }
        }
    }

    private TodaySnapshot GetToday(bool force)
    {
        if (!force && _cachedToday is not null && (DateTime.UtcNow - _cachedAt).TotalSeconds < 8)
        {
            return _cachedToday;
        }

        _cachedToday = _aggregator.GetToday();
        _cachedAt = DateTime.UtcNow;
        return _cachedToday;
    }

    private LimitStatus BuildStatus(LimitRule rule, TodaySnapshot today)
    {
        double used = rule.Scope switch
        {
            LimitScope.App => today.TopApps.FirstOrDefault(app => string.Equals(app.AppKey, rule.AppKey, StringComparison.Ordinal))?.Seconds ?? 0,
            LimitScope.Category => today.Categories.FirstOrDefault(category => category.Category == rule.Category)?.Seconds ?? 0,
            _ => today.TotalSeconds,
        };

        _snoozedUntil.TryGetValue(rule.Id, out DateTime snooze);
        return new LimitStatus(rule, used, rule.DailyMinutes * 60d, snooze == default ? null : snooze);
    }

    internal string DescribeTarget(LimitRule rule) => rule.Scope switch
    {
        LimitScope.App => ResolveAppName(rule.AppKey),
        LimitScope.Category => CategoryInfo.Name(rule.Category),
        _ => "Toplam ekran süresi",
    };

    private string ResolveAppName(string? appKey)
    {
        if (string.IsNullOrEmpty(appKey))
        {
            return "Uygulama";
        }

        AppUsageItem? item = _cachedToday?.TopApps.FirstOrDefault(app => string.Equals(app.AppKey, appKey, StringComparison.Ordinal));
        if (item is not null)
        {
            return item.DisplayName;
        }

        return _repository.LoadApps().TryGetValue(appKey, out AppRecord? record)
            ? record.DisplayName
            : UsageAggregator.FriendlyName(appKey);
    }

    private static string RuleSymbol(LimitRule rule) => rule.Scope switch
    {
        LimitScope.App => "Apps24",
        LimitScope.Category => CategoryInfo.Symbol(rule.Category),
        _ => "Clock24",
    };
}
