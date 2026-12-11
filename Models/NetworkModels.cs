using System.Collections.Generic;

namespace SmartGoldbergEmu.Models
{
    public sealed class LocalNetworkAdapterInfo
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string IPv4Address { get; set; } = string.Empty;
        public string SubnetMask { get; set; } = string.Empty;
        public int PrefixLength { get; set; }
        public string Cidr { get; set; } = string.Empty;
        public string BroadcastAddress { get; set; } = string.Empty;
        public bool IsZeroTier { get; set; }
        public bool IsVpnLike { get; set; }
        public string DisplayLabel { get; set; } = string.Empty;

        public override string ToString()
        {
            return !string.IsNullOrEmpty(DisplayLabel) ? DisplayLabel : Name;
        }
    }

    public sealed class FriendHubHealthResult
    {
        public bool Reachable { get; set; }
        public string HubName { get; set; } = string.Empty;
        public bool IsAdmin { get; set; }
        public string ClientIp { get; set; } = string.Empty;
        public string MemberName { get; set; } = string.Empty;
        public string ErrorMessage { get; set; } = string.Empty;
    }

    public sealed class RemoteModpackResult
    {
        public bool Succeeded { get; set; }
        public ulong AppId { get; set; }
        public string GameName { get; set; } = string.Empty;
        public string UpdatedAtUtc { get; set; } = string.Empty;
        public string Hash { get; set; } = string.Empty;
        public string ShareCode { get; set; } = string.Empty;
        public List<GameModEntry> Mods { get; set; } = new List<GameModEntry>();
        public string ErrorMessage { get; set; } = string.Empty;
    }

    public sealed class ModpackApplyResult
    {
        public bool Succeeded { get; set; }
        public int TotalModsInPack { get; set; }
        public int EnabledModsCount { get; set; }
        public int DownloadedCount { get; set; }
        public int AlreadyInstalledCount { get; set; }
        public bool ParadoxSynced { get; set; }
        public string SummaryMessage { get; set; } = string.Empty;
        public string ErrorMessage { get; set; } = string.Empty;
    }
}
