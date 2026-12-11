using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using SmartGoldbergEmu.Abstractions;
using SmartGoldbergEmu.Models;

namespace SmartGoldbergEmu.Services
{
    public sealed class NetworkAdapterService
    {
        private static readonly string[] VpnLikeKeywords =
        {
            "tailscale",
            "wireguard",
            "hamachi",
            "radmin",
            "openvpn",
            "tap",
            "tun"
        };

        private readonly ILogService _logService;
        private readonly Func<IReadOnlyList<LocalNetworkAdapterInfo>> _adapterProvider;

        public NetworkAdapterService(ILogService logService = null)
            : this(logService, null)
        {
        }

        internal NetworkAdapterService(
            ILogService logService,
            Func<IReadOnlyList<LocalNetworkAdapterInfo>> adapterProvider)
        {
            _logService = logService;
            _adapterProvider = adapterProvider;
        }

        public IReadOnlyList<LocalNetworkAdapterInfo> GetAvailableIpv4Adapters()
        {
            if (_adapterProvider != null)
            {
                IReadOnlyList<LocalNetworkAdapterInfo> provided = _adapterProvider();
                return SortAdapters(provided ?? Array.Empty<LocalNetworkAdapterInfo>());
            }

            var adapters = new List<LocalNetworkAdapterInfo>();
            NetworkInterface[] interfaces;
            try
            {
                interfaces = NetworkInterface.GetAllNetworkInterfaces();
            }
            catch (Exception ex)
            {
                _logService?.LogDebug("NetworkAdapterService: failed to enumerate interfaces: " + ex.Message);
                return adapters.AsReadOnly();
            }

            if (interfaces == null)
                return adapters.AsReadOnly();

            for (int i = 0; i < interfaces.Length; i++)
            {
                NetworkInterface nic = interfaces[i];
                if (nic == null)
                    continue;
                if (nic.OperationalStatus != OperationalStatus.Up)
                    continue;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;

                IPInterfaceProperties ipProps;
                UnicastIPAddressInformationCollection unicastAddresses;
                try
                {
                    ipProps = nic.GetIPProperties();
                    unicastAddresses = ipProps != null ? ipProps.UnicastAddresses : null;
                }
                catch (Exception ex)
                {
                    _logService?.LogDebug("NetworkAdapterService: skipping adapter '" + nic.Name + "': " + ex.Message);
                    continue;
                }

                if (unicastAddresses == null || unicastAddresses.Count == 0)
                    continue;

                string id = nic.Id ?? string.Empty;
                string name = nic.Name ?? string.Empty;
                string description = nic.Description ?? string.Empty;

                for (int j = 0; j < unicastAddresses.Count; j++)
                {
                    UnicastIPAddressInformation unicast = unicastAddresses[j];
                    if (unicast == null || unicast.Address == null)
                        continue;
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork)
                        continue;
                    if (IPAddress.IsLoopback(unicast.Address))
                        continue;

                    IPAddress mask = unicast.IPv4Mask;
                    IPAddress broadcast;
                    int prefixLength;
                    if (!TryComputeDirectedBroadcast(unicast.Address, mask, out broadcast, out prefixLength))
                        continue;
                    if (IPAddress.IsLoopback(broadcast))
                        continue;

                    adapters.Add(CreateAdapterInfo(id, name, description, unicast.Address, mask, prefixLength, broadcast));
                }
            }

            return SortAdapters(adapters);
        }

        public IReadOnlyList<IPAddress> ResolveBroadcastAddresses(
            IEnumerable<string> selectedAdapterKeys,
            IEnumerable<string> extraBroadcastIps,
            bool includeGlobalBroadcast = true)
        {
            IReadOnlyList<LocalNetworkAdapterInfo> adapters = GetAvailableIpv4Adapters();
            return ResolveBroadcastAddresses(adapters, selectedAdapterKeys, extraBroadcastIps, includeGlobalBroadcast);
        }

        public IReadOnlyList<string> GetConfiguredBroadcastIpStrings(ApplicationSettings settings)
        {
            if (settings == null)
                return Array.Empty<string>();

            IReadOnlyList<IPAddress> addresses = ResolveBroadcastAddresses(
                settings.LanSelectedNetworks,
                settings.LanExtraBroadcastIps,
                includeGlobalBroadcast: false);

            var result = new List<string>(addresses.Count);
            for (int i = 0; i < addresses.Count; i++)
            {
                IPAddress addr = addresses[i];
                if (addr == null || IPAddress.Broadcast.Equals(addr))
                    continue;

                result.Add(addr.ToString());
            }

            return result.AsReadOnly();
        }

