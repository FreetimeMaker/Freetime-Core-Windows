using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace Freetime.Store;

public sealed record LumaStoreApp(
    string Id,
    string Name,
    string? PackageName,
    string? Summary,
    string? Description,
    string? Category,
    string? IconUrl,
    string? VersionName,
    long? VersionCode,
    string? DownloadUrl,
    long? DownloadCount
);

public sealed record LumaStoreRating(double Average, int Count);

public sealed class LumaStoreHttpException(HttpStatusCode statusCode)
: HttpRequestException
($"Luma Store API returned HTTP {(int)statusCode}", null, statusCode);

public sealed class LumaStoreClient(HttpClient? client = null)
{
    private const string BaseUrl = "https://api.free-time.me/v2/lumastore";
    private const long MaxResponseBytes = 16 * 1024 * 1024;
    private static readonly HttpClient DefaultClient = new(new HttpClientHandler { AllowAutoRedirect = false });
    private readonly HttpClient http = client ?? DefaultClient;

    public async Task<IReadOnlyList<LumaStoreApp>> ListAppsAsync(
        string? search = null,
        string? categoryId = null,
        string? platform = null,
        CancellationToken cancellationToken = default
    )
    {
        using var json = await FetchAsync(
            "/apps" + Query(
                ("search", search),
                ("category", categoryId),
                ("platform", platform)
            ),
            cancellationToken
        );
        return json.RootElement.EnumerateArray().Select(ParseApp).ToArray();
    }

    public async Task<LumaStoreApp> GetAppAsync(
        string id,
        string? platform = null,
        CancellationToken cancellationToken = default
    )
    {
        using var json = await FetchAsync(
            AppPath(id) + Query(("platform", platform)),
            cancellationToken
        );
        return ParseApp(json.RootElement);
    }

    public async Task<LumaStoreRating> GetRatingAsync(
        string id,
        CancellationToken cancellationToken = default
    )
    {
        using var json = await FetchAsync(
            AppPath(id) + "/ratings",
            cancellationToken
        );
        return new(
            json.RootElement.GetProperty("average").GetDouble(),
            json.RootElement.GetProperty("count").GetInt32()
        );
    }

    private async Task<JsonDocument> FetchAsync(
        string path,
        CancellationToken cancellationToken
    )
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            BaseUrl + path
        );
        request.Headers.Accept.ParseAdd("application/json");
        using var response = await http.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            timeout.Token
        );
        if (!response.IsSuccessStatusCode)
        throw new LumaStoreHttpException(response.StatusCode);
        await response.Content.LoadIntoBufferAsync(
            MaxResponseBytes,
            timeout.Token
        );
        using var body = await response.Content.ReadAsStreamAsync(timeout.Token);
        return await JsonDocument.ParseAsync(
            body,
            cancellationToken: timeout.Token
        );
    }

    private static string AppPath(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (id is "." or "..")
        throw new ArgumentException(
            "A Luma Store app ID is required.",
            nameof(id)
        );
        return "/apps/" + Uri.EscapeDataString(id);
    }

    private static string Query(params(string Key, string? Value)[] fields)
    {
        var query = string.Join(
            '&',
            fields.Where(field => !string.IsNullOrWhiteSpace(field.Value))
            .Select(field => field.Key + "=" + Uri.EscapeDataString(field.Value!))
        );
        return query.Length == 0 ? "" : "?" + query;
    }

    private static LumaStoreApp ParseApp(JsonElement app) => new(
        Text(app, "id") ?? throw new JsonException("Missing app ID."),
        Text(app, "name") ?? throw new JsonException("Missing app name."),
        Text(app, "package_name"),
        Text(app, "short_description") ?? Text(app, "summary"),
        Text(app, "description"),
        Text(app, "category"),
        Text(app, "icon_url"),
        Text(app, "version_name") ?? Text(app, "version"),
        Number(app, "version_code"),
        Text(app, "download_url"),
        Number(app, "download_count")
    );

    private static string? Text(
        JsonElement app,
        string name
    ) => app.TryGetProperty(
        name,
        out var field
    ) && field.ValueKind == JsonValueKind.String && field.GetString() is
    {
    }
    text && !string.IsNullOrWhiteSpace(text) ? text : null;

    private static long? Number(
        JsonElement app,
        string name
    ) => app.TryGetProperty(name, out var field) && long.TryParse(
        field.ToString(),
        NumberStyles.Integer,
        CultureInfo.InvariantCulture,
        out var number
    ) ? number : null;
}
