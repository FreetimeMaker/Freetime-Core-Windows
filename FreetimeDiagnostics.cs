using System.Text;

namespace Freetime.Core;

public enum FreetimePlatform { Windows }
public enum FreetimeModuleStatus { Available, Unavailable, Unknown }
public enum FreetimeModule { Core, Browser, Design, Donations, FreetimeWarn, Games, Notifications, Store, Updater }

public static class FreetimeDiagnostics
{
    private static readonly (FreetimeModule Module, string Id)[] Modules = [(FreetimeModule.Core, "core"), (FreetimeModule.Browser, "browser"), (FreetimeModule.Design, "design"), (FreetimeModule.Donations, "donations"), (FreetimeModule.FreetimeWarn, "freetime-warn"), (FreetimeModule.Games, "games"), (FreetimeModule.Notifications, "notifications"), (FreetimeModule.Store, "store"), (FreetimeModule.Updater, "updater"), ];

    public static FreetimePlatform Platform => FreetimePlatform.Windows;

    public static FreetimeModule FromId(string id)
    {
        foreach (var entry in Modules)
        if (entry.Id == id) return entry.Module;
        throw new ArgumentException(
            "Unsupported Freetime module ID",
            nameof(id)
        );
    }

    public static string CreateReport(IReadOnlyDictionary<FreetimeModule, FreetimeModuleStatus>? statuses = null)
    {
        var text = new StringBuilder("freetime-diagnostics: 1\n");
        text.Append("sdk-version: ").Append(FreetimeSdk.Version).Append('\n');
        text.Append("platform: ").Append(Platform).Append('\n');
        foreach (var (module, id) in Modules)
        {
            var status = statuses is not null && statuses.TryGetValue(
                module,
                out var value
            ) ? value : FreetimeModuleStatus.Unknown;
            var label = status switch
            {
            FreetimeModuleStatus.Available => "Available", FreetimeModuleStatus.Unavailable => "Unavailable", _ => "Unknown", };
            text.Append("module.").Append(id).Append(": ").Append(label).Append('\n');
        }
        return text.ToString();
    }
}
