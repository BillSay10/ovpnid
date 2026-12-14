using System.Collections.Generic;

namespace OvpnId.Settings;

public sealed class AppSettings
{
    public bool JournalExpanded { get; set; }

    public List<VpnConnection> Connections { get; set; } = [];
}

public sealed class VpnConnection
{
    public string Profile { get; set; } = "";
    public string ConfigPath { get; set; } = "";
    public string KeePassEntryPath { get; set; } = "";
}
