using Freetime.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Freetime.Design;

public sealed record DesignNavigationDestination(
    string Id,
    string Label,
    Symbol Icon
);

public enum DesignNavigationType { BottomBar, Rail, Drawer }

public sealed class DesignAdaptiveNavigation : Grid
{
    private readonly ScrollViewer navigation = new();
    private readonly StackPanel nativeItems = new() { Spacing = 4 };
    private readonly List<RadioButton> buttons = [];
    private readonly string group = Guid.NewGuid().ToString("N");
    private IReadOnlyList<DesignNavigationDestination> destinations = [];
    private FloatingBottomNavigation? floating;
    private DesignAccessibilitySettings accessibility = new();
    private bool floatingGlassEnabled = true;
    private string? selectedId;

    public DesignAdaptiveNavigation(UIElement content)
    {
        ArgumentNullException.ThrowIfNull(content);
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition());
        RowDefinitions.Add(new RowDefinition());
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var contentHost = new Border { Child = content };
        SetColumn(contentHost, 1);
        Children.Add(contentHost);
        Children.Add(navigation);
        RefreshLayout();
    }

    public event Action<string>? DestinationSelected;

    public DesignNavigationType NavigationType { get; private set; }

    public string? SelectedId
    {
    get => selectedId;
    set
    {
        selectedId = value;
        RefreshSelection();
    }
    }

    public static DesignNavigationType ResolveNavigationType(double windowWidth)
    {
        if (!double.IsFinite(windowWidth) || windowWidth < 0)
        throw new ArgumentOutOfRangeException(
            nameof(windowWidth),
            "A finite non-negative window width is required."
        );
        return windowWidth < 600 ? DesignNavigationType.BottomBar : windowWidth < 840 ? DesignNavigationType.Rail : DesignNavigationType.Drawer;
    }

    public static int ResolveSelectedIndex(
        IReadOnlyList<string> destinationIds,
        string? selectedId
    )
    {
        ArgumentNullException.ThrowIfNull(destinationIds);
        var unique = new HashSet<string>(StringComparer.Ordinal);
        var index = -1;
        for (var i = 0; i < destinationIds.Count; i++)
        {
            var id = destinationIds[i];
            if (string.IsNullOrWhiteSpace(id) || !unique.Add(id))
            throw new ArgumentException(
                "Destination IDs must be non-blank and unique.",
                nameof(destinationIds)
            );
            if (string.Equals(id, selectedId, StringComparison.Ordinal))
            index = i;
        }
        return index;
    }

    // Pass the full available window width in effective pixels, before subtracting navigation.
    public void UpdateWindowWidth(double windowWidth)
    {
        var type = ResolveNavigationType(windowWidth);
        if (NavigationType == type)
        return;
        NavigationType = type;
        RefreshLayout();
    }

    public void SetDestinations(IReadOnlyList<DesignNavigationDestination> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var snapshot = items.ToArray();
        ResolveSelectedIndex(snapshot.Select(item => item.Id).ToArray(), null);
        destinations = snapshot;
        nativeItems.Children.Clear();
        buttons.Clear();
        foreach (var item in snapshot)
        {
            var body = new StackPanel { Spacing = 4 };
            body.Children.Add(new SymbolIcon(item.Icon) { HorizontalAlignment = HorizontalAlignment.Center });
            body.Children.Add(new TextBlock { Text = item.Label, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center });
            var button = new RadioButton { Content = body, GroupName = group, MinHeight = 48, MinWidth = 48 };
            AutomationProperties.SetName(button, item.Label);
            ToolTipService.SetToolTip(button, item.Label);
            button.Click += (_, _) => RequestSelection(item.Id);
            buttons.Add(button);
            nativeItems.Children.Add(button);
        }
        floating = snapshot.Length == 0 ? null : new FloatingBottomNavigation(
            snapshot.Select(item => new FloatingNavigationItem(
                item.Label,
                item.Icon
            )).ToArray(),
            index => RequestSelection(snapshot[index].Id)
        );
        floating?.ApplyAccessibility(accessibility, floatingGlassEnabled);
        RefreshLayout();
        RefreshSelection();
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
        accessibility = settings;
        this.floatingGlassEnabled = floatingGlassEnabled;
        floating?.ApplyAccessibility(settings, floatingGlassEnabled);
        RefreshLayout();
    }

    private void RefreshLayout()
    {
        var bottom = NavigationType == DesignNavigationType.BottomBar;
        var drawer = NavigationType == DesignNavigationType.Drawer;
        SetRow(navigation, bottom ? 1 : 0);
        SetColumnSpan(navigation, bottom ? 2 : 1);
        navigation.Width = bottom ? double.NaN : drawer ? 280 : 96;
        navigation.HorizontalScrollMode = bottom ? ScrollMode.Enabled : ScrollMode.Disabled;
        navigation.HorizontalScrollBarVisibility = bottom ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        navigation.VerticalScrollMode = bottom ? ScrollMode.Disabled : ScrollMode.Enabled;
        navigation.VerticalScrollBarVisibility = bottom ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        navigation.Visibility = destinations.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        nativeItems.Orientation = bottom ? Orientation.Horizontal : Orientation.Vertical;
        nativeItems.HorizontalAlignment = bottom ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        foreach (var button in buttons)
        {
            button.HorizontalAlignment = bottom ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = drawer ? HorizontalAlignment.Left : HorizontalAlignment.Center;
            ((StackPanel)button.Content).Orientation = drawer ? Orientation.Horizontal : Orientation.Vertical;
        }
        var menu = bottom && floatingGlassEnabled ? (UIElement?)floating : nativeItems;
        if (!ReferenceEquals(navigation.Content, menu))
        navigation.Content = menu;
    }

    private void RefreshSelection()
    {
        var index = -1;
        for (var i = 0; i < destinations.Count; i++)
        {
            var isSelected = string.Equals(
                destinations[i].Id,
                selectedId,
                StringComparison.Ordinal
            );
            buttons[i].IsChecked = isSelected;
            if (isSelected)
            index = i;
        }
        if (floating is not null)
        floating.SelectedIndex = index;
    }

    private void RequestSelection(string id)
    {
        // Native controls check themselves on click; only the host can commit selection.
        RefreshSelection();
        DestinationSelected?.Invoke(id);
    }
}
