using Freetime.Browser;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace Freetime.Donations;

public abstract record DonationTarget(string Label)
{
    private DonationTarget() : this("")
    {
    }
    public sealed record Link(string Label, string Url) : DonationTarget(Label);
    public sealed record Wallet(string Label, string Currency, string Address,
                                string? QrPayload = null)
        : DonationTarget(Label);
}

public static class FreetimeDonations
{
    public static Uri WalletUri(DonationTarget.Wallet wallet)
    {
        var scheme = wallet.Currency.Trim().ToLowerInvariant() switch {
            "btc" or "bitcoin" => "bitcoin",
            "ltc" or "litecoin" => "litecoin",
            "eth" or "ethereum" => "ethereum",
            var other when Uri.CheckSchemeName(other) &&
                other is not("http" or "https" or "file") => other,
            _ => throw new ArgumentException("Invalid wallet URI scheme.",
                                             nameof(wallet)),
        };
        ArgumentException.ThrowIfNullOrWhiteSpace(wallet.Address);
        return new Uri($"{scheme}:{wallet.Address}", UriKind.Absolute);
    }

    public static void CopyWallet(DonationTarget.Wallet wallet)
    {
        var data = new DataPackage();
        data.SetText(wallet.Address);
        Clipboard.SetContent(data);
    }

    public static async Task<bool> OpenWalletAsync(
        DonationTarget.Wallet wallet) =>
        await Launcher.LaunchUriAsync(WalletUri(wallet));

    public static FrameworkElement CreatePanel(
        IEnumerable<DonationTarget> targets)
    {
        var panel = new StackPanel { Spacing = 8 };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        foreach (var target in targets)
        {
            if (target is DonationTarget.Link link)
                Add(link.Label, () => FreetimeBrowser.OpenAsync(link.Url));
            else if (target is DonationTarget.Wallet wallet)
            {
                Add($"Open {wallet.Label}", () => OpenWalletAsync(wallet));
                Add($"Copy {wallet.Label} address",
                    () =>
                    {
                        CopyWallet(wallet);
                        return Task.FromResult(true);
                    });
            }
        }
        panel.Children.Add(status);
        return panel;

        void Add(string label, Func<Task<bool>> action)
        {
            var button = new Button { Content = label };
            button.Click += async (_, _) =>
            {
                button.IsEnabled = false;
                try
                {
                    status.Text =
                        await action() ? "" : "No app handled this action.";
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
            panel.Children.Add(button);
        }
    }

    public static async Task ShowWalletQrAsync(XamlRoot root,
                                               DonationTarget.Wallet wallet,
                                               Func<string, UIElement> renderQr)
    {
        var payload = wallet.QrPayload ?? wallet.Address;
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(renderQr(payload));
        content.Children.Add(new TextBlock { Text = payload,
                                             TextWrapping = TextWrapping.Wrap,
                                             IsTextSelectionEnabled = true });
        await new ContentDialog { XamlRoot = root, Title = wallet.Label,
                                  Content = content, CloseButtonText = "Close" }
            .ShowAsync();
    }
}
