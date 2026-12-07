# Freetime Core for Windows

A native C# and WinUI 3 port of [Freetime Core](https://github.com/FreetimeMaker/Freetime-Core/tree/b97382d07475c4a35bf4a40c4ee7c5223f855c6b). The Windows modules ship in one .NET library. No JVM, Freetime account, or Luma Store installation is required. The Android-specific `FreetimeWarn` is intentionally excluded.

## Build and test

On Windows with the .NET 10 SDK or newer:

```sh
dotnet build Freetime-Core-Windows.slnx
dotnet run --project tests/Freetime.Core.Tests.csproj

```

The automated checks use temporary files and fake HTTP handlers and do not start external apps or contact live feeds.

## Use in a WinUI 3 app

Install `Freetime.Core.Windows` from your NuGet feed once it has been published, or point NuGet to the local package folder produced by `dotnet pack`:

```sh
dotnet add package Freetime.Core.Windows --version 0.1.0-preview.1
```

Use a WinUI 3 host targeting `net10.0-windows10.0.26100.0` or a compatible later target. The package references Windows App SDK 2.7.0; the host configures WinUI and Windows App Runtime deployment. Keep the host's Windows SDK build tools reference (or install the Windows SDK for the target platform); the library does not redistribute build tooling as a direct dependency. Create UI controls on the UI thread. The application owns its package identity and app-private storage directory.

- **Core:** `FreetimePreferences` reads and writes JSON settings. Use a separate file per app and avoid concurrent writes from multiple processes.
- **Design:** `FreetimeTheme.Bind` on a root `Grid` supports system, light, dark, black OLED backgrounds and automatic switching at 07:00/19:00. Dispose the binding on the UI thread. `FloatingBottomNavigation` uses native in-app Acrylic with an opaque fallback for reduced transparency or high contrast. Its motion and appearance can be updated through `ApplyPreferences`. Fluent and Windows accessibility settings replace Material You and Compose-specific glass shaders/templates; this is not a pixel-identical Material port.
- **Browser:** `FreetimeBrowser.OpenAsync` routes to the default browser or a host callback. `CreateEmbeddedPanel` hosts WebView2 with JavaScript off by default, optional exact host allowlisting for navigations (not subresources), and no downloads or native bridge. Install the WebView2 Runtime on the host machine.
- **Donations:** native donation panel, clipboard, wallet URI and QR dialog with a host-supplied renderer. Use trusted host-configured donation targets.
- **Store:** `LumaStoreClient` reads the public catalog, app details and ratings. It does not install packages or submit ratings.
- **Games:** `new LumaGames(backend).ForGame(gameId)` gives the upstream game-service contract, including saves, achievements, leaderboards, currencies and LiveOps. The app implements `IGamesBackend` and `IGameServices` for its authenticated service. No server or HTTP adapter is bundled.

### Notifications

Register the host with Windows App SDK `AppNotificationManager` and handle its activation arguments, or inject your own `INotificationDelivery`. Start with `InitializeAsync` and use `ResumeAsync` on later launches. Dispose without clearing persisted configuration or use `StopAsync` to clear it. Polling runs only while the host process is alive; the first successful check silently establishes a baseline by default.

```csharp
using Freetime.Notifications;

var notifications = new FreetimeNotifications(appPrivateDirectory, "1.2.0");
await notifications.InitializeAsync(new NotificationConfiguration
{
    Sources = new NotificationSource[]
    {
        new GitHubReleaseSource("your-owner", "your-repository"),
        new DeveloperBlogSource(),
    },
});
```

Use release sources for the installed app, not a different product sharing its name. Optional F-Droid sources are metadata-only and require an explicit installed version code; they are not a Windows update feed. Notification URLs are passed to the host, not opened automatically.

### Windows update checks

Use `FreetimeUpdater` with an `IWindowsReleaseSource` for the app's Windows channel and architecture. `WindowsManifestReleaseSource` reads an HTTPS manifest such as `{"appId":"my-app","packageIdentity":"Example.MyApp","version":"2.1.0.0"}`. Call `CheckAsync("my-app", "Example.MyApp", installedVersion)` to compare the version and verify the package identity. The library reports the result but does not download, run or install anything. `LumaStoreUpdateCatalog` exposes display metadata only; Android version codes or APK URLs never determine a Windows update.

## Publish to NuGet.org

1. Commit the release sources and set the version in `Freetime-Core-Windows.csproj`. Use a new version for every upload.
2. Build the package and its symbols:

    ```sh
    dotnet pack Freetime-Core-Windows.csproj -c Release -o Output/nuget
    ```

3. After reviewing the package, publish the `.nupkg` with a NuGet.org API key authorized for `Freetime.Core.Windows`. Store the key in your environment or CI secret store, not in the repository. For the current preview version, run in PowerShell:

    ```powershell
    dotnet nuget push Output/nuget/Freetime.Core.Windows.0.1.0-preview.1.nupkg --source https://api.nuget.org/v3/index.json --api-key $env:NUGET_API_KEY
    ```

    Keep the matching `.snupkg` alongside the `.nupkg` so the push can upload symbols too. Verify package ID availability or ownership before the first upload.

Licensed under GPL-3.0; see `LICENSE`.
