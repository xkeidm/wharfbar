using System.Globalization;

namespace WharfBeing.Services;

/// <summary>
/// Turkish display formatting for durations, dates and trends. One place so the dashboard, lists,
/// reports and tray all agree ("1 sa 08 dk" everywhere instead of three variants).
/// </summary>
internal static class TextFormat
{
    internal static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    private static readonly string[] DayNames =
    [
        "Pazartesi", "Salı", "Çarşamba", "Perşembe", "Cuma", "Cumartesi", "Pazar",
    ];

    private static readonly string[] DayShortNames = ["Pzt", "Sal", "Çar", "Per", "Cum", "Cmt", "Paz"];

    private static readonly string[] MonthNames =
    [
        "Ocak", "Şubat", "Mart", "Nisan", "Mayıs", "Haziran",
        "Temmuz", "Ağustos", "Eylül", "Ekim", "Kasım", "Aralık",
    ];

    /// <summary>"2 sa 14 dk", "48 dk", "35 sn", "—" for zero.</summary>
    internal static string Duration(double seconds, bool zeroDash = false)
    {
        if (double.IsNaN(seconds) || seconds < 0)
        {
            seconds = 0;
        }

        long total = (long)Math.Round(seconds);
        if (total <= 0)
        {
            return zeroDash ? "—" : "0 dk";
        }

        if (total < 60)
        {
            return $"{total} sn";
        }

        long minutes = total / 60;
        if (minutes < 60)
        {
            return $"{minutes} dk";
        }

        long hours = minutes / 60;
        long restMinutes = minutes % 60;
        return restMinutes == 0 ? $"{hours} sa" : $"{hours} sa {restMinutes:00} dk";
    }

    /// <summary>Compact form for charts and tight rows: "2s 14d", "48d".</summary>
    internal static string DurationCompact(double seconds)
    {
        long total = (long)Math.Round(Math.Max(0, seconds));
        if (total < 60)
        {
            return total <= 0 ? "0d" : $"{total}s";
        }

        long minutes = total / 60;
        if (minutes < 60)
        {
            return $"{minutes}d";
        }

        return $"{minutes / 60}s {minutes % 60:00}d";
    }

    /// <summary>Hero value split into value + unit for large typography.</summary>
    internal static (string Value, string Unit) HeroDuration(double seconds)
    {
        long total = (long)Math.Round(Math.Max(0, seconds));
        if (total <= 0)
        {
            return ("0", "dk");
        }

        if (total < 60)
        {
            return (total.ToString(Tr), "sn");
        }

        long hours = total / 3600;
        long minutes = total % 3600 / 60;
        if (hours == 0)
        {
            return (minutes.ToString(Tr), "dk");
        }

        return ($"{hours} sa", $"{minutes:00} dk");
    }

    internal static string Hours(double seconds)
        => (seconds / 3600d).ToString("0.#", Tr);

    internal static string Percent(double value, string sign = "")
        => value.ToString("0", Tr) + "%" + sign;

    internal static string Trend(double percent)
    {
        if (Math.Abs(percent) < 1)
        {
            return "sabit";
        }

        return percent > 0 ? $"%{percent:0}" : $"%{Math.Abs(percent):0}";
    }

    internal static string TrendWithArrow(double percent)
    {
        if (Math.Abs(percent) < 1)
        {
            return "≈ sabit";
        }

        return percent > 0 ? $"↑ %{percent:0}" : $"↓ %{Math.Abs(percent):0}";
    }

    internal static string DayName(DateOnly day) => DayNames[((int)day.DayOfWeek + 6) % 7];

    internal static string DayShort(DateOnly day) => DayShortNames[((int)day.DayOfWeek + 6) % 7];

    internal static string DateLong(DateOnly day)
        => $"{day.Day} {MonthNames[day.Month - 1]} {day.Year}, {DayName(day)}";

    internal static string DateShort(DateOnly day) => $"{day.Day} {MonthNames[day.Month - 1]}";

    internal static string MonthYear(DateOnly day) => $"{MonthNames[day.Month - 1]} {day.Year}";

    internal static string HourLabel(int hour) => $"{hour:00}:00";

    /// <summary>"Bugün", "Dün", weekday name within the last week, else a date.</summary>
    internal static string RelativeDay(DateOnly day)
    {
        int diff = DateOnly.FromDateTime(DateTime.Now).DayNumber - day.DayNumber;
        return diff switch
        {
            0 => "Bugün",
            1 => "Dün",
            > 1 and < 7 => DayName(day),
            _ => DateShort(day),
        };
    }

    internal static string Range(DateOnly start, DateOnly end)
    {
        if (start.Year != end.Year)
        {
            return $"{DateShort(start)} {start.Year} – {DateShort(end)} {end.Year}";
        }

        return start.Month == end.Month
            ? $"{start.Day}–{end.Day} {MonthNames[end.Month - 1]} {end.Year}"
            : $"{DateShort(start)} – {DateShort(end)} {end.Year}";
    }

    internal static string Ago(DateTime utc)
    {
        TimeSpan delta = DateTime.UtcNow - utc;
        if (delta.TotalMinutes < 1)
        {
            return "az önce";
        }

        if (delta.TotalMinutes < 60)
        {
            return $"{(int)delta.TotalMinutes} dk önce";
        }

        if (delta.TotalHours < 24)
        {
            return $"{(int)delta.TotalHours} sa önce";
        }

        return $"{(int)delta.TotalDays} gün önce";
    }

    internal static string Minutes(int minutes)
    {
        if (minutes <= 0)
        {
            return "Kapalı";
        }

        return Duration(minutes * 60d);
    }
}
