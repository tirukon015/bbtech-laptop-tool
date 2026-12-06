namespace BBTech.Api;

/// <summary>
/// The product identity of this server. The name is fixed (owner decision D15): always written exactly as
/// <see cref="Name"/>, with "bbtech" in lowercase. The public address is configuration, never code, so
/// development, staging and production can each use their own (setting <c>Hub:PublicBaseUrl</c>, or the
/// environment variable <c>Hub__PublicBaseUrl</c>; production value: see appsettings.Production.json).
/// </summary>
public static class InspectionHub
{
    public const string Name = "bbtech Inspection Hub";
    public const string Description =
        "Central management of bbtech inspection USBs, laptop inspection records, synchronisation, server backups, " +
        "analytics and ITMS delivery status. Separate from ITMS.";
}

public sealed class InspectionHubOptions
{
    /// <summary>The address people and USBs use to reach this hub, for example https://inspection.example.test. Empty = not set.</summary>
    public string PublicBaseUrl { get; set; } = "";

    /// <summary>Null when usable; otherwise the problem. HTTPS is required except for this machine.</summary>
    public string Problem()
    {
        if (string.IsNullOrWhiteSpace(PublicBaseUrl)) return null;
        if (!Uri.TryCreate(PublicBaseUrl, UriKind.Absolute, out var u) || u.AbsolutePath.Trim('/').Length > 0) return "Hub:PublicBaseUrl must be a bare address such as https://host.";
        if (u.Scheme != Uri.UriSchemeHttps && !u.IsLoopback) return "Hub:PublicBaseUrl must use HTTPS.";
        return null;
    }

    public string Host => Uri.TryCreate(PublicBaseUrl, UriKind.Absolute, out var u) ? u.Host : "";
}
