namespace AlfenHub.Infrastructure.Mqtt;

/// <summary>
/// Whether the source (the charger) delivers data, as a pure function of when the last snapshot was
/// handed over. No event from the polling loop is needed: a failed poll simply hands over nothing.
/// <c>offline</c> from start-up until the first successful poll, and again once the last one is
/// more than <see cref="Timeout"/> ago.
/// </summary>
internal static class SourceAvailability
{
    /// <summary>Fixed by the shared contract: <c>P/D/availability</c> goes offline after 10 s without data.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    public static bool IsOnline(DateTimeOffset? lastSnapshotAt, DateTimeOffset now)
        => lastSnapshotAt is { } receivedAt && now - receivedAt <= Timeout;
}
