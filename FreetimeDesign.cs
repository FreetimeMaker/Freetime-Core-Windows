using Freetime.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;

namespace Freetime.Design;

public sealed record DesignAccessibilitySettings(
    bool ReduceTransparency = false,
    bool ReduceMotion = false,
    bool HighContrast = false
)
{
    public bool GlassEffectsEnabled => !ReduceTransparency && !ReduceMotion && !HighContrast;

    public static DesignAccessibilitySettings FromPreferences(FreetimePreferencesState preferences) => new(
        preferences.ReduceTransparency,
        preferences.ReduceMotion,
        preferences.HighContrast
    );

    internal DesignAccessibilitySettings WithWindowsSettings(
        UISettings ui,
        bool systemHighContrast
    ) => new(
        ReduceTransparency || !ui.AdvancedEffectsEnabled,
        ReduceMotion || !ui.AnimationsEnabled,
        HighContrast || systemHighContrast
    );
}

public static class FreetimeTheme
{
    public static ElementTheme Resolve(
        FreetimePreferencesState settings,
        TimeOnly localTime
    ) => settings.ThemeMode switch {
    ThemeMode.Light => ElementTheme.Light, ThemeMode.Dark or ThemeMode.Oled => ElementTheme.Dark, ThemeMode.AutoTime => ResolveAutomatic(
        localTime.Hour,
        settings.LightHour,
        settings.DarkHour
    ), _ => ElementTheme.Default, };

    public static void Apply(
        FrameworkElement root,
        FreetimePreferencesState settings
    ) => root.RequestedTheme = Resolve(
        settings,
        TimeOnly.FromDateTime(DateTime.Now)
    );

    // The host owns the background of this theme surface while the binding is active.
    public static IDisposable Bind(
        Grid root,
        Func<FreetimePreferencesState> settings
    )
    {
        var originalBackground = root.Background;
        var originalTheme = root.RequestedTheme;
        var accessibility = new AccessibilitySettings();
        var black = new SolidColorBrush(Microsoft.UI.Colors.Black);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        void Refresh()
        {
            var state = settings();
            Apply(root, state);
            root.Background = state.ThemeMode == ThemeMode.Oled && !state.HighContrast && !accessibility.HighContrast ? black : originalBackground;
        }
        timer.Tick += (_, _) => Refresh();
        RoutedEventHandler loaded = (_, _) =>
        {
            Refresh();
            timer.Start();
        };
        RoutedEventHandler unloaded = (_, _) => timer.Stop();
        root.Loaded += loaded;
        root.Unloaded += unloaded;
        Refresh();
        if (root.IsLoaded)
        timer.Start();
        return new ThemeBinding(() =>
        {
            timer.Stop();
            root.Loaded -= loaded;
            root.Unloaded -= unloaded;
            root.Background = originalBackground;
            root.RequestedTheme = originalTheme;
        });
    }

    private sealed class ThemeBinding(Action detach) : IDisposable
    {
        private Action? cleanup = detach;
        public void Dispose() => Interlocked.Exchange(
            ref cleanup,
            null
        )?.Invoke();
    }

    private static ElementTheme ResolveAutomatic(int hour, int light, int dark)
    {
        light = Math.Clamp(light, 0, 23);
        dark = Math.Clamp(dark, 0, 23);
        if (dark == light)
        return ElementTheme.Default;
        var isDark = dark > light ? hour >= dark || hour < light : hour >= dark && hour < light;
        return isDark ? ElementTheme.Dark : ElementTheme.Light;
    }
}
