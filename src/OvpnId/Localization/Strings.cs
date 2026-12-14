#nullable enable
namespace OvpnId.Localization;

using System.Globalization;
using System.Resources;

public static class Strings
{
    private static readonly ResourceManager ResourceManager = new("OvpnId.Localization.Strings", typeof(Strings).Assembly);

    public static CultureInfo? Culture { get; set; }

    private static CultureInfo? resourceCulture => Culture;

    public static string Connect => ResourceManager.GetString("Connect", resourceCulture)!;
    public static string Cancel => ResourceManager.GetString("Cancel", resourceCulture)!;
    public static string Disconnect => ResourceManager.GetString("Disconnect", resourceCulture)!;
    public static string Exit => ResourceManager.GetString("Exit", resourceCulture)!;
    public static string Hide => ResourceManager.GetString("Hide", resourceCulture)!;
    public static string Menu => ResourceManager.GetString("Menu", resourceCulture)!;
    public static string ExitVerb => ResourceManager.GetString("ExitVerb", resourceCulture)!;
    public static string Open => ResourceManager.GetString("Open", resourceCulture)!;
    public static string OpenVpnProfile => ResourceManager.GetString("OpenVpnProfile", resourceCulture)!;
    public static string KeePassEntry => ResourceManager.GetString("KeePassEntry", resourceCulture)!;
    public static string Status => ResourceManager.GetString("Status", resourceCulture)!;
    public static string Journal => ResourceManager.GetString("Journal", resourceCulture)!;
    public static string Copy => ResourceManager.GetString("Copy", resourceCulture)!;
    public static string SelectAll => ResourceManager.GetString("SelectAll", resourceCulture)!;
    public static string ExitConfirm => ResourceManager.GetString("ExitConfirm", resourceCulture)!;
    public static string Connected => ResourceManager.GetString("Connected", resourceCulture)!;
    public static string Disconnected => ResourceManager.GetString("Disconnected", resourceCulture)!;
    public static string Error => ResourceManager.GetString("Error", resourceCulture)!;
    public static string Connecting => ResourceManager.GetString("Connecting", resourceCulture)!;
    public static string Disconnecting => ResourceManager.GetString("Disconnecting", resourceCulture)!;
    public static string Reconnecting => ResourceManager.GetString("Reconnecting", resourceCulture)!;
    public static string WaitingForKeePass => ResourceManager.GetString("WaitingForKeePass", resourceCulture)!;
    public static string TrayTooltip => ResourceManager.GetString("TrayTooltip", resourceCulture)!;
    public static string MissingKeePassPath => ResourceManager.GetString("MissingKeePassPath", resourceCulture)!;
    public static string MissingProfilePath => ResourceManager.GetString("MissingProfilePath", resourceCulture)!;
    public static string OpenVpnNotFound => ResourceManager.GetString("OpenVpnNotFound", resourceCulture)!;
    public static string OpenVpnExitedEarly => ResourceManager.GetString("OpenVpnExitedEarly", resourceCulture)!;
    public static string OpenVpnManagementTimeout => ResourceManager.GetString("OpenVpnManagementTimeout", resourceCulture)!;
    public static string OpenVpnStillRunning => ResourceManager.GetString("OpenVpnStillRunning", resourceCulture)!;
    public static string PasswordPromptRepeated => ResourceManager.GetString("PasswordPromptRepeated", resourceCulture)!;
    public static string InteractiveServiceNotRunning => ResourceManager.GetString("InteractiveServiceNotRunning", resourceCulture)!;
    public static string ServiceNoResponse => ResourceManager.GetString("ServiceNoResponse", resourceCulture)!;
    public static string ServiceBadResponse => ResourceManager.GetString("ServiceBadResponse", resourceCulture)!;
    public static string ServiceRejected => ResourceManager.GetString("ServiceRejected", resourceCulture)!;
    public static string SettingsMissing => ResourceManager.GetString("SettingsMissing", resourceCulture)!;
    public static string SettingsEmpty => ResourceManager.GetString("SettingsEmpty", resourceCulture)!;
    public static string SettingsEmptyConnection => ResourceManager.GetString("SettingsEmptyConnection", resourceCulture)!;
    public static string SettingsMissingProfile => ResourceManager.GetString("SettingsMissingProfile", resourceCulture)!;
    public static string SettingsMissingKeePassPath => ResourceManager.GetString("SettingsMissingKeePassPath", resourceCulture)!;
    public static string SettingsDuplicateProfile => ResourceManager.GetString("SettingsDuplicateProfile", resourceCulture)!;
    public static string KeePassNoTotp => ResourceManager.GetString("KeePassNoTotp", resourceCulture)!;
    public static string KeePassNoPassword => ResourceManager.GetString("KeePassNoPassword", resourceCulture)!;
    public static string KeePassPathMissing => ResourceManager.GetString("KeePassPathMissing", resourceCulture)!;
    public static string KeePassReadFailed => ResourceManager.GetString("KeePassReadFailed", resourceCulture)!;
    public static string KeePassNotFound => ResourceManager.GetString("KeePassNotFound", resourceCulture)!;
    public static string KeePassNoUuid => ResourceManager.GetString("KeePassNoUuid", resourceCulture)!;
    public static string KeePassDecryptFailed => ResourceManager.GetString("KeePassDecryptFailed", resourceCulture)!;
    public static string KeePassChannelClosed => ResourceManager.GetString("KeePassChannelClosed", resourceCulture)!;
    public static string KeePassTimeout => ResourceManager.GetString("KeePassTimeout", resourceCulture)!;
    public static string KeePassDenied => ResourceManager.GetString("KeePassDenied", resourceCulture)!;
    public static string KeePassLocked => ResourceManager.GetString("KeePassLocked", resourceCulture)!;
    public static string KeePassChannelMissing => ResourceManager.GetString("KeePassChannelMissing", resourceCulture)!;
}