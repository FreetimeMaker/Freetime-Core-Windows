using Freetime.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;

namespace Freetime.Design;

public sealed record FloatingNavigationItem(string Label, Symbol Icon);

public sealed class FloatingBottomNavigation : StackPanel
{
    private readonly Border surface;
    private readonly Border searchSurface;
    private readonly List<RadioButton> buttons = [];
    private readonly ToggleButton searchButton;
    private bool searchSelected;
    private readonly UISettings uiSettings = new();
    private readonly AccessibilitySettings accessibility = new();
    private DesignAccessibilitySettings accessibilitySettings = new();
    private bool glassEnabled = true;
    private int selectedIndex = -1;
    private (bool Contrast, bool Glass, bool Motion, Windows.UI.Color Background, Windows.UI.Color Foreground)? lastAppearance;

    public FloatingBottomNavigation(
        IReadOnlyList<FloatingNavigationItem> items,
        Action<int> onSelected,
        FloatingNavigationItem? searchItem = null,
        Action? onSearch = null
    )
    {
        Orientation = Orientation.Horizontal;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Bottom;
        Spacing = 12;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var group = Guid.NewGuid().ToString("N");
        for (var i = 0; i < items.Count; i++)
        {
            var index = i;
            var item = items[i];
            var button = new RadioButton {
            Content = ItemContent(item), GroupName = group, MinWidth = 0, MaxWidth = 96, Height = 52, CornerRadius = new CornerRadius(26), Padding = new Thickness(
                8,
                0,
                12,
                0
            ), };
            AutomationProperties.SetName(button, item.Label);
            ToolTipService.SetToolTip(button, item.Label);
            button.Click += (_, _) =>
            {
                SelectedIndex = index;
                onSelected(index);
            };
            buttons.Add(button);
            row.Children.Add(button);
        }
        surface = new Border { CornerRadius = new CornerRadius(32), Padding = new Thickness(6), Child = row, Visibility = buttons.Count == 0 ? Visibility.Collapsed : Visibility.Visible };
        searchButton = new ToggleButton {
        Content = new SymbolIcon(searchItem?.Icon ?? Symbol.Find), Width = 56, Height = 56, CornerRadius = new CornerRadius(28), };
        AutomationProperties.SetName(
            searchButton,
            searchItem?.Label ?? "Search"
        );
        ToolTipService.SetToolTip(searchButton, searchItem?.Label ?? "Search");
        searchButton.Click += (_, _) =>
        {
            searchButton.IsChecked = searchSelected;
            onSearch?.Invoke();
        };
        searchSurface = new Border { CornerRadius = new CornerRadius(28), Child = searchButton, VerticalAlignment = VerticalAlignment.Center, Visibility = searchItem is null || buttons.Count == 0 ? Visibility.Collapsed : Visibility.Visible };
        Children.Add(surface);
        Children.Add(searchSurface);
        // The WinRT high-contrast event may be unavailable to unpackaged desktop apps.
        var appearanceTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        appearanceTimer.Tick += (_, _) => Refresh();
        Loaded += (_, _) =>
        {
            Refresh();
            appearanceTimer.Start();
        };
        Unloaded += (_, _) => appearanceTimer.Stop();
        ActualThemeChanged += (_, _) => Refresh();
        SelectedIndex = buttons.Count == 0 ? -1 : 0;
    }

    public int SelectedIndex
    {
    get => selectedIndex;
    set
    {
        if (value < -1 || value >= buttons.Count)
        throw new ArgumentOutOfRangeException(nameof(value));
        selectedIndex = value;
        for (var i = 0; i < buttons.Count; i++)
        buttons[i].IsChecked = i == value;
    }
    }

    public bool SearchSelected
    {
    get => searchSelected;
    set
    {
        searchSelected = value;
        searchButton.IsChecked = value;
    }
    }

    public void ApplyPreferences(FreetimePreferencesState settings) => ApplyAccessibility(
        DesignAccessibilitySettings.FromPreferences(settings),
        settings.FloatingBottomNavigationGlassEnabled
    );

    public void ApplyAccessibility(
        DesignAccessibilitySettings settings,
        bool floatingGlassEnabled = true
    )
    {
        ArgumentNullException.ThrowIfNull(settings);
        accessibilitySettings = settings;
        glassEnabled = floatingGlassEnabled;
        Refresh();
    }

    private void Refresh()
    {
        var systemContrast = accessibility.HighContrast;
        var effective = accessibilitySettings.WithWindowsSettings(
            uiSettings,
            systemContrast
        );
        var highContrast = effective.HighContrast;
        var dark = ActualTheme == ElementTheme.Dark;
        var background = systemContrast ? uiSettings.GetColorValue(UIColorType.Background) : highContrast ? Microsoft.UI.Colors.Black : dark ? Microsoft.UI.Colors.DimGray : Microsoft.UI.Colors.WhiteSmoke;
        var foreground = systemContrast ? uiSettings.GetColorValue(UIColorType.Foreground) : highContrast || dark ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black;
        var glass = glassEnabled && effective.GlassEffectsEnabled;
        var motion = !effective.ReduceMotion;
        var appearance = (highContrast, glass, motion, background, foreground);
        if (lastAppearance == appearance)
        return;
        lastAppearance = appearance;
        Brush fill = glass ? new AcrylicBrush { TintColor = background, TintOpacity = 0.65, FallbackColor = background } : new SolidColorBrush(background);
        var text = new SolidColorBrush(foreground);
        surface.Background = fill;
        searchSurface.Background = fill;
        surface.BorderThickness = searchSurface.BorderThickness = highContrast ? new Thickness(1) : new Thickness(0);
        surface.BorderBrush = searchSurface.BorderBrush = text;
        foreach (var button in buttons)
        button.Foreground = text;
        searchButton.Foreground = text;
        ChildrenTransitions = !motion ? new Microsoft.UI.Xaml.Media.Animation.TransitionCollection() : new Microsoft.UI.Xaml.Media.Animation.TransitionCollection {
        new Microsoft.UI.Xaml.Media.Animation
        .EntranceThemeTransition()
        };
    }

    private static Grid ItemContent(FloatingNavigationItem item)
    {
        var result = new Grid { ColumnSpacing = 6 };
        result.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        result.ColumnDefinitions.Add(new ColumnDefinition());
        var label = new TextBlock { Text = item.Label, TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetColumn(label, 1);
        result.Children.Add(new SymbolIcon(item.Icon));
        result.Children.Add(label);
        return result;
    }
}
