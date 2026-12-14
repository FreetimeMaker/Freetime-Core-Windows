using Freetime.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace Freetime.Browser;

public sealed record BrowserOptions(
    BrowserMode Mode = BrowserMode.External,
    bool AllowExternalFallback = true,
    IReadOnlyCollection<string>? AllowedHosts = null,
    bool AllowHttp = false
);

public static partial class FreetimeBrowser
{
    public static bool IsAllowed(
        string url,
        BrowserOptions? options = null
    ) => ParseAllowed(url, options ?? new()) is not null;

    private static Uri? ParseAllowed(
        string url,
        BrowserOptions options
    ) => Uri.TryCreate(
        url,
        UriKind.Absolute,
        out var uri
    ) && uri.IsWellFormedOriginalString() && uri.Host.Length > 0 && uri.UserInfo.Length == 0 && (uri.Scheme == Uri.UriSchemeHttps || (options.AllowHttp && uri.Scheme == Uri.UriSchemeHttp)) && (options.AllowedHosts is not { Count : > 0 } hosts || hosts.Contains(
        uri.IdnHost,
        StringComparer.OrdinalIgnoreCase
    )) ? uri : null;

    public static async Task<bool> OpenAsync(
        string url,
        BrowserOptions? options = null,
        Func<Uri, Task<bool>>? openInApp = null
    )
    {
        options ??= new();
        var uri = ParseAllowed(url, options) ?? throw new ArgumentException(
            "URL is not allowed by BrowserOptions.",
            nameof(url)
        );
        if (options.Mode == BrowserMode.InApp && openInApp is not null && await openInApp(uri))
        return true;
        return (options.Mode == BrowserMode.External || options.AllowExternalFallback) && await Launcher.LaunchUriAsync(uri);
    }

    /// <summary>Explicitly opens an allowed URL in the system browser, independent of fallback settings.</summary>
    public static Task<bool> OpenExternalAsync(
        string url,
        BrowserOptions? options = null
    ) => OpenAsync(
        url,
        (options ?? new()) with { Mode = BrowserMode.External }
    );

    public static FrameworkElement CreateExternalPanel(
        string url,
        BrowserOptions? options = null
    )
    {
        var panel = new StackPanel { Spacing = 8 };
        var address = new TextBlock { Text = url, TextWrapping = TextWrapping.Wrap };
        var button = new Button { Content = "Open in browser", IsEnabled = IsAllowed(
            url,
            options
        ) };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            try
            {
                status.Text = await OpenExternalAsync(
                    url,
                    options
                ) ? "" : "No browser handled the URL.";
            }
            catch (Exception ex)
            {
                status.Text = ex.Message;
            }
            finally
            {
                button.IsEnabled = true;
            }
        };
        panel.Children.Add(address);
        panel.Children.Add(button);
        panel.Children.Add(status);
        return panel;
    }
}
