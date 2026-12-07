using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Freetime.Notifications;

internal sealed record NotificationEntry(string Id, string Title, string Body,
                                         Uri? Url, string? VersionName = null,
                                         long? VersionCode = null);

internal static class NotificationFeeds
{
    private const int MaxBytes = 16 * 1024 * 1024;
    private static readonly HttpClient Client = new(new HttpClientHandler {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.GZip |
                                 DecompressionMethods.Deflate |
                                 DecompressionMethods.Brotli,
    });

    private static readonly Regex VersionPattern =
        new(@"\A[vV]?([0-9]+(?:\.[0-9]+)*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]" +
            @"+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\z");

    internal static void ValidateSource(NotificationSource source)
    {
        static bool RepoSegment(string value) =>
            value is not null and not "." and not ".." &&
            Regex.IsMatch(value, @"\A[A-Za-z0-9_.-]+\z");
        switch (source)
        {
        case GitHubReleaseSource github when RepoSegment(github.Owner) &&
            RepoSegment(github.Repository):
            break;
        case FDroidVersionSource fdroid when fdroid.PackageName is not null &&
            Regex.IsMatch(fdroid.PackageName,
                          @"\A[A-Za-z0-9_]+(?:\.[A-Za-z0-9_]+)+\z"):
            if (fdroid.ApiUrl is not null)
                RequireHttps(fdroid.ApiUrl);
            break;
        case DeveloperBlogSource blog:
            RequireHttps(blog.ApiUrl);
            var blogUri = RequireHttps(blog.BlogUrl);
            if (blogUri.Query.Length != 0 || blogUri.Fragment.Length != 0 ||
                blog.Categories?.Any(string.IsNullOrWhiteSpace) == true)
                throw new ArgumentException(
                    "Use a blog base URL without a query or fragment and " +
                    "nonblank category names.");
            break;
        default:
            throw new ArgumentException(
                "Invalid or unsupported notification source.", nameof(source));
        }
    }

    internal static bool IsHttps(Uri? uri) =>
        uri
        is { IsAbsoluteUri : true, Scheme : "https", UserInfo.Length : 0 } &&
        uri.Host.Length > 0 && !uri.Authority.Contains('@') &&
        !uri.GetLeftPart(UriPartial.Authority).Contains('@');

    private static Uri RequireHttps(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && IsHttps(uri)
            ? uri
            : throw new ArgumentException("Notification URLs must use HTTPS " +
                                          "without embedded credentials.");

    internal static bool IsFeedFailure(Exception error,
                                       CancellationToken token) =>
        !token.IsCancellationRequested
        && error is HttpRequestException or IOException or InvalidDataException
        or JsonException or FormatException or InvalidOperationException or
        KeyNotFoundException or ArgumentException or OperationCanceledException;

    internal static string FailureMessage(Exception error) => error switch {
        FeedException feed => feed.Message,
        OperationCanceledException => "Notification request timed out.",
        HttpRequestException => "Notification endpoint could not be reached.",
        _ => "Notification source could not be read. Check the endpoint and " +
             "expected JSON schema.",
    };

    internal static async Task<IReadOnlyList<NotificationEntry>> FetchAsync(
        NotificationSource source, CancellationToken token)
    {
        var url = source switch {
            GitHubReleaseSource github =>
                $"https://api.github.com/repos/{github.Owner}/{github.Repository}/releases?per_page=100",
            FDroidVersionSource fdroid =>
                fdroid.ApiUrl ??
                $"https://f-droid.org/api/v1/packages/{fdroid.PackageName}",
            DeveloperBlogSource blog => blog.ApiUrl,
            _ =>
                throw new ArgumentException("Unsupported notification source."),
        };
        using var json =
            await GetJsonAsync(RequireHttps(url), source is FDroidVersionSource,
                               token)
                .ConfigureAwait(false);
        return source switch {
            GitHubReleaseSource github => ParseGitHub(github, json.RootElement),
            FDroidVersionSource fdroid => ParseFDroid(fdroid, json.RootElement),
            DeveloperBlogSource blog => ParseBlog(blog, json.RootElement),
            _ =>
                throw new ArgumentException("Unsupported notification source."),
        };
    }

    internal static async Task<NotificationEntry> FetchBlogDetailAsync(
        DeveloperBlogSource blog, NotificationEntry entry,
        CancellationToken token)
    {
        if (entry.Id is "." or "..")
            throw new FormatException("Invalid blog slug.");
        var url = RequireHttps(blog.ApiUrl)
                      .GetLeftPart(UriPartial.Path)
                      .TrimEnd('/') +
                  "/" + Uri.EscapeDataString(entry.Id);
        using var json = await GetJsonAsync(RequireHttps(url), false, token)
                             .ConfigureAwait(false);
        var body = json.RootElement.GetProperty("markdown").GetString() ??
                   throw new FormatException("Missing blog text.");
        var title = OptionalText(json.RootElement, "title");
        return entry with { Title = string.IsNullOrWhiteSpace(title)
                                        ? entry.Title
                                        : title,
                            Body = body[..Math.Min(body.Length, 8000)] };
    }

    private static async Task<JsonDocument> GetJsonAsync(
        Uri url, bool allowArchive, CancellationToken token)
    {
        using var timeout =
            CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var requestToken = timeout.Token;
        for (var redirects = 0;; redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("Freetime-Core-Windows/1.0");
            using var response =
                await Client
                    .SendAsync(request,
                               HttpCompletionOption.ResponseHeadersRead,
                               requestToken)
                    .ConfigureAwait(false);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                if (redirects >= 5 ||
                    response.Headers.Location is not {} location ||
                    !Uri.TryCreate(url, location, out var target) ||
                    !IsHttps(target))
                    throw new FeedException(
                        "Notification redirect limit reached or redirect URL " +
                        "not allowed.");
                url = target;
                continue;
            }
            if (!response.IsSuccessStatusCode)
                throw new FeedException(
                    $"Notification endpoint returned HTTP {(int)response.StatusCode}.");
            if (response.Content.Headers.ContentLength > MaxBytes)
                throw new FeedException(
                    "Notification response exceeds the size limit.");
            await using var content =
                await response.Content.ReadAsStreamAsync(requestToken)
                    .ConfigureAwait(false);
            using var buffer = new MemoryStream();
            await CopyBoundedAsync(content, buffer, new byte[81920], MaxBytes,
                                   requestToken)
                .ConfigureAwait(false);
            buffer.Position = 0;
            if (allowArchive && buffer.Length >= 4 &&
                buffer.GetBuffer()[0] == 'P' && buffer.GetBuffer()[1] == 'K')
                return await ReadIndexArchiveAsync(buffer, requestToken)
                    .ConfigureAwait(false);
            return await JsonDocument
                .ParseAsync(buffer, cancellationToken: requestToken)
                .ConfigureAwait(false);
        }
    }

