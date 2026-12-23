namespace AlfenHub.Infrastructure.Mqtt;

/// <summary>
/// The publish policy of the shared contract, as a pure function: publish when the JSON differs
/// from the last one sent, at most once per <c>MinPublishInterval</c>, and at least once per
/// <c>HeartbeatInterval</c>. Nothing is published to the state topic while the source is offline.
/// <para>
/// The caller passes the state without its volatile values (<see cref="ChargerStateJson.BuildStable"/>),
/// so a value that ticks every second does not count as a difference.
/// </para>
/// </summary>
internal static class StatePublishPolicy
{
    /// <param name="sourceOnline">Whether the charger currently delivers data.</param>
    /// <param name="json">The state as it would be published now.</param>
    /// <param name="lastPublishedJson">What was last sent on this connection; null when nothing yet.</param>
    /// <param name="lastPublishedAt">When that was; null when nothing yet.</param>
    public static bool ShouldPublish(
        bool sourceOnline,
        string json,
        string? lastPublishedJson,
        DateTimeOffset? lastPublishedAt,
        DateTimeOffset now,
        TimeSpan minPublishInterval,
        TimeSpan heartbeatInterval)
    {
        if (!sourceOnline)
        {
            return false;
        }

        if (lastPublishedAt is not { } publishedAt || lastPublishedJson is null)
        {
            return true;
        }

        var elapsed = now - publishedAt;

        if (elapsed < minPublishInterval)
        {
            return false;
        }

        return elapsed >= heartbeatInterval || !string.Equals(json, lastPublishedJson, StringComparison.Ordinal);
    }
}
