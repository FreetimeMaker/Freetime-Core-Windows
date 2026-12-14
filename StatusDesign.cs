using Freetime.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Windows.UI.ViewManagement;

namespace Freetime.Design;

public enum DesignStatus { Loading, Empty, Offline, Error }

public sealed class DesignStatusContent : StackPanel
{
    private readonly ProgressRing progress = new() { Width = 32, Height = 32, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock heading = new() { FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
    private readonly TextBlock detail = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
    private readonly Button action = new() { MinHeight = 48, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly UISettings ui = new();
    private DesignAccessibilitySettings accessibility = new();
    private Action? callback;
    private DesignStatus status;

    public DesignStatusContent(
        DesignStatus status,
        string title,
        string? message = null,
        string? actionLabel = null,
        Action? onAction = null
    )
    {
        Padding = new Thickness(24);
        Spacing = 12;
        AutomationProperties.SetLiveSetting(this, AutomationLiveSetting.Polite);
        AutomationProperties.SetHeadingLevel(
            heading,
            AutomationHeadingLevel.Level2
        );
        AutomationProperties.SetAccessibilityView(
            progress,
            AccessibilityView.Raw
        );
        Children.Add(progress);
        Children.Add(heading);
        Children.Add(detail);
        Children.Add(action);
        action.Click += (_, _) => callback?.Invoke();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) => RefreshProgress();
        Loaded += (_, _) =>
        {
            RefreshProgress();
            timer.Start();
        };
        Unloaded += (_, _) =>
        {
            timer.Stop();
            progress.IsActive = false;
        };
        Update(status, title, message, actionLabel, onAction);
    }

    public void Update(
        DesignStatus status,
        string title,
        string? message = null,
        string? actionLabel = null,
        Action? onAction = null
    )
    {
        ArgumentNullException.ThrowIfNull(title);
        if ((actionLabel is null) != (onAction is null))
        throw new ArgumentException(
            "An action label and callback must be supplied together.",
            nameof(actionLabel)
        );

        var spokenTextChanged = this.status != status || heading.Text != title || detail.Text != (message ?? string.Empty) || !Equals(
            action.Content,
            actionLabel
        );
        this.status = status;
        heading.Text = title;
        detail.Text = message ?? string.Empty;
        detail.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
        action.Content = actionLabel;
        action.Visibility = actionLabel is null ? Visibility.Collapsed : Visibility.Visible;
        callback = onAction;
        AutomationProperties.SetName(
            this,
            message is null ? title : $"{title}\n{message}"
        );
        RefreshProgress();
        if (IsLoaded && spokenTextChanged)
        FrameworkElementAutomationPeer.CreatePeerForElement(this)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    public void ApplyPreferences(FreetimePreferencesState settings) => ApplyAccessibility(DesignAccessibilitySettings.FromPreferences(settings));

    public void ApplyAccessibility(DesignAccessibilitySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        accessibility = settings;
        RefreshProgress();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);

    private void RefreshProgress()
    {
        var show = status == DesignStatus.Loading && !accessibility.ReduceMotion && ui.AnimationsEnabled;
        progress.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        progress.IsActive = show && IsLoaded;
    }
}
