namespace RemoteAdmin.Server;

/// <summary>UI preferences applied when controls are created (set at startup from server.json).</summary>
internal static class UiSettings
{
    public static TabAlignment TabAlignment { get; set; } = TabAlignment.Top;
}
