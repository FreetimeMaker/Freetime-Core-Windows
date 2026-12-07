using Freetime.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace Freetime.Browser;

public static partial class FreetimeBrowser
{
    /// <summary>Creates a WinUI browser panel on the host UI thread.</summary>
    /// <remarks>
    /// The host supplies the layout and can remove the panel from its close callback.
    /// Unloading closes the WebView; reloading starts a new view at the initial URL.
    /// The host allowlist applies to navigation, not every network subresource.
    /// </remarks>
    public static FrameworkElement CreateEmbeddedPanel(
        string initialUrl, BrowserOptions? options = null,
        string title = "Browser", bool javaScriptEnabled = false,
        Action? onClose = null)
    {
        options ??= new(Mode: BrowserMode.InApp);
        // Keep the same policy for the lifetime of the panel, even if the caller
        // later mutates the collection supplied to BrowserOptions.
        var policy =
            options with { AllowedHosts = options.AllowedHosts?.ToArray() };
        var initial = ParseAllowed(initialUrl, policy);
        var panel = new Grid { RowSpacing = 8 };
        panel.RowDefinitions.Add(
            new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(
            new RowDefinition { Height =
                                    new GridLength(1, GridUnitType.Star) });

        var chrome = new StackPanel { Spacing = 6 };
        var commands = new StackPanel { Orientation = Orientation.Horizontal,
                                        Spacing = 8 };
        var back = new Button { Content = "Back", IsEnabled = false };
        commands.Children.Add(back);
        if (onClose is not null)
        {
            var close = new Button { Content = "Close" };
            close.Click += (_, _) => onClose();
            commands.Children.Add(close);
        }
        var heading =
            new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap };
        var address = new TextBlock { Text = initial?.AbsoluteUri ?? "",
                                      TextWrapping = TextWrapping.Wrap };
        var progress = new ProgressBar { IsIndeterminate = true,
                                         Visibility = Visibility.Collapsed };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        chrome.Children.Add(commands);
        chrome.Children.Add(heading);
        chrome.Children.Add(address);
        chrome.Children.Add(progress);
        chrome.Children.Add(status);
        panel.Children.Add(chrome);

        if (initial is null)
        {
            status.Text = "URL is not allowed by BrowserOptions.";
            return panel;
        }

        var fallback = new ContentControl();
        chrome.Children.Add(fallback);
        WebView2? activeView = null;
        back.Click += (_, _) =>
        {
            if (activeView is { CanGoBack : true } view)
                view.GoBack();
        };

        void ReleaseView()
        {
            var view = activeView;
            activeView = null;
            back.IsEnabled = false;
            progress.Visibility = Visibility.Collapsed;
            if (view is not null)
            {
                panel.Children.Remove(view);
                view.Close();
            }
        }

        panel.Unloaded += (_, _) => ReleaseView();
        panel.Loaded += async (_, _) =>
        {
            if (activeView is not null)
                return;

            WebView2? view = null;
            try
            {
                fallback.Content = null;
                status.Text = "";
                heading.Text = title;
                address.Text = initial.AbsoluteUri;
                progress.Visibility = Visibility.Visible;
                view = new WebView2();
                activeView = view;
                Grid.SetRow(view, 1);
                panel.Children.Add(view);
                await view.EnsureCoreWebView2Async();
                if (activeView != view)
                    return;

                var core =
                    view.CoreWebView2 ?? throw new InvalidOperationException(
                                             "WebView2 did not initialize.");
                var settings = core.Settings;
                settings.IsScriptEnabled = javaScriptEnabled;
                settings.IsWebMessageEnabled = false;
                settings.AreHostObjectsAllowed = false;
                settings.AreDevToolsEnabled = false;
                settings.AreDefaultContextMenusEnabled = false;
                settings.AreBrowserAcceleratorKeysEnabled = false;
                settings.AreDefaultScriptDialogsEnabled = false;
                settings.IsBuiltInErrorPageEnabled = false;

                ulong? navigationId = null;
                core.NavigationStarting += (_, args) =>
                {
                    if (!IsAllowed(args.Uri, policy))
                    {
                        args.Cancel = true;
                        if (navigationId == args.NavigationId)
                        {
                            navigationId = null;
                            progress.Visibility = Visibility.Collapsed;
                        }
                        status.Text = "Navigation blocked by browser policy.";
                        return;
                    }
                    navigationId = args.NavigationId;
                    progress.Visibility = Visibility.Visible;
                    status.Text = "";
                };
                core.FrameNavigationStarting += (_, args) => args.Cancel =
                    !IsAllowed(args.Uri, policy);
                core.NewWindowRequested += (_, args) =>
                {
                    args.Handled = true;
                    var target = ParseAllowed(args.Uri, policy);
                    if (target is null || !args.IsUserInitiated)
                    {
                        status.Text = "New window blocked by browser policy.";
                        return;
                    }
                    // Reuse this view after the popup request has been suppressed.
                    panel.DispatcherQueue.TryEnqueue(
                        () =>
                        {
                            if (activeView == view)
                                core.Navigate(target.AbsoluteUri);
                        });
                };
                core.LaunchingExternalUriScheme += (_, args) => args.Cancel =
                    true;
                core.DownloadStarting += (_, args) =>
                {
                    args.Cancel = true;
                    args.Handled = true;
                    status.Text =
                        "Downloads are disabled in the embedded browser.";
                };
                core.PermissionRequested += (_, args) =>
                {
                    args.SavesInProfile = false;
                    args.State = CoreWebView2PermissionState.Deny;
                };
                core.HistoryChanged += (_, _) => back.IsEnabled =
                    core.CanGoBack;
                core.DocumentTitleChanged += (_, _) =>
                {
                    heading.Text = string.IsNullOrWhiteSpace(core.DocumentTitle)
                                       ? title
                                       : core.DocumentTitle;
                };
                core.SourceChanged += (_, _) =>
                {
                    if (ParseAllowed(core.Source, policy) is {} source)
                        address.Text = source.AbsoluteUri;
                };
                core.NavigationCompleted += (_, args) =>
                {
                    if (navigationId != args.NavigationId)
                        return;
                    navigationId = null;
                    progress.Visibility = Visibility.Collapsed;
                    if (!args.IsSuccess && string.IsNullOrEmpty(status.Text))
                        status.Text =
                            $"Could not load the page ({args.WebErrorStatus}).";
                };
                core.Navigate(initial.AbsoluteUri);
            }
            catch (Exception)
            {
                if (activeView != view)
                    return;
                ReleaseView();
                status.Text = "Could not start the embedded browser. Check " +
                              "that the WebView2 Runtime is installed.";
                if (policy.AllowExternalFallback)
                    fallback.Content =
                        CreateExternalPanel(initial.AbsoluteUri, policy);
            }
        };
        return panel;
    }
}
