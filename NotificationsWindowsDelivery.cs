using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Microsoft.Windows.AppNotifications;

namespace Freetime.Notifications;

/// <summary>
/// Posts local Windows App SDK notifications. The host owns AppNotificationManager registration and activation.
/// </summary>
public sealed class WindowsNotificationDelivery : INotificationDelivery
{
    public const string ActivationUrlArgument = "freetimeNotificationUrl";

    public bool HasPermission()
    {
        try
        {
            return CanPost();
        }
        catch (Exception error) when (IsPlatformFailure(error))
        {
            return false;
        }
    }

    public bool TryPost(NotificationMessage message)
    {
        try
        {
            if (!CanPost())
                return false;
            var title = SafeText(message.Title, 140);
            var body = SafeText(message.Body, 360);
            var toast = new XElement(
                "toast",
                new XElement(
                    "visual",
                    new XElement(
                        "binding", new XAttribute("template", "ToastGeneric"),
                        new XElement("text", string.IsNullOrWhiteSpace(title)
                                                 ? "Freetime notification"
                                                 : title),
                        new XElement("text", body))));
            if (NotificationFeeds.IsHttps(message.Url) &&
                message.Url!.AbsoluteUri.Length <= 2048)
                toast.SetAttributeValue(
                    "launch",
                    $"{ActivationUrlArgument}={Uri.EscapeDataString(message.Url.AbsoluteUri)}");
            var notification = new AppNotification(
                toast.ToString(SaveOptions.DisableFormatting)) {
                Group = GroupFor(message.Category),
                Tag = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                    $"{message.SourceId.Length}:{message.SourceId}{message.EntryId}")))
                      [..16],
            };
            AppNotificationManager.Default.Show(notification);
            return notification.Id != 0;
        }
        catch (Exception error) when (IsPlatformFailure(error))
        {
            return false;
        }
    }

    public async Task RemoveCategoryAsync(NotificationCategory category)
    {
        try
        {
            if (AppNotificationManager.IsSupported())
                await AppNotificationManager.Default.RemoveByGroupAsync(
                    GroupFor(category));
        }
        catch (Exception error) when (IsPlatformFailure(error))
        {
            System.Diagnostics.Trace.TraceWarning(
                "Windows notification cleanup failed ({0}).",
                error.GetType().Name);
        }
    }

    private static bool CanPost() => AppNotificationManager.IsSupported() &&
                                     AppNotificationManager.Default.Setting
                                         == AppNotificationSetting.Enabled;

    private static bool IsPlatformFailure(Exception error) =>
        error is COMException or UnauthorizedAccessException or
        InvalidOperationException or NotSupportedException or ArgumentException
        or DllNotFoundException or TypeInitializationException;

    private static string GroupFor(NotificationCategory category) =>
        category switch {
            NotificationCategory.Updates => "freetime.updates",
            NotificationCategory.Changelogs => "freetime.notes",
            NotificationCategory.DeveloperMessages => "freetime.blog",
            _ => throw new ArgumentOutOfRangeException(nameof(category)),
        };

    private static string SafeText(string value, int limit)
    {
        var text = new StringBuilder();
        foreach (var rune in value.EnumerateRunes())
        {
            if (text.Length + rune.Utf16SequenceLength > limit)
                break;
            if (rune.Value is 9 or 10 or 13 or(>= 0x20 and <= 0xD7FF)
                    or(>= 0xE000 and <= 0xFFFD) or >= 0x10000)
                text.Append(rune.ToString());
        }
        return text.ToString();
    }
}
