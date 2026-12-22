using System.Reflection;

namespace AlfenHub.Infrastructure.Mqtt;

/// <summary>
/// What the hub says about itself in discovery (the <c>o</c> / origin block).
/// <see cref="Version"/> is the release version the build stamped into the assembly
/// (<c>dotnet publish -p:Version=…</c>, see the Dockerfile); a local build reports <c>1.0.0</c>.
/// </summary>
internal sealed record HubInfo(string Name, string Version, string Url)
{
    public const string HubName = "AlfenHub";
    public const string RepositoryUrl = "https://github.com/thomasgodon/AlfenHub";

    public static HubInfo Current { get; } = new(HubName, ReadVersion(typeof(HubInfo).Assembly), RepositoryUrl);

    /// <summary>The informational version without its <c>+&lt;commit&gt;</c> build metadata.</summary>
    internal static string ReadVersion(Assembly assembly)
    {
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return CleanVersion(informational) ?? assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    }

    internal static string? CleanVersion(string? informationalVersion)
    {
        if (string.IsNullOrWhiteSpace(informationalVersion))
        {
            return null;
        }

        var metadata = informationalVersion.IndexOf('+');
        var version = metadata < 0 ? informationalVersion : informationalVersion[..metadata];
        return string.IsNullOrWhiteSpace(version) ? null : version.Trim();
    }
}