        public static bool TryComputeDirectedBroadcast(
            IPAddress ip,
            IPAddress mask,
            out IPAddress broadcast,
            out int prefixLength)
        {
            broadcast = null;
            prefixLength = 0;

            if (ip == null || mask == null)
                return false;
            if (ip.AddressFamily != AddressFamily.InterNetwork || mask.AddressFamily != AddressFamily.InterNetwork)
                return false;

            byte[] ipBytes = ip.GetAddressBytes();
            byte[] maskBytes = mask.GetAddressBytes();
            if (ipBytes.Length != 4 || maskBytes.Length != 4)
                return false;

            uint maskVal = ((uint)maskBytes[0] << 24)
                | ((uint)maskBytes[1] << 16)
                | ((uint)maskBytes[2] << 8)
                | maskBytes[3];

            if (maskVal == 0u)
                return false;

            // Subnet masks must consist of contiguous 1-bits followed by 0-bits.
            uint inverted = ~maskVal;
            if ((inverted & (inverted + 1u)) != 0u)
                return false;

            int prefix = 0;
            uint remaining = maskVal;
            while ((remaining & 0x80000000u) != 0u)
            {
                prefix++;
                remaining <<= 1;
            }

            byte[] broadcastBytes = new byte[4];
            for (int i = 0; i < 4; i++)
                broadcastBytes[i] = (byte)(ipBytes[i] | ~maskBytes[i]);

            broadcast = new IPAddress(broadcastBytes);
            prefixLength = prefix;
            return true;
        }

        internal static LocalNetworkAdapterInfo CreateAdapterInfo(
            string id,
            string name,
            string description,
            IPAddress ipv4Address,
            IPAddress subnetMask,
            int prefixLength,
            IPAddress broadcastAddress)
        {
            string safeId = id ?? string.Empty;
            string safeName = string.IsNullOrWhiteSpace(name) ? safeId : name.Trim();
            string safeDesc = description != null ? description.Trim() : string.Empty;
            string ipStr = ipv4Address.ToString();
            string maskStr = subnetMask.ToString();
            string cidr = ipStr + "/" + prefixLength.ToString(CultureInfo.InvariantCulture);
            string broadcastStr = broadcastAddress.ToString();

            bool isZeroTier = ContainsKeyword(safeName, "zerotier") || ContainsKeyword(safeDesc, "zerotier");
            bool isVpnLike = isZeroTier || MatchesAnyVpnKeyword(safeName, safeDesc);

            string displayLabel = BuildDisplayLabel(safeName, cidr, broadcastStr, isZeroTier, isVpnLike);

            return new LocalNetworkAdapterInfo
            {
                Id = safeId,
                Name = safeName,
                Description = safeDesc,
                IPv4Address = ipStr,
                SubnetMask = maskStr,
                PrefixLength = prefixLength,
                Cidr = cidr,
                BroadcastAddress = broadcastStr,
                IsZeroTier = isZeroTier,
                IsVpnLike = isVpnLike,
                DisplayLabel = displayLabel
            };
        }

        internal static IReadOnlyList<IPAddress> ResolveBroadcastAddresses(
            IReadOnlyList<LocalNetworkAdapterInfo> adapters,
            IEnumerable<string> selectedAdapterKeys,
            IEnumerable<string> extraBroadcastIps,
            bool includeGlobalBroadcast = true)
        {
            var targets = new List<IPAddress>();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            if (includeGlobalBroadcast)
                TryAddUniqueTarget(IPAddress.Broadcast, includeGlobalBroadcast, targets, seen);

            if (adapters != null && selectedAdapterKeys != null)
            {
                var keySet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string rawKey in selectedAdapterKeys)
                {
                    if (!string.IsNullOrWhiteSpace(rawKey))
                        keySet.Add(rawKey.Trim());
                }

                if (keySet.Count > 0)
                {
                    for (int i = 0; i < adapters.Count; i++)
                    {
                        LocalNetworkAdapterInfo adapter = adapters[i];
                        if (adapter == null)
                            continue;

                        bool matched = (!string.IsNullOrWhiteSpace(adapter.Id) && keySet.Contains(adapter.Id.Trim()))
                            || (!string.IsNullOrWhiteSpace(adapter.Name) && keySet.Contains(adapter.Name.Trim()));
                        if (!matched)
                            continue;

                        IPAddress broadcast;
                        if (TryParseStrictIpv4(adapter.BroadcastAddress, out broadcast))
                            TryAddUniqueTarget(broadcast, includeGlobalBroadcast, targets, seen);
                    }
                }
            }

