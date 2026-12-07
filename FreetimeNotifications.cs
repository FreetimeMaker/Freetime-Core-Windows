using System.Text.Json;
using System.Text.Json.Serialization;

namespace Freetime.Notifications;

public enum NotificationCategory
{
    Updates,
    Changelogs,
    DeveloperMessages
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(GitHubReleaseSource), "github")]
[JsonDerivedType(typeof(FDroidVersionSource), "fdroid")]
[JsonDerivedType(typeof(DeveloperBlogSource), "blog")]
public abstract record NotificationSource
{
    [JsonIgnore]
    public abstract string Id { get; }
}

public sealed record GitHubReleaseSource(string Owner, string Repository,
                                         bool IncludePrereleases = false,
                                         string? SourceId = null)
    : NotificationSource
{
    public override string Id => SourceId ?? $"github:{Owner}/{Repository}";
}

public sealed record FDroidVersionSource(string PackageName,
                                         string? ApiUrl = null,
                                         string? SourceId = null)
    : NotificationSource
{
    public override string Id => SourceId ?? $"fdroid:{ApiUrl}:{PackageName}";
}

public sealed record DeveloperBlogSource(
    IReadOnlyList<string>? Categories = null,
    string ApiUrl = "https://api.free-time.me/v2/blog/posts",
    string BlogUrl = "https://blog.free-time.me", string? SourceId = null)
    : NotificationSource
{
    public override string Id =>
        SourceId ??
        $"developer-blog:{ApiUrl}:" +
            string.Join(",", (Categories ?? []).Order(StringComparer.Ordinal));
}

public sealed record NotificationConfiguration
{
    public IReadOnlyList<NotificationSource> Sources { get; init; } = [];
    public IReadOnlyList<NotificationCategory> EnabledCategories {
        get; init;
    } = Enum.GetValues<NotificationCategory>();
    public int CheckIntervalMinutes { get; init; } = 360;
    public bool NotifyOnFirstCheck { get; init; }
    public int MaxNotificationsPerCheck { get; init; } = 5;
}

public sealed record NotificationMessage(NotificationCategory Category,
                                         string SourceId, string EntryId,
                                         string Title, string Body, Uri? Url);

public sealed record NotificationCheckResult(
    int CheckedSources, int PostedNotifications,
    IReadOnlyDictionary<string, string> Failures, bool PermissionGranted);

/// <summary>Called from background threads. Return true only when delivery is accepted.</summary>
public interface INotificationDelivery
{
    bool HasPermission();
    bool TryPost(NotificationMessage message);
    Task RemoveCategoryAsync(NotificationCategory category);
}

/// <summary>In-process notification polling. Use one instance/process per private state directory.</summary>
public sealed class FreetimeNotifications : IAsyncDisposable
{
    private readonly string _statePath;
    private readonly string _installedVersionName;
    private readonly long? _installedVersionCode;
    private readonly INotificationDelivery _delivery;
    private readonly SemaphoreSlim _lifecycle = new(1);
    private readonly SemaphoreSlim _checks = new(1);
    private State? _state;
    private CancellationTokenSource? _session = new();
    private Task? _poll;
    private bool _disposed;

