namespace OvpnId.Localization;

internal static class UiText
{
    public static string Status(ConnectionStatus status) => status switch
    {
        ConnectionStatus.Connected => Strings.Connected,
        ConnectionStatus.Error => Strings.Error,
        ConnectionStatus.Disconnected => Strings.Disconnected,
        ConnectionStatus.Disconnecting => Strings.Disconnecting,
        ConnectionStatus.Connecting => Strings.Connecting,
        ConnectionStatus.Reconnecting => Strings.Reconnecting,
        ConnectionStatus.WaitingForKeePass => Strings.WaitingForKeePass,
        _ => status.ToString(),
    };
}
