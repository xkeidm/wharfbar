using Wpf.Ui.Controls;

namespace WharfBeing.Services;

/// <summary>
/// Page navigation by stable key ("dashboard", "apps", …). Pages register their type at startup so
/// this service does not depend on the view layer; deep links from the tray, alerts or dashboard
/// buttons all go through <see cref="Navigate"/>.
/// </summary>
internal sealed class NavigationService
{
    private readonly Dictionary<string, Type> _pages = new(StringComparer.Ordinal);
    private NavigationView? _view;

    internal string CurrentKey { get; private set; } = "dashboard";

    /// <summary>Raised after navigation with the page key.</summary>
    internal event Action<string>? Navigated;

    internal void Register(string key, Type pageType) => _pages[key] = pageType;

    internal void Attach(NavigationView view)
    {
        _view = view;
        _view.SelectionChanged += (_, _) =>
        {
            if (_view.SelectedItem is NavigationViewItem item
                && KeyForPageType(item.TargetPageType) is { } key
                && !string.Equals(key, CurrentKey, StringComparison.Ordinal))
            {
                CurrentKey = key;
                Navigated?.Invoke(key);
            }
        };
    }

    internal void Navigate(string key)
    {
        if (_view is null || !_pages.TryGetValue(key, out Type? pageType))
        {
            return;
        }

        CurrentKey = key;
        _view.Navigate(pageType);
        SyncActiveItem(pageType);
        Navigated?.Invoke(key);
    }

    internal void NavigateToSettings() => Navigate("settings");

    private void SyncActiveItem(Type pageType)
    {
        if (_view is null)
        {
            return;
        }

        foreach (object item in _view.MenuItems)
        {
            if (item is NavigationViewItem navItem)
            {
                navItem.IsActive = navItem.TargetPageType == pageType;
            }
        }

        foreach (object item in _view.FooterMenuItems)
        {
            if (item is NavigationViewItem navItem)
            {
                navItem.IsActive = navItem.TargetPageType == pageType;
            }
        }
    }

    private string? KeyForPageType(Type? pageType)
    {
        if (pageType is null)
        {
            return null;
        }

        foreach ((string key, Type type) in _pages)
        {
            if (type == pageType)
            {
                return key;
            }
        }

        return null;
    }
}