    private static async Task<int> CopyBoundedAsync(Stream input, Stream output,
                                                    byte[] buffer,
                                                    int remaining,
                                                    CancellationToken token)
    {
        int read;
        while (
            (read = await input
                        .ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length,
                                                               remaining + 1)),
                                   token)
                        .ConfigureAwait(false)) != 0)
        {
            if (read > remaining)
                throw new FeedException(
                    "Notification response or archive exceeds the size limit.");
            remaining -= read;
            await output.WriteAsync(buffer.AsMemory(0, read), token)
                .ConfigureAwait(false);
        }
        return remaining;
    }

    private static async Task<JsonDocument> ReadIndexArchiveAsync(
        Stream stream, CancellationToken token)
    {
        using var archive =
            new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        using var json = new MemoryStream();
        var buffer = new byte[81920];
        var remaining = MaxBytes;
        var found = false;
        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            var isIndex = entry.FullName == "index-v1.json";
            if (isIndex && found)
                throw new FeedException(
                    "Notification archive contains duplicate indexes.");
            if (entry.Length > remaining)
                throw new FeedException(
                    "Notification archive exceeds the size limit.");
            using var content = entry.Open();
            remaining =
                await CopyBoundedAsync(content, isIndex ? json : Stream.Null,
                                       buffer, remaining, token)
                    .ConfigureAwait(false);
            found |= isIndex;
        }
        if (!found)
            throw new FeedException(
                "Notification archive is missing index-v1.json.");
        json.Position = 0;
        return await JsonDocument.ParseAsync(json, cancellationToken: token)
            .ConfigureAwait(false);
    }

    private static NotificationEntry[] ParseGitHub(GitHubReleaseSource source,
                                                   JsonElement root)
    {
        var rows =
            root.EnumerateArray()
                .Where(row => !row.GetProperty("draft").GetBoolean() &&
                              (source.IncludePrereleases ||
                               !row.GetProperty("prerelease").GetBoolean()))
                .Select(row =>
                        {
                            var date = OptionalText(row, "published_at");
                            return (
                                Row: row,
                                Date: date is null
                                    ? (DateTimeOffset?)null
                                    : DateTimeOffset.Parse(
                                          date, CultureInfo.InvariantCulture));
                        })
                .ToArray();
        var ordered = rows.All(item => item.Date.HasValue)
                          ? rows.OrderByDescending(item => item.Date)
                          : rows.AsEnumerable();
        return ordered.Take(100)
            .Select(item =>
                    {
                        var row = item.Row;
                        var tag = RequiredText(row, "tag_name");
                        var title = OptionalText(row, "name");
                        return new NotificationEntry(
                            Number(row, "id").ToString(
                                CultureInfo.InvariantCulture),
                            string.IsNullOrWhiteSpace(title) ? tag : title,
                            OptionalText(row, "body") ?? "",
                            RequireHttps(RequiredText(row, "html_url")), tag);
                    })
            .ToArray();
    }

    private static NotificationEntry[] ParseFDroid(FDroidVersionSource source,
                                                   JsonElement root)
    {
        if (root.TryGetProperty("packageName", out var package) &&
            package.GetString() != source.PackageName)
            throw new FormatException("Package name does not match.");
        var versions = root.GetProperty("packages");
        if (versions.ValueKind == JsonValueKind.Object)
            versions = versions.GetProperty(source.PackageName);
        long? suggested = null;
        if (root.TryGetProperty("apps", out var apps))
        {
            foreach (var app in apps.EnumerateArray())
            {
                if (RequiredText(app, "packageName") != source.PackageName)
                    continue;
                suggested = SuggestedCode(app);
                break;
            }
        }
        suggested ??= SuggestedCode(root);
        JsonElement selected = default;
        long selectedCode = 0;
        foreach (var row in versions.EnumerateArray())
        {
            var code = PositiveCode(row, "versionCode");
            if (suggested is long wanted ? code == wanted && selectedCode == 0
                                         : code > selectedCode)
            {
                selected = row;
                selectedCode = code;
            }
        }
        if (selectedCode == 0)
        {
            if (suggested.HasValue)
                throw new FeedException(
                    "Notification index is missing its suggested version.");
            return [];
        }
        return [new NotificationEntry(
            source.PackageName + ":" +
                selectedCode.ToString(CultureInfo.InvariantCulture),
            source.PackageName, "",
            new Uri($"https://f-droid.org/packages/{source.PackageName}/"),
            RequiredText(selected, "versionName"), selectedCode)];
    }

    private static long? SuggestedCode(JsonElement row) =>
        row.TryGetProperty("suggestedVersionCode", out var code) &&
                code.ValueKind != JsonValueKind.Null
            ? PositiveCode(row, "suggestedVersionCode")
            : null;

    private static long PositiveCode(JsonElement row, string key)
    {
        var code = Number(row, key);
        return code > 0 ? code
                        : throw new FormatException(
                              "Expected a positive version code.");
    }

    private static NotificationEntry[] ParseBlog(DeveloperBlogSource source,
                                                 JsonElement root) =>
        root.GetProperty("posts")
            .EnumerateArray()
            .Select(
                row => (Row: row,
                        Categories: row.GetProperty("categories")
                            .EnumerateArray()
                            .Select(category => category.GetString() ??
                                                throw new FormatException(
                                                    "Invalid blog category."))
                            .ToArray(),
                        Date: Number(row, "releaseTimestamp")))
            .Where(item => (source.Categories ?? [])
                               .All(wanted => item.Categories.Contains(
                                        wanted,
                                        StringComparer.OrdinalIgnoreCase)))
            .OrderByDescending(item => item.Date)
            .Take(100)
            .Select(item =>
                    {
                        var slug = RequiredText(item.Row, "slug");
                        return new NotificationEntry(
                            slug, RequiredText(item.Row, "title"), "",
                            RequireHttps(
                                source.BlogUrl.TrimEnd('/') +
                                "/blog/?post=" + Uri.EscapeDataString(slug)));
                    })
            .ToArray();

    private static string? OptionalText(JsonElement row, string key) =>
        row.TryGetProperty(key, out var value) ? value.GetString() : null;

    private static string RequiredText(JsonElement row,
                                       string key) => OptionalText(row, key) is
    {
    }
    text && !string.IsNullOrWhiteSpace(text)
        ? text
        : throw new FormatException("Required notification field is missing.");

    private static long Number(JsonElement row, string key)
    {
        var value = row.GetProperty(key);
        return value.ValueKind == JsonValueKind.Number
                   ? value.GetInt64()
                   : long.Parse(value.GetString() ?? "",
                                NumberStyles.AllowLeadingSign,
                                CultureInfo.InvariantCulture);
    }

    internal static bool IsNewer(string candidate, string installed)
    {
        var left = VersionPattern.Match(candidate.Trim());
        var right = VersionPattern.Match(installed.Trim());
        if (!left.Success || !right.Success)
            return false;
        var a = left.Groups[1].Value.Split('.');
        var b = right.Groups[1].Value.Split('.');
        for (var i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            var order = CompareNumbers(i < a.Length ? a[i] : "0",
                                       i < b.Length ? b[i] : "0");
            if (order != 0)
                return order > 0;
        }
        if (!left.Groups[2].Success)
            return right.Groups[2].Success;
        if (!right.Groups[2].Success)
            return false;
        a = left.Groups[2].Value.Split('.');
        b = right.Groups[2].Value.Split('.');
        for (var i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            var aNumeric = a[i].All(char.IsAsciiDigit);
            var bNumeric = b[i].All(char.IsAsciiDigit);
            var order = aNumeric && bNumeric ? CompareNumbers(a[i], b[i])
                        : aNumeric != bNumeric
                            ? (aNumeric ? -1 : 1)
                            : string.CompareOrdinal(a[i], b[i]);
            if (order != 0)
                return order > 0;
        }
        return a.Length > b.Length;
    }

    private static int CompareNumbers(string a, string b)
    {
        a = a.TrimStart('0');
        b = b.TrimStart('0');
        return a.Length != b.Length ? a.Length.CompareTo(b.Length)
                                    : string.CompareOrdinal(a, b);
    }

    private sealed class FeedException(string message) : IOException
    (message)
    {
    }
}
