using Freetime.Store;
using System.Net.Http;
using System.Text.Json;

namespace Freetime.Updater;

/// <summary>Metadata from a host-configured Windows release feed. PackageIdentity
/// is the host's stable package identifier, not an Android package name.</summary>
public sealed record WindowsRelease(string? PackageIdentity, Version? Version,
                                    string? DisplayVersion = null);

public interface IWindowsReleaseSource
{
    /// <summary>Resolve Windows metadata for this app and the host-configured
    /// channel and architecture. Do not fall back to another platform.</summary>
    Task<WindowsRelease> LatestReleaseAsync(
        string appId, CancellationToken cancellationToken = default);
}

/// <summary>Reads a host-owned HTTPS manifest for one Windows channel and architecture.
/// The manifest contains appId, packageIdentity, version and optional displayVersion.</summary>
public sealed class WindowsManifestReleaseSource : IWindowsReleaseSource
{
    private static readonly HttpClient DefaultClient =
        new(new HttpClientHandler { AllowAutoRedirect = false,
                                    UseCookies = false });
    private readonly Uri endpoint;
    private readonly HttpClient http;

    public WindowsManifestReleaseSource(Uri endpoint, HttpClient? http = null)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (!endpoint.IsAbsoluteUri || endpoint.Scheme != Uri.UriSchemeHttps ||
            endpoint.Host.Length == 0 || endpoint.UserInfo.Length != 0)
            throw new ArgumentException(
                "The Windows manifest endpoint must be an HTTPS URL.",
                nameof(endpoint));
        this.endpoint = endpoint;
        this.http = http ?? DefaultClient;
    }

    public async Task<WindowsRelease> LatestReleaseAsync(
        string appId, CancellationToken cancellationToken = default)
    {
        using var timeout =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var response =
            await http
                .GetAsync(endpoint, HttpCompletionOption.ResponseHeadersRead,
                          timeout.Token)
                .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(64 * 1024, timeout.Token)
            .ConfigureAwait(false);
        using var stream =
            await response.Content.ReadAsStreamAsync(timeout.Token)
                .ConfigureAwait(false);
        using var json =
            await JsonDocument
                .ParseAsync(stream, cancellationToken: timeout.Token)
                .ConfigureAwait(false);
        var root = json.RootElement;
        if (Text("appId") != appId)
            throw new JsonException(
                "The Windows manifest app ID did not match the requested app.");
        return new WindowsRelease(
            Text("packageIdentity"),
            Version.TryParse(Text("version"), out var version) ? version : null,
            Text("displayVersion"));

        string ? Text(string name) => root.TryGetProperty(name, out var value)
                                          ? value.GetString()
                                          : null;
    }
}

public abstract record UpdateCheck
{
    private UpdateCheck()
    {
    }

    public sealed record Available(WindowsRelease Release) : UpdateCheck;
    public sealed record UpToDate(Version LatestVersion) : UpdateCheck;
    public sealed record PackageMismatch : UpdateCheck;
    public sealed record MissingVersion : UpdateCheck;
}

/// <summary>Compares host-supplied Windows release metadata. Does not download,
/// launch, or install anything.</summary>
public sealed class FreetimeUpdater(IWindowsReleaseSource source)
{
    private readonly IWindowsReleaseSource source =
        source ?? throw new ArgumentNullException(nameof(source));

    /// <summary>Package identity is an exact ordinal match. Missing version
    /// components compare as zero. Source failures propagate to the caller.</summary>
    public async Task<UpdateCheck> CheckAsync(
        string appId, string packageIdentity, Version installedVersion,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appId);
        ArgumentException.ThrowIfNullOrWhiteSpace(packageIdentity);
        ArgumentNullException.ThrowIfNull(installedVersion);
        cancellationToken.ThrowIfCancellationRequested();

        var release = await source.LatestReleaseAsync(appId, cancellationToken)
                          .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (!string.Equals(release.PackageIdentity, packageIdentity,
                           StringComparison.Ordinal))
            return new UpdateCheck.PackageMismatch();
        if (release.Version is not {} latest)
            return new UpdateCheck.MissingVersion();

        return Normalize(latest) > Normalize(installedVersion)
                   ? new UpdateCheck.Available(release)
                   : new UpdateCheck.UpToDate(latest);
    }

    private static Version Normalize(Version version) =>
        new(version.Major, version.Minor, Math.Max(0, version.Build),
            Math.Max(0, version.Revision));
}

/// <summary>A read-only catalog view, not a Windows release source. The platform
/// filter is a catalog query, not proof of platform support. Artifact URLs and
/// Android version codes are deliberately not exposed.</summary>
public sealed class LumaStoreUpdateCatalog(LumaStoreClient? store = null)
{
    private readonly LumaStoreClient store = store ?? new LumaStoreClient();

    public async Task<LumaStoreCatalogEntry> GetAppAsync(
        string storeId, CancellationToken cancellationToken = default)
    {
        var app = await store
                      .GetAppAsync(storeId, platform: "windows",
                                   cancellationToken: cancellationToken)
                      .ConfigureAwait(false);
        return new LumaStoreCatalogEntry(app.Id, app.Name, app.Summary);
    }
}

public sealed record LumaStoreCatalogEntry(string Id, string Name,
                                           string? Summary);