    public FreetimeNotifications(string storageDirectory,
                                 string installedVersionName,
                                 long? installedVersionCode = null,
                                 INotificationDelivery? delivery = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storageDirectory);
        ArgumentNullException.ThrowIfNull(installedVersionName);
        if (installedVersionCode < 0)
            throw new ArgumentOutOfRangeException(nameof(installedVersionCode));
        _statePath = Path.Combine(Path.GetFullPath(storageDirectory),
                                  "notifications.json");
        _installedVersionName = installedVersionName;
        _installedVersionCode = installedVersionCode;
        _delivery = delivery ?? new WindowsNotificationDelivery();
    }

    public bool HasPermission() => _delivery.HasPermission();

    public Task InitializeAsync(NotificationConfiguration configuration)
    {
        configuration = Snapshot(configuration);
        return ChangeSessionAsync(
            async state =>
                await SaveAsync(state with { Configuration = configuration })
                    .ConfigureAwait(false));
    }

    /// <summary>Loads saved configuration and starts an immediate check, if configured.</summary>
    public Task ResumeAsync() => ChangeSessionAsync(
        _ => Task.CompletedTask);

    /// <summary>Stops polling and clears configuration, retaining history and category overrides.</summary>
    public Task StopAsync() => ChangeSessionAsync(
        async state => await SaveAsync(state with { Configuration = null })
                           .ConfigureAwait(false));

    public async Task SetCategoryEnabledAsync(NotificationCategory category,
                                              bool enabled)
    {
        ValidateCategory(category);
        await ChangeSessionAsync(
            async state =>
            {
                var overrides = new Dictionary<NotificationCategory, bool>(
                    state.Overrides) { [category] = enabled };
                await SaveAsync(state with { Overrides = overrides })
                    .ConfigureAwait(false);
                if (!enabled)
                    await _delivery.RemoveCategoryAsync(category)
                        .ConfigureAwait(false);
            })
            .ConfigureAwait(false);
    }

    public async Task<bool> IsCategoryEnabledAsync(
        NotificationCategory category,
        CancellationToken cancellationToken = default)
    {
        ValidateCategory(category);
        await _checks.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return IsEnabled(await LoadAsync().ConfigureAwait(false), category);
        }
        finally
        {
            _checks.Release();
        }
    }

    public Task<NotificationCheckResult> CheckNowAsync(
        CancellationToken cancellationToken = default) =>
        CheckAsync(null, cancellationToken);

    /// <summary>Stops polling without clearing saved configuration or history.</summary>
    public async ValueTask DisposeAsync()
    {
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            await CancelPollAsync().ConfigureAwait(false);
            await _checks.WaitAsync().ConfigureAwait(false);
            try
            {
                DisposeSession();
                _disposed = true;
            }
            finally
            {
                _checks.Release();
            }
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    private async Task ChangeSessionAsync(Func<State, Task> change)
    {
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            await CancelPollAsync().ConfigureAwait(false);
            await _checks.WaitAsync().ConfigureAwait(false);
            try
            {
                DisposeSession();
                await change(await LoadAsync().ConfigureAwait(false))
                    .ConfigureAwait(false);
            }
            finally
            {
                _session = new CancellationTokenSource();
                if (_state?.Configuration is {} configuration)
                {
                    var token = _session.Token;
                    _poll = Task.Run(
                        () => PollAsync(configuration.CheckIntervalMinutes,
                                        token));
                }
                _checks.Release();
            }
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    private async Task CancelPollAsync()
    {
        _session?.Cancel();
        if (_poll is not null)
            await _poll.ConfigureAwait(false);
    }

    private void DisposeSession()
    {
        _poll = null;
        _session?.Dispose();
        _session = null;
    }

    private async Task PollAsync(int intervalMinutes, CancellationToken token)
    {
        try
        {
            while (true)
            {
                try
                {
                    var result =
                        await CheckAsync(token, token).ConfigureAwait(false);
                    if (result.Failures.Count > 0)
                        System.Diagnostics.Trace.TraceWarning(
                            "Notification polling: {0} source(s) reported " +
                                "failures.",
                            result.Failures.Count);
                }
                catch (OperationCanceledException)
                    when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception error)
                {
                    System.Diagnostics.Trace.TraceWarning(
                        "Notification polling failed ({0}).",
                        error.GetType().Name);
                }
                await Task.Delay(TimeSpan.FromMinutes(intervalMinutes), token)
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }

    private async Task<NotificationCheckResult> CheckAsync(
        CancellationToken? pollToken, CancellationToken cancellationToken)
    {
        await _checks.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                pollToken ?? _session?.Token ?? CancellationToken.None);
            var token = linked.Token;
            token.ThrowIfCancellationRequested();
            var state = await LoadAsync().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var failures =
                new Dictionary<string, string>(StringComparer.Ordinal);
            int checkedSources = 0, posted = 0;
            if (state.Configuration is not {} configuration)
                return new(0, 0, failures, HasPermission());

            foreach (var source in configuration.Sources)
            {
                token.ThrowIfCancellationRequested();
                var categories =
                    CategoriesFor(source)
                        .Where(category => IsEnabled(state, category))
                        .ToArray();
                if (categories.Length == 0)
                    continue;
                var sourceId = source.Id;
                NotificationEntry[] entries;
                try
                {
                    entries = (await NotificationFeeds.FetchAsync(source, token)
                                   .ConfigureAwait(false))
                                  .DistinctBy(entry => entry.Id,
                                              StringComparer.Ordinal)
                                  .ToArray();
                }
                catch (Exception error)
                    when (NotificationFeeds.IsFeedFailure(error, token))
                {
                    failures[sourceId] =
                        NotificationFeeds.FailureMessage(error);
                    continue;
                }
                checkedSources++;
                foreach (var category in categories)
                {
                    token.ThrowIfCancellationRequested();
                    var key = $"{sourceId.Length}:{sourceId}:{category}";
                    var hasHistory =
                        _state!.Seen.TryGetValue(key, out var previous);
                    var seen = new HashSet<string>(previous ?? [],
                                                   StringComparer.Ordinal);
                    var pending = new List<NotificationEntry>();
                    foreach (var entry in entries)
                    {
                        if (seen.Contains(entry.Id))
                            continue;
                        if ((!hasHistory &&
                             !configuration.NotifyOnFirstCheck) ||
                            !Eligible(category, entry))
                            seen.Add(entry.Id);
                        else
                            pending.Add(entry);
                    }
                    await SaveSeenAsync(key, entries, seen)
                        .ConfigureAwait(false);
                    foreach (var entry in pending)
                    {
                        token.ThrowIfCancellationRequested();
                        if (posted >= configuration.MaxNotificationsPerCheck ||
                            !HasPermission())
                            break;
                        var message = entry;
                        if (source is DeveloperBlogSource blog)
                        {
                            try
                            {
                                message = await NotificationFeeds
                                              .FetchBlogDetailAsync(blog, entry,
                                                                    token)
                                              .ConfigureAwait(false);
                            }
                            catch (Exception error) when (
                                NotificationFeeds.IsFeedFailure(error, token))
                            {
                                failures[sourceId] =
                                    "Full blog text unavailable; using the " +
                                    "post headline instead.";
                                message = entry with {
                                    Body = "Open the post to read the " +
                                           "developer's message."
                                };
                            }
                        }
                        token.ThrowIfCancellationRequested();
                        var title = category == NotificationCategory.Changelogs
                                        ? $"Changelog: {message.Title}"
                                        : message.Title;
                        var body =
                            category == NotificationCategory.Updates
                                ? $"Version {message.VersionName} is available."
                                : message.Body;
                        if (!_delivery.TryPost(new(category, sourceId,
                                                   message.Id, title, body,
                                                   message.Url)))
                            break;
                        posted++;
                        seen.Add(entry.Id);
                        // Acknowledge accepted delivery even if cancellation arrives during the handoff.
                        await SaveSeenAsync(key, entries, seen)
                            .ConfigureAwait(false);
                    }
                }
            }
            token.ThrowIfCancellationRequested();
            return new(checkedSources, posted, failures, HasPermission());
        }
        finally
        {
            _checks.Release();
        }
    }

    private bool Eligible(NotificationCategory category,
                          NotificationEntry entry) => category switch {
        NotificationCategory.DeveloperMessages => true,
        NotificationCategory.Changelogs when
            string.IsNullOrWhiteSpace(entry.Body) => false,
        _ => entry.VersionCode is long code
                 ? _installedVersionCode is long installed && code > installed
                 : entry.VersionName is {} version &&
                       NotificationFeeds.IsNewer(version,
                                                 _installedVersionName),
    };

    private async Task SaveSeenAsync(string key, NotificationEntry[] entries,
                                     HashSet<string> seen)
    {
        var state = _state!;
        var ids = entries.Select(entry => entry.Id)
                      .Where(seen.Contains)
                      .Concat(seen)
                      .Distinct(StringComparer.Ordinal)
                      .Take(500)
                      .ToArray();
        if (state.Seen.TryGetValue(key, out var old) && ids.SequenceEqual(old))
            return;
        var history = new Dictionary<string, string[]>(
            state.Seen, StringComparer.Ordinal) { [key] = ids };
        await SaveAsync(state with { Seen = history }).ConfigureAwait(false);
    }

    private async Task<State> LoadAsync()
    {
        if (_state is not null)
            return _state;
        try
        {
            await using var file = File.OpenRead(_statePath);
            var state =
                await JsonSerializer.DeserializeAsync<State>(file)
                    .ConfigureAwait(false) ??
                throw new InvalidDataException("Notification state is empty.");
            return _state = state with { Configuration =
                                             state.Configuration is {} config
                                                 ? Snapshot(config)
                                                 : null };
        }
        catch (FileNotFoundException)
        {
            return _state = new();
        }
        catch (DirectoryNotFoundException)
        {
            return _state = new();
        }
    }

    private async Task SaveAsync(State state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
        var temp = _statePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var file = new FileStream(
                             temp, FileMode.CreateNew, FileAccess.Write,
                             FileShare.None, 4096, FileOptions.Asynchronous))
                await JsonSerializer.SerializeAsync(file, state)
                    .ConfigureAwait(false);
            if (File.Exists(_statePath))
                File.Replace(temp, _statePath, null);
            else
                File.Move(temp, _statePath);
            _state = state;
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private static NotificationConfiguration Snapshot(
        NotificationConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (configuration.CheckIntervalMinutes is < 15 or > 71_582 ||
            configuration.MaxNotificationsPerCheck is < 1 or > 50 ||
            configuration.Sources.Count > 50)
            throw new ArgumentException("Invalid notification interval, " +
                                            "delivery limit, or source count.",
                                        nameof(configuration));
        var sources =
            configuration.Sources
                .Select(source =>
                            source is DeveloperBlogSource blog &&
                                    blog.Categories is not null
                                ? blog with { Categories =
                                                  blog.Categories.ToArray() }
                                : source)
                .ToArray();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            NotificationFeeds.ValidateSource(source);
            if (string.IsNullOrWhiteSpace(source.Id) ||
                source.Id.Length > 1024 || !ids.Add(source.Id))
                throw new ArgumentException(
                    "Notification source IDs must be nonblank, unique, and " +
                        "at most 1024 characters.",
                    nameof(configuration));
        }
        var categories = configuration.EnabledCategories.Distinct().ToArray();
        foreach (var category in categories)
            ValidateCategory(category);
        return configuration with { Sources = sources,
                                    EnabledCategories = categories };
    }

    private static void ValidateCategory(NotificationCategory category)
    {
        if (!Enum.IsDefined(category))
            throw new ArgumentOutOfRangeException(nameof(category));
    }

    private static bool IsEnabled(State state, NotificationCategory category) =>
        state.Overrides.TryGetValue(category, out var enabled)
            ? enabled
            : state.Configuration?.EnabledCategories.Contains(category) ?? true;

    private static NotificationCategory[] CategoriesFor(
        NotificationSource source) => source switch {
        GitHubReleaseSource => [NotificationCategory.Updates,
                                NotificationCategory.Changelogs],
        DeveloperBlogSource => [NotificationCategory.DeveloperMessages],
        _ => [NotificationCategory.Updates],
    };

    private sealed record State
    {
        public State()
        {
        }
        public NotificationConfiguration ? Configuration { get; init; }
        public Dictionary<NotificationCategory, bool> Overrides {
            get; init;
        } = new();
        public Dictionary<string, string[]> Seen {
            get; init;
        } = new(StringComparer.Ordinal);
    }
}
