using Freetime.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace Freetime.Browser;

public static partial class FreetimeBrowser
{
    private enum LoadState { Idle, Starting, Navigating, DocumentReady, Loaded, Failed }

    /// <summary>Creates a WinUI browser panel on the host UI thread.</summary>
    /// <remarks>
    /// The host supplies the layout and can remove the panel from its close callback.
    /// Unloading closes the WebView; reloading starts a new view at the initial URL.
    /// The host allowlist applies to navigation, not every network subresource.
    /// </remarks>
    public static FrameworkElement CreateEmbeddedPanel(
        string initialUrl,
        BrowserOptions? options = null,
        string title = "Browser",
        bool javaScriptEnabled = false,
        Action? onClose = null
    ) => CreateEmbeddedPanel(
        initialUrl,
        options,
        title,
        javaScriptEnabled,
        onClose,
        null
    );

    /// <summary>Creates a browser panel with an optional notification for blocked top-level navigation.</summary>
    /// <remarks>The callback receives an untrusted URL. The panel cancels the navigation and never launches it externally.</remarks>
    public static FrameworkElement CreateEmbeddedPanel(
        string initialUrl,
        BrowserOptions? options,
        string title,
        bool javaScriptEnabled,
        Action? onClose,
        Action<string>? onExternalNavigation
    )
    {
        options ??= new(Mode: BrowserMode.InApp);
        var policy = options with { AllowedHosts = options.AllowedHosts?.ToArray() };
        var initial = ParseAllowed(initialUrl, policy);
        Uri? current = initial;
        WebView2? activeView = null;
        LoadState state = LoadState.Idle;
        bool launchPending = false;
        int lifetime = 0;

        var panel = new Grid { RowSpacing = 8 };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(
            1,
            GridUnitType.Star
        ) });
        var chrome = new StackPanel { Spacing = 6 };
        var commands = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var back = new Button { Content = "Back", IsEnabled = false };
        var external = new Button { Content = "Open in browser", IsEnabled = initial is not null };
        var retry = new Button { Content = "Retry", Visibility = Visibility.Collapsed };
        commands.Children.Add(back);
        if (onClose is not null)
        {
            var close = new Button { Content = "Close" };
            close.Click += (_, _) => onClose();
            commands.Children.Add(close);
        }
        commands.Children.Add(external);
        commands.Children.Add(retry);
        var heading = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap };
        var address = new TextBlock { Text = initial?.AbsoluteUri ?? "", TextWrapping = TextWrapping.Wrap };
        var progress = new ProgressBar { Visibility = Visibility.Collapsed };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var notice = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var externalStatus = new TextBlock { TextWrapping = TextWrapping.Wrap };
        chrome.Children.Add(commands);
        chrome.Children.Add(heading);
        chrome.Children.Add(address);
        chrome.Children.Add(progress);
        chrome.Children.Add(status);
        chrome.Children.Add(notice);
        chrome.Children.Add(externalStatus);
        panel.Children.Add(chrome);

        void SetState(LoadState next, string message = "")
        {
            state = next;
            status.Text = message;
            retry.Visibility = next == LoadState.Failed ? Visibility.Visible : Visibility.Collapsed;
            progress.Visibility = next is LoadState.Starting or LoadState.Navigating or LoadState.DocumentReady ? Visibility.Visible : Visibility.Collapsed;
            progress.IsIndeterminate = next == LoadState.Starting;
            // WebView2 reports document milestones, not byte or percentage progress.
            progress.Value = next switch { LoadState.DocumentReady => 75, LoadState.Loaded => 100, _ => 0 };
        }

        void SetCurrent(Uri? url)
        {
            if (current?.AbsoluteUri != url?.AbsoluteUri)
            externalStatus.Text = "";
            current = url;
            address.Text = url?.AbsoluteUri ?? "";
            external.IsEnabled = url is not null && !launchPending;
        }

        back.Click += (_, _) =>
        {
            if (activeView is { CanGoBack: true } view)
            view.GoBack();
        };
        external.Click += async (_, _) =>
        {
            if (current is not { } target || launchPending)
            return;
            var requestLifetime = lifetime;
            launchPending = true;
            external.IsEnabled = false;
            externalStatus.Text = "";
            string message;
            try
            {
                message = await OpenExternalAsync(
                    target.AbsoluteUri,
                    policy
                ) ? "" : "No browser handled the URL.";
            }
            catch (Exception ex)
            {
                message = ex.Message;
            }
            if (requestLifetime != lifetime)
            return;
            launchPending = false;
            external.IsEnabled = current is not null;
            if (current?.AbsoluteUri == target.AbsoluteUri)
            externalStatus.Text = message;
        };

        void ReleaseView()
        {
            var view = activeView;
            activeView = null;
            back.IsEnabled = false;
            if (view is not null)
            {
                panel.Children.Remove(view);
                view.Close();
            }
        }

        void FailStart()
        {
            ReleaseView();
            SetState(
                LoadState.Failed,
                "Could not start the embedded browser. Check that the WebView2 Runtime is installed."
            );
        }

        async Task StartViewAsync()
        {
            if (activeView is not null)
            return;
            if (current is not { } target)
            {
                SetState(
                    LoadState.Failed,
                    "URL is not allowed by BrowserOptions."
                );
                return;
            }

            var startLifetime = lifetime;
            WebView2? view = null;
            try
            {
                notice.Text = "";
                heading.Text = title;
                SetState(LoadState.Starting);
                view = new WebView2();
                activeView = view;
                Grid.SetRow(view, 1);
                panel.Children.Add(view);
                await view.EnsureCoreWebView2Async();
                if (activeView != view)
                return;

                var core = view.CoreWebView2 ?? throw new InvalidOperationException("WebView2 did not initialize.");
                var settings = core.Settings;
                settings.IsScriptEnabled = javaScriptEnabled;
                settings.IsWebMessageEnabled = false;
                settings.AreHostObjectsAllowed = false;
                settings.AreDevToolsEnabled = false;
                settings.AreDefaultContextMenusEnabled = false;
                settings.AreBrowserAcceleratorKeysEnabled = false;
                settings.AreDefaultScriptDialogsEnabled = false;
                settings.IsBuiltInErrorPageEnabled = false;

                // Each fresh WebView is its own generation. IDs distinguish overlapping
                // documents, including retries of the very same URL.
                ulong? navigationId = null;
                bool processLost = false;
                bool OwnsView() => activeView == view && !processLost;
                bool OwnsDocument(ulong id) => OwnsView() && navigationId == id;

                core.NavigationStarting += (_, args) =>
                {
                    var destination = ParseAllowed(args.Uri, policy);
                    if (!OwnsView() || destination is null)
                    {
                        args.Cancel = true;
                        if (!OwnsView())
                        return;
                        const string blocked = "Navigation blocked by browser policy.";
                        if (navigationId == args.NavigationId || navigationId is null)
                        {
                            navigationId = null;
                            notice.Text = "";
                            SetState(LoadState.Failed, blocked);
                        }
                        else notice.Text = blocked;
                        onExternalNavigation?.Invoke(args.Uri);
                        return;
                    }
                    var sameAttempt = navigationId == args.NavigationId;
                    navigationId = args.NavigationId;
                    SetCurrent(destination);
                    notice.Text = "";
                    if (!sameAttempt)
                    SetState(LoadState.Navigating);
                };
                core.FrameNavigationStarting += (
                    _,
                    args
                ) => args.Cancel = !OwnsView() || !IsAllowed(args.Uri, policy);
                core.NewWindowRequested += (_, args) =>
                {
                    args.Handled = true;
                    if (!OwnsView())
                    return;
                    var destination = ParseAllowed(args.Uri, policy);
                    if (destination is null || !args.IsUserInitiated)
                    {
                        notice.Text = "New window blocked by browser policy.";
                        return;
                    }
                    panel.DispatcherQueue.TryEnqueue(() =>
                    {
                        if (OwnsView())
                        core.Navigate(destination.AbsoluteUri);
                    });
                };
                core.LaunchingExternalUriScheme += (
                    _,
                    args
                ) => args.Cancel = true;
                core.ServerCertificateErrorDetected += (
                    _,
                    args
                ) => args.Action = CoreWebView2ServerCertificateErrorAction.Cancel;
                core.DownloadStarting += (_, args) =>
                {
                    args.Cancel = true;
                    args.Handled = true;
                    if (OwnsView())
                    notice.Text = "Downloads are disabled in the embedded browser.";
                };
                core.PermissionRequested += (_, args) =>
                {
                    args.SavesInProfile = false;
                    args.State = CoreWebView2PermissionState.Deny;
                };
                core.HistoryChanged += (_, _) =>
                {
                    if (OwnsView())
                    back.IsEnabled = core.CanGoBack;
                };
                core.DocumentTitleChanged += (_, _) =>
                {
                    if (OwnsView())
                    heading.Text = string.IsNullOrWhiteSpace(core.DocumentTitle) ? title : core.DocumentTitle;
                };
                core.SourceChanged += (_, args) =>
                {
                    // New-document URLs come from the ID-bearing navigation events.
                    if (OwnsView() && !args.IsNewDocument && navigationId is null && ParseAllowed(
                        core.Source,
                        policy
                    ) is { } source)
                    SetCurrent(source);
                };
                core.DOMContentLoaded += (_, args) =>
                {
                    if (OwnsDocument(args.NavigationId))
                    SetState(LoadState.DocumentReady);
                };
                core.NavigationCompleted += (_, args) =>
                {
                    if (!OwnsDocument(args.NavigationId))
                    return;
                    navigationId = null;
                    back.IsEnabled = core.CanGoBack;
                    if (args.HttpStatusCode >= 400)
                    SetState(
                        LoadState.Failed,
                        $"Could not load the page (HTTP {args.HttpStatusCode})."
                    );
                    else if (!args.IsSuccess)
                    SetState(
                        LoadState.Failed,
                        $"Could not load the page ({args.WebErrorStatus})."
                    );
                    else
                    {
                        if (ParseAllowed(core.Source, policy) is { } source)
                        SetCurrent(source);
                        SetState(LoadState.Loaded);
                    }
                };
                core.ProcessFailed += (_, args) =>
                {
                    if (!OwnsView() || args.ProcessFailedKind is not
                    (CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited))
                    return;
                    processLost = true;
                    back.IsEnabled = false;
                    SetState(
                        LoadState.Failed,
                        "The embedded browser process exited."
                    );
                    retry.IsEnabled = false;
                    // Close outside the WebView callback; leave Retry to create the replacement.
                    panel.DispatcherQueue.TryEnqueue(() =>
                    {
                        if (activeView != view)
                        return;
                        ReleaseView();
                        retry.IsEnabled = true;
                    });
                };
                core.Navigate(target.AbsoluteUri);
            }
            catch (Exception) when (startLifetime == lifetime && activeView == view)
            {
                FailStart();
            }
            catch (Exception) when (startLifetime != lifetime || activeView != view)
            {
                // Initialization can fail after the panel has already released this view.
            }
        }

        retry.Click += async (_, _) =>
        {
            if (state != LoadState.Failed)
            return;
            if (activeView?.CoreWebView2 is { } core && current is { } target)
            {
                notice.Text = "";
                SetState(LoadState.Starting);
                try
                {
                    if (ParseAllowed(
                        core.Source,
                        policy
                    )?.AbsoluteUri == target.AbsoluteUri)
                    core.Reload();
                    else core.Navigate(target.AbsoluteUri);
                }
                catch (Exception)
                {
                    FailStart();
                }
            }
            else await StartViewAsync();
        };
        panel.Unloaded += (_, _) =>
        {
            lifetime++;
            launchPending = false;
            retry.IsEnabled = true;
            ReleaseView();
            SetState(LoadState.Idle);
        };
        panel.Loaded += async (_, _) =>
        {
            if (activeView is not null)
            return;
            SetCurrent(initial);
            externalStatus.Text = "";
            await StartViewAsync();
        };
        return panel;
    }
}
