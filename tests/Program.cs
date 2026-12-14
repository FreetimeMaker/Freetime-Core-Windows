using System.Net;
using Freetime.Browser;
using Freetime.Core;
using Freetime.Design;
using Freetime.Donations;
using Freetime.Notifications;
using Freetime.Updater;
using Freetime.Store;

using Microsoft.UI.Xaml;

var strict = new BrowserOptions(BrowserMode.InApp, false, new[] { "example.org" });
Check(FreetimeBrowser.IsAllowed("https://EXAMPLE.ORG/path", strict), "Exact host matching");
Check(!FreetimeBrowser.IsAllowed("https://example.org.evil.test/", strict), "Reject unrelated hosts");
Check(!FreetimeBrowser.IsAllowed("file:///C:/test", strict), "Reject file URLs");
Check(!FreetimeBrowser.IsAllowed("http://example.org", strict), "HTTPS by default");
Check(FreetimeBrowser.IsAllowed("http://example.org", strict with { AllowHttp = true }), "Opt-in HTTP");
Check(await FreetimeBrowser.OpenAsync("https://example.org", strict, uri => Task.FromResult(uri.Host == "example.org")), "In-app routing");
Check(!await FreetimeBrowser.OpenAsync("https://example.org", strict), "No implicit external fallback");

var report = FreetimeDiagnostics.CreateReport(new Dictionary<FreetimeModule, FreetimeModuleStatus>
{
    [FreetimeModule.Store] = FreetimeModuleStatus.Available,
    [FreetimeModule.Browser] = (FreetimeModuleStatus)42,
});
Check(report == "freetime-diagnostics: 1\nsdk-version: 4.2.0\nplatform: Windows\nmodule.core: Unknown\nmodule.browser: Unknown\nmodule.design: Unknown\nmodule.donations: Unknown\nmodule.freetime-warn: Unknown\nmodule.games: Unknown\nmodule.notifications: Unknown\nmodule.store: Available\nmodule.updater: Unknown\n", "Stable, whitelisted diagnostic report");
Check(FreetimeDiagnostics.FromId("store") == FreetimeModule.Store, "Stable diagnostic module ID");
Check(DesignAdaptiveNavigation.ResolveNavigationType(599) == DesignNavigationType.BottomBar, "Compact navigation");
Check(DesignAdaptiveNavigation.ResolveNavigationType(600) == DesignNavigationType.Rail, "Navigation rail boundary");
Check(DesignAdaptiveNavigation.ResolveNavigationType(840) == DesignNavigationType.Drawer, "Navigation drawer boundary");
Check(DesignAdaptiveNavigation.ResolveSelectedIndex(new[] { "one", "two" }, "missing") == -1, "No implicit selection");

var settings = new FreetimePreferencesState();
Check(FreetimeTheme.Resolve(settings, new(7, 0)) == ElementTheme.Light, "Light boundary");
Check(FreetimeTheme.Resolve(settings, new(19, 0)) == ElementTheme.Dark, "Dark boundary");
Check(FreetimeTheme.Resolve(settings with { DarkHour = 7 }, new(12, 0)) == ElementTheme.Default, "Equal boundaries follow system");
Check(FreetimeTheme.Resolve(settings with { DarkHour = 5, LightHour = 10 }, new(6, 0)) == ElementTheme.Dark, "Daytime dark interval");
Check(FreetimeDonations.WalletUri(new("Bitcoin", "BTC", "address")).OriginalString == "bitcoin:address", "Wallet alias");

var dir = Directory.CreateTempSubdirectory();
try
{
    var preferences = new FreetimePreferences(Path.Combine(dir.FullName, "preferences.json"));
    Check(preferences.Read() == settings, "Preference defaults");
    preferences.Update(state => state with { BrowserMode = BrowserMode.InApp });
    Check(preferences.Read().BrowserMode == BrowserMode.InApp, "Persist preferences");
    preferences.Reset();
    Check(preferences.Read() == settings, "Reset preferences");

    var delivery = new MemoryDelivery();
    await using (var notices = new FreetimeNotifications(dir.FullName, "1.0", delivery: delivery))
    {
        await notices.InitializeAsync(new NotificationConfiguration());
        await notices.SetCategoryEnabledAsync(NotificationCategory.Updates, false);
        Check(delivery.Removed == NotificationCategory.Updates, "Disable removes posted update notifications");
        Check((await notices.CheckNowAsync()).CheckedSources == 0, "No implicit network sources");
    }
    await using (var notices = new FreetimeNotifications(dir.FullName, "1.0", delivery: delivery))
    {
        await notices.ResumeAsync();
        Check(!await notices.IsCategoryEnabledAsync(NotificationCategory.Updates), "Notification overrides survive resume");
    }
}
finally { dir.Delete(recursive: true); }

using var http = new HttpClient(new StubHandler(request =>
{
    Check(request.RequestUri!.AbsolutePath == "/v2/lumastore/apps", "Store list endpoint");
    Check(request.RequestUri.Query == "?search=two%20words&platform=windows", "Store query encoding");
    return new HttpResponseMessage(HttpStatusCode.OK)
    {
        Content = new StringContent("""[{"id":"demo","name":"Demo","summary":"Fallback","version_code":"42"}]"""),
    };
}));
var app = (await new LumaStoreClient(http).ListAppsAsync("two words", platform: "windows")).Single();
Check(app.Id == "demo" && app.Summary == "Fallback" && app.VersionCode == 42, "Store response mapping");
using var manifest = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
{
    Content = new StringContent("""{"appId":"sample","packageIdentity":"Example.Sample","version":"2.1.0.0"}"""),
}));
var updater = new FreetimeUpdater(new WindowsManifestReleaseSource(new Uri("https://example.org/windows.json"), manifest));
Check(await updater.CheckAsync("sample", "Example.Sample", new Version(2, 0)) is UpdateCheck.Available, "Windows update available");
Check(await updater.CheckAsync("sample", "Example.Sample", new Version(2, 1)) is UpdateCheck.UpToDate, "Zero-fill version components");
Check(await updater.CheckAsync("sample", "Other.Sample", new Version(2, 0)) is UpdateCheck.PackageMismatch, "Reject other package identities");
Console.WriteLine("Freetime Core checks passed.");

static void Check(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException(name);
}

sealed class MemoryDelivery : INotificationDelivery
{
    public NotificationCategory? Removed { get; private set; }
    public bool HasPermission() => true;
    public bool TryPost(NotificationMessage message) => true;
    public Task RemoveCategoryAsync(NotificationCategory category)
    {
        Removed = category;
        return Task.CompletedTask;
    }
}

sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(respond(request));
}
