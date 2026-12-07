namespace Freetime.Games;

public sealed class LumaGames(IGamesBackend backend)
{
    private readonly IGamesBackend backend =
        backend ?? throw new ArgumentNullException(nameof(backend));

    public IGameServices ForGame(string gameId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        return backend.ForGame(gameId);
    }
}

/// <summary>Host-provided adapter. For the upstream v1 HTTP protocol, use
/// lower-camel-case JSON fields and encode signed 64-bit values as decimal
/// JSON strings.</summary>
public interface IGamesBackend
{
    /// <summary>Bind services to this exact game and the current authenticated
    /// player session. Invalidate that binding after logout; do not switch it
    /// to another player.</summary>
    IGameServices ForGame(string gameId);
}

/// <summary>IDs are scoped to the bound game. The backend derives player identity
/// from the authenticated session, never from a caller-supplied player ID.</summary>
public interface IGameServices
{
    Task<IReadOnlyList<Achievement>> AchievementsAsync(
        CancellationToken cancellationToken = default);

    Task<Achievement> UnlockAchievementAsync(
        string achievementId, CancellationToken cancellationToken = default);

    /// <summary>Return null only for an authorized read of an empty slot.</summary>
    Task<GameSave?> LoadSaveAsync(
        string slotId, CancellationToken cancellationToken = default);

    /// <summary>Null expects an empty slot. Reject stale revisions rather than
    /// overwriting newer saves.</summary>
    Task<GameSave> WriteSaveAsync(
        string slotId, string payload, string? expectedRevision,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CurrencyBalance>> CurrencyBalancesAsync(
        CancellationToken cancellationToken = default);

    /// <summary>Submit a server-defined action, not a client-supplied delta.
    /// Replaying the same key and action returns the original transaction.</summary>
    Task<CurrencyTransaction> TransactAsync(
        string actionId, string idempotencyKey,
        CancellationToken cancellationToken = default);

    Task RecordAnalyticsAsync(AnalyticsEvent analyticsEvent,
                              CancellationToken cancellationToken = default);

    Task<GamePage<GameNotification>> NotificationsAsync(
        string? cursor = null, CancellationToken cancellationToken = default);

    /// <summary>Mark a visible message read for this player, idempotently.</summary>
    Task MarkNotificationReadAsync(
        string notificationId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<LiveOpsEvent>> LiveOpsEventsAsync(
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PlayerLink>> PlayerLinksAsync(
        CancellationToken cancellationToken = default);

    /// <summary>The backend must verify control of the external account.</summary>
    Task<PlayerLink> LinkPlayerAsync(
        string provider, string proof,
        CancellationToken cancellationToken = default);

    Task UnlinkPlayerAsync(string provider,
                           CancellationToken cancellationToken = default);

    Task<LeaderboardScore> SubmitScoreAsync(
        string leaderboardId, long score,
        CancellationToken cancellationToken = default);

    Task<GamePage<LeaderboardScore>> LeaderboardAsync(
        string leaderboardId, string? cursor = null,
        CancellationToken cancellationToken = default);
}

public sealed record Achievement(string Id, bool Unlocked);
public sealed record GameSave(string SlotId, string Payload, string Revision);
public sealed record CurrencyBalance(string CurrencyId, long Units);
public sealed record CurrencyTransaction(string Id, string CurrencyId,
                                         long Delta, long Balance);

public sealed record
AnalyticsEvent(string Name, IReadOnlyDictionary<string, string> Properties)
{
    public AnalyticsEvent(string name)
        : this(
              name,
              System.Collections.ObjectModel.ReadOnlyDictionary<string, string>.Empty)
    {
    }
}

public sealed record GameNotification(string Id, string Title, string Body,
                                      bool Read);

public sealed record LiveOpsEvent(
    string Id, string Name, long StartsAtEpochMillis, long EndsAtEpochMillis,
    IReadOnlyDictionary<string, string> Properties)
{
    public LiveOpsEvent(string id, string name, long startsAtEpochMillis,
                        long endsAtEpochMillis)
        : this(
              id, name, startsAtEpochMillis, endsAtEpochMillis,
              System.Collections.ObjectModel.ReadOnlyDictionary<string, string>.Empty)
    {
    }
}

public sealed record PlayerLink(string Provider, string ExternalPlayerId);
public sealed record LeaderboardScore(string PlayerId, long Score, long? Rank);
public sealed record GamePage<T>(IReadOnlyList<T> Items, string? NextCursor);

// Names match the upstream wire codes; adapters should map unknown codes to UNKNOWN.
public enum GamesErrorCode
{
    UNKNOWN = 0,
    INVALID_REQUEST,
    UNAUTHENTICATED,
    FORBIDDEN,
    NOT_FOUND,
    SAVE_CONFLICT,
    IDEMPOTENCY_CONFLICT,
    ACTION_REJECTED,
    SCORE_REJECTED,
    RATE_LIMITED,
    UNAVAILABLE,
}

public sealed class GamesServiceException(GamesErrorCode code,
                                          long? retryAfterSeconds = null,
                                          Exception? innerException = null)
    : Exception
(code.ToString(), innerException)
{
    public GamesErrorCode Code { get; } = code;
    public long ? RetryAfterSeconds { get; } = retryAfterSeconds;
}