            if (extraBroadcastIps != null)
            {
                foreach (string rawIp in extraBroadcastIps)
                {
                    IPAddress parsed;
                    if (TryParseStrictIpv4(rawIp, out parsed))
                        TryAddUniqueTarget(parsed, includeGlobalBroadcast, targets, seen);
                }
            }

            return targets.AsReadOnly();
        }

        internal static IReadOnlyList<LocalNetworkAdapterInfo> SortAdapters(IEnumerable<LocalNetworkAdapterInfo> adapters)
        {
            var list = new List<LocalNetworkAdapterInfo>();
            if (adapters != null)
            {
                foreach (LocalNetworkAdapterInfo adapter in adapters)
                {
                    if (adapter != null)
                        list.Add(adapter);
                }
            }

            list.Sort(CompareAdapters);
            return list.AsReadOnly();
        }

        private static int CompareAdapters(LocalNetworkAdapterInfo a, LocalNetworkAdapterInfo b)
        {
            int tierA = GetSortTier(a);
            int tierB = GetSortTier(b);
            int tierCmp = tierA.CompareTo(tierB);
            if (tierCmp != 0)
                return tierCmp;

            int nameCmp = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            if (nameCmp != 0)
                return nameCmp;

            return string.Compare(a.IPv4Address, b.IPv4Address, StringComparison.OrdinalIgnoreCase);
        }

        private static int GetSortTier(LocalNetworkAdapterInfo adapter)
        {
            if (adapter.IsZeroTier)
                return 0;
            if (adapter.IsVpnLike)
                return 1;
            return 2;
        }

        private static string BuildDisplayLabel(
            string name,
            string cidr,
            string broadcast,
            bool isZeroTier,
            bool isVpnLike)
        {
            string prefix = isZeroTier
                ? "[ZeroTier] "
                : (isVpnLike ? "[VPN] " : string.Empty);

            return string.Format(
                CultureInfo.InvariantCulture,
                "{0}{1} \u2014 {2} (Broadcast: {3})",
                prefix,
                name,
                cidr,
                broadcast);
        }

        private static bool MatchesAnyVpnKeyword(string name, string description)
        {
            for (int i = 0; i < VpnLikeKeywords.Length; i++)
            {
                string keyword = VpnLikeKeywords[i];
                if (ContainsKeyword(name, keyword) || ContainsKeyword(description, keyword))
                    return true;
            }

            return false;
        }

        private static bool ContainsKeyword(string text, string keyword)
        {
            return !string.IsNullOrEmpty(text)
                && text.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static void TryAddUniqueTarget(
            IPAddress address,
            bool allowGlobalBroadcast,
            List<IPAddress> targets,
            HashSet<string> seen)
        {
            if (address == null || address.AddressFamily != AddressFamily.InterNetwork)
                return;
            if (IPAddress.IsLoopback(address) || IPAddress.Any.Equals(address))
                return;
            if (!allowGlobalBroadcast && IPAddress.Broadcast.Equals(address))
                return;

            string key = address.ToString();
            if (seen.Add(key))
                targets.Add(address);
        }

        internal static bool TryParseStrictIpv4(string raw, out IPAddress address)
        {
            address = null;
            if (string.IsNullOrWhiteSpace(raw))
                return false;

            string trimmed = raw.Trim();
            // Require dotted-quad notation so IPAddress.TryParse does not accept single integers like "10".
            if (trimmed.Split('.').Length != 4)
                return false;

            IPAddress parsed;
            if (!IPAddress.TryParse(trimmed, out parsed))
                return false;
            if (parsed.AddressFamily != AddressFamily.InterNetwork)
                return false;
            if (IPAddress.IsLoopback(parsed) || IPAddress.Any.Equals(parsed))
                return false;

            address = parsed;
            return true;
        }
    }
}
