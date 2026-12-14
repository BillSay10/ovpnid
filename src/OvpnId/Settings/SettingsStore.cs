using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using OvpnId.Localization;

namespace OvpnId.Settings;

public static class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static string SettingsPath => Path.Combine(AppContext.BaseDirectory, "appsettings.json");

    public static AppSettings Load()
    {
        if (!File.Exists(SettingsPath))
            throw new InvalidOperationException(Strings.SettingsMissing);

        var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath), JsonOptions)
            ?? throw new InvalidOperationException(Strings.SettingsEmpty);

        settings.Connections ??= [];

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var connection in settings.Connections)
        {
            if (connection is null)
                throw new InvalidOperationException(Strings.SettingsEmptyConnection);

            connection.Profile = connection.Profile.Trim();
            connection.KeePassEntryPath = connection.KeePassEntryPath.Trim();

            if (connection.Profile.Length == 0)
                throw new InvalidOperationException(Strings.SettingsMissingProfile);

            if (connection.KeePassEntryPath.Length == 0)
                throw new InvalidOperationException(Strings.SettingsMissingKeePassPath);

            if (!seen.Add(connection.Profile))
                throw new InvalidOperationException(string.Format(Strings.SettingsDuplicateProfile, connection.Profile));
        }

        return settings;
    }

    public static List<VpnConnection> LoadProfiles()
    {
        var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var connection in Load().Connections)
            paths[connection.Profile] = connection.KeePassEntryPath;

        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "OpenVPN",
            "config");
        if (!Directory.Exists(dir))
            return [];

        var profiles = new List<VpnConnection>();
        foreach (var file in Directory.EnumerateFiles(dir, "*.ovpn", SearchOption.AllDirectories))
        {
            var name = Path.GetFileName(file);
            profiles.Add(new VpnConnection
            {
                Profile = name,
                ConfigPath = file,
                KeePassEntryPath = paths.TryGetValue(name, out var path) ? path : ""
            });
        }

        profiles.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Profile, b.Profile));
        return profiles;
    }
}
