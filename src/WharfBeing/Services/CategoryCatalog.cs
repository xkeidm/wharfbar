using System.IO;
using WharfBeing.Models;

namespace WharfBeing.Services;

/// <summary>
/// Auto-categorises applications by executable/process name, and layers the user's manual category
/// choices on top. Deliberately data-only: no network calls, no telemetry.
/// </summary>
internal sealed class CategoryCatalog
{
    private readonly SettingsService _settings;

    internal CategoryCatalog(SettingsService settings)
    {
        _settings = settings;
    }

    /// <summary>Effective category: user override wins, then registry auto value, then a fresh keyword match.</summary>
    internal AppCategory Resolve(string appKey, string displayName, string? exePath, AppCategory auto)
    {
        if (_settings.Current.CategoryOverrides.TryGetValue(appKey, out AppCategory overridden))
        {
            return overridden;
        }

        if (auto != AppCategory.Other)
        {
            return auto;
        }

        AppCategory detected = AutoDetect(exePath, displayName);
        return detected;
    }

    internal void SetOverride(string appKey, AppCategory category)
        => _settings.Update(s => s.CategoryOverrides[appKey] = category);

    internal void ClearOverride(string appKey)
        => _settings.Update(s => s.CategoryOverrides.Remove(appKey));

    internal static AppCategory AutoDetect(string? exePath, string processName)
    {
        string name = Normalize(Path.GetFileNameWithoutExtension(exePath ?? string.Empty));
        string process = Normalize(processName);

        foreach ((string[] keys, AppCategory category) in Rules)
        {
            foreach (string key in keys)
            {
                if (name == key || process == key || name.Contains(key, StringComparison.Ordinal) || process.Contains(key, StringComparison.Ordinal))
                {
                    return category;
                }
            }
        }

        return AppCategory.Other;
    }

    private static string Normalize(string value) => value.Trim().ToLowerInvariant();

    /// <summary>Ordered keyword rules. First match wins, so put browsers before generic "chrome-like" tools.</summary>
    private static readonly (string[] Keys, AppCategory Category)[] Rules =
    [
        (["chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "arc", "yandex", "safari", "thorium", "librewolf", "zen"],
            AppCategory.Browser),

        (["devenv", "rider", "studio64", "idea64", "webstorm", "pycharm", "clion", "goland", "rubymine", "sublime_text",
            "notepad++", "cursor", "windsurf", "code", "git", "github desktop", "sourcetree", "fork", "docker",
            "postman", "insomnia", "unity", "unrealeditor", "blender", "ssms", "datagrip", "fleet", "cmder", "mintty",
            "deepseek", "antigravity", "lm studio", "lmstudio", "ollama", "vscodium", "zed", "trae", "qwen"],
            AppCategory.Development),

        (["windows terminal", "windowsterminal", "wt", "cmd", "powershell", "pwsh", "conhost", "bash", "wsl"],
            AppCategory.Development),

        (["steam", "steamwebhelper", "epicgameslauncher", "battle.net", "riotclient", "goggalaxy", "eadesktop",
            "ubisoftconnect", "minecraft", "rockstargames", "xbox", "gamelaunchhelper", "playnite", "win64-shipping"],
            AppCategory.Gaming),

        (["discord", "whatsapp", "telegram", "slack", "teams", "zoom", "skype", "messenger", "signal", "element",
            "viber", "line", "wechat", "instagram", "twitter", "tiktok", "snapchat", "reddit", "linkedin"],
            AppCategory.Social),

        (["spotify", "netflix", "vlc", "mpv", "potplayer", "kmplayer", "musicbee", "foobar2000", "itunes", "plex",
            "kodi", "obs", "obs64", "prime video", "disney", "youtube", "twitch", "dazn", "tidal", "deezer"],
            AppCategory.Entertainment),

        (["kindle", "calibre", "sumatrapdf", "acrord32", "acrobat", "foxit", "readera", "readwise", "instapaper",
            "xodo", "thorium reader", "freda"],
            AppCategory.Reading),

        (["duolingo", "anki", "coursera", "udemy", "khanacademy", "edx", "quizlet", "memrise", "brilliant"],
            AppCategory.Education),

        (["winword", "excel", "powerpnt", "outlook", "onenote", "msaccess", "mspub", "visio", "libreoffice",
            "notion", "obsidian", "logseq", "todoist", "evernote", "ticktick", "trello", "monday", "asana",
            "figma", "photoshop", "illustrator", "indesign", "premiere pro", "after effects", "lightroom",
            "affinity", "canva", "miro", "acrobatpro", "anydesk", "teamviewer", "word", "powerpoint",
            "mspaint", "paint"],
            AppCategory.Productivity),

        (["explorer", "taskmgr", "mmc", "control", "systemsettings", "applicationframehost", "shellexperiencehost",
            "searchapp", "startmenu", "lockapp", "dwm", "csrss", "svchost", "runtimebroker", "textinputhost",
            "taskhostw", "sihost", "ctfmon"],
            AppCategory.System),
    ];
}
