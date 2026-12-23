namespace AlfenHub.Infrastructure.Mqtt;

/// <summary>
/// Options for the MQTT output. Bound from the <c>MqttOptions</c> configuration section, which may
/// be absent: every member has a default. MQTT is the hub's default output, so it is ON by default
/// (unlike the shared MQTT contract in <c>docs/epics/</c>, whose keys it otherwise follows); all it
/// needs is a <see cref="Host"/>.
/// </summary>
internal sealed class MqttOptions
{
    /// <summary>Switch for the whole MQTT output. On by default.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Broker host. Without it there is nothing to connect to: the hub logs one warning and runs
    /// without MQTT (see <see cref="IsActive"/>).
    /// </summary>
    public string? Host { get; set; }

    /// <summary>
    /// Whether the MQTT output really runs: switched on and given a broker. This is what the rest of
    /// the hub (the fan-out of readings) sees as "enabled". Switched on without a broker, the
    /// dashboard shows the output as "not configured".
    /// </summary>
    public bool IsActive => Enabled && !string.IsNullOrWhiteSpace(Host);

    /// <summary>Broker port. Not set (or 0): 1883, or 8883 when <see cref="UseTls"/> is on.</summary>
    public int? Port { get; set; }

    public string? Username { get; set; }

    /// <summary>Never logged.</summary>
    public string? Password { get; set; }

    /// <summary>Encrypt the connection. The broker's certificate is always checked.</summary>
    public bool UseTls { get; set; }

    /// <summary>A private CA to trust (PEM or DER file), for brokers with a self-signed certificate.</summary>
    public string? CaCertificatePath { get; set; }

    /// <summary>Last resort: encrypts, but no longer proves who the broker is.</summary>
    public bool AllowUntrustedCertificates { get; set; }

    /// <summary>Must be unique on the broker. Not set: the topic prefix.</summary>
    public string? ClientId { get; set; }

    /// <summary>First part of every topic, and of the device id.</summary>
    public string TopicPrefix { get; set; } = DefaultTopicPrefix;

    /// <summary>Publish Home Assistant discovery.</summary>
    public bool DiscoveryEnabled { get; set; } = true;

    public string DiscoveryPrefix { get; set; } = DefaultDiscoveryPrefix;

    /// <summary>Never publish state more often than this.</summary>
    public TimeSpan MinPublishInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Publish state at least this often, also when nothing changed.</summary>
    public TimeSpan HeartbeatInterval { get; set; } = TimeSpan.FromMinutes(1);

    public const string DefaultTopicPrefix = "alfenhub";
    public const string DefaultDiscoveryPrefix = "homeassistant";
    public const int DefaultPort = 1883;
    public const int DefaultTlsPort = 8883;

    /// <summary>The port to connect to: an explicit port always wins, otherwise 1883 or (with TLS) 8883.</summary>
    public int EffectivePort => Port is > 0 ? Port.Value : UseTls ? DefaultTlsPort : DefaultPort;

    /// <summary>The topic prefix without surrounding slashes or whitespace; the default when empty.</summary>
    public string EffectiveTopicPrefix
    {
        get
        {
            var prefix = TopicPrefix?.Trim().Trim('/');
            return string.IsNullOrEmpty(prefix) ? DefaultTopicPrefix : prefix;
        }
    }

    public string EffectiveDiscoveryPrefix
    {
        get
        {
            var prefix = DiscoveryPrefix?.Trim().Trim('/');
            return string.IsNullOrEmpty(prefix) ? DefaultDiscoveryPrefix : prefix;
        }
    }

    public string EffectiveClientId => string.IsNullOrWhiteSpace(ClientId) ? EffectiveTopicPrefix : ClientId.Trim();
}
