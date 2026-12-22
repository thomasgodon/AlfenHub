namespace AlfenHub.Infrastructure.Mqtt;

/// <summary>Reconnect back-off of the shared contract: 1, 2, 4, 8, 16, then 30 s for every further attempt.</summary>
internal static class MqttBackoff
{
    public static readonly TimeSpan Min = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan Max = TimeSpan.FromSeconds(30);

    /// <param name="failedAttempts">How many connects have failed in a row; 1 for the first failure.</param>
    public static TimeSpan Delay(int failedAttempts)
    {
        if (failedAttempts <= 1)
        {
            return Min;
        }

        // 2^5 = 32 s already exceeds the cap, so no need to shift any further (and no overflow).
        var seconds = failedAttempts > 6 ? Max.TotalSeconds : Math.Pow(2, failedAttempts - 1);
        return TimeSpan.FromSeconds(Math.Min(seconds, Max.TotalSeconds));
    }
}
