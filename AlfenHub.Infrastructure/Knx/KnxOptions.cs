namespace AlfenHub.Infrastructure.Knx;

/// <summary>
/// Options for the KNX building-bus adapter. Bound from the <c>KnxOptions</c> configuration section.
/// An empty group address means the capability is skipped. The whole section may be absent: the
/// dictionaries default to empty, so the hub starts without it.
/// <para>
/// Every value must bind from an empty string, because the baked <c>appsettings.json</c> lists the
/// keys with empty values. A type that cannot be parsed from <c>""</c> would throw the first time
/// the options are read - on every poll, for every output.
/// </para>
/// </summary>
internal sealed class KnxOptions
{
    public bool Enabled { get; set; } = false;
    public string Host { get; set; } = default!;
    public int Port { get; set; } = 3671;
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The individual address for the hub on the bus, for example <c>1.0.110</c>. Accepted for
    /// existing configurations; the tunnelling connection does not use it (the KNX/IP interface
    /// assigns the address). Kept as text on purpose: see the remark on the class.
    /// </summary>
    public string? IndividualAddress { get; set; }

    public Dictionary<string, string> ReadGroupAddresses { get; set; } = [];
    public Dictionary<string, string> WriteGroupAddresses { get; set; } = [];
}
