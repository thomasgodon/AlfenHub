using AlfenHub.Application;

namespace AlfenHub.Infrastructure.Mqtt;

/// <summary>
/// What the hub says about itself in discovery (the <c>o</c> / origin block).
/// <see cref="Version"/> is <see cref="HubVersion.Current"/>: the release version the build stamped
/// into the assembly.
/// </summary>
internal sealed record HubInfo(string Name, string Version, string Url)
{
    public const string HubName = "AlfenHub";
    public const string RepositoryUrl = "https://github.com/thomasgodon/AlfenHub";

    public static HubInfo Current { get; } = new(HubName, HubVersion.Current, RepositoryUrl);
}
