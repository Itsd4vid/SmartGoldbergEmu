using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using SmartGoldbergEmu.Constants;
using SmartGoldbergEmu.Models;
using SmartGoldbergEmu.Services;
using SmartGoldbergEmu.Tests.TestSupport;
using Xunit;

namespace SmartGoldbergEmu.Tests
{
    public sealed class NetworkAdapterServiceTests : IDisposable
    {
        private readonly string _tempRoot;

        public NetworkAdapterServiceTests()
        {
            _tempRoot = TestFileHelper.CreateTempDirectory("sge_net_adapter_");
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_tempRoot))
                    Directory.Delete(_tempRoot, recursive: true);
            }
            catch
            {
            }
        }

        [Theory]
        [InlineData("10.147.20.15", "255.255.255.0", true, "10.147.20.255", 24)]
        [InlineData("172.25.10.42", "255.255.0.0", true, "172.25.255.255", 16)]
        [InlineData("192.168.16.5", "255.255.240.0", true, "192.168.31.255", 20)]
        [InlineData("10.0.0.130", "255.255.255.128", true, "10.0.0.255", 25)]
        [InlineData("100.64.1.2", "255.255.255.255", true, "100.64.1.2", 32)]
        [InlineData("192.168.1.5", "0.0.0.0", false, "", 0)]
        [InlineData("192.168.1.5", "255.0.255.0", false, "", 0)]
        public void TryComputeDirectedBroadcast_calculates_broadcast_and_validates_masks(
            string ipText,
            string maskText,
            bool expectedOk,
            string expectedBroadcast,
            int expectedPrefix)
        {
            IPAddress ip = IPAddress.Parse(ipText);
            IPAddress mask = IPAddress.Parse(maskText);

            IPAddress broadcast;
            int prefixLength;
            bool ok = NetworkAdapterService.TryComputeDirectedBroadcast(ip, mask, out broadcast, out prefixLength);

            Assert.Equal(expectedOk, ok);
            if (expectedOk)
            {
                Assert.NotNull(broadcast);
                Assert.Equal(expectedBroadcast, broadcast.ToString());
                Assert.Equal(expectedPrefix, prefixLength);
            }
            else
            {
                Assert.Null(broadcast);
            }
        }

        [Fact]
        public void TryComputeDirectedBroadcast_rejects_null_and_ipv6()
        {
            IPAddress broadcast;
            int prefix;

            Assert.False(NetworkAdapterService.TryComputeDirectedBroadcast(null, IPAddress.Parse("255.255.255.0"), out broadcast, out prefix));
            Assert.False(NetworkAdapterService.TryComputeDirectedBroadcast(IPAddress.Parse("10.0.0.1"), null, out broadcast, out prefix));
            Assert.False(NetworkAdapterService.TryComputeDirectedBroadcast(IPAddress.IPv6Loopback, IPAddress.Parse("255.255.255.0"), out broadcast, out prefix));
        }

        [Fact]
        public void GetAvailableIpv4Adapters_sorts_zerotier_then_vpns_then_others_and_formats_display_labels()
        {
            var rawAdapters = new List<LocalNetworkAdapterInfo>
            {
                NetworkAdapterService.CreateAdapterInfo(
                    "{eth0}",
                    "Ethernet",
                    "Realtek PCIe GbE Family Controller",
                    IPAddress.Parse("192.168.1.50"),
                    IPAddress.Parse("255.255.255.0"),
                    24,
                    IPAddress.Parse("192.168.1.255")),
                NetworkAdapterService.CreateAdapterInfo(
                    "{wg0}",
                    "wg-friends",
                    "WireGuard Tunnel",
                    IPAddress.Parse("10.8.0.2"),
                    IPAddress.Parse("255.255.255.0"),
                    24,
                    IPAddress.Parse("10.8.0.255")),
                NetworkAdapterService.CreateAdapterInfo(
                    "{zt0}",
                    "ZeroTier One [deadbeef]",
                    "ZeroTier Virtual Port",
                    IPAddress.Parse("10.147.20.15"),
                    IPAddress.Parse("255.255.255.0"),
                    24,
                    IPAddress.Parse("10.147.20.255")),
                NetworkAdapterService.CreateAdapterInfo(
                    "{alpha}",
                    "Adapter A",
                    "Intel Wi-Fi",
                    IPAddress.Parse("192.168.50.10"),
                    IPAddress.Parse("255.255.255.0"),
                    24,
                    IPAddress.Parse("192.168.50.255")),
                NetworkAdapterService.CreateAdapterInfo(
                    "{ts0}",
                    "Tailscale",
                    "Tailscale Tunnel",
                    IPAddress.Parse("100.100.1.5"),
                    IPAddress.Parse("255.192.0.0"),
                    10,
                    IPAddress.Parse("100.127.255.255"))
            };

            var service = new NetworkAdapterService(null, () => rawAdapters);
            IReadOnlyList<LocalNetworkAdapterInfo> sorted = service.GetAvailableIpv4Adapters();

            Assert.Equal(5, sorted.Count);
            Assert.Equal("{zt0}", sorted[0].Id);
            Assert.True(sorted[0].IsZeroTier);
            Assert.True(sorted[0].IsVpnLike);
            Assert.Equal(
                "[ZeroTier] ZeroTier One [deadbeef] \u2014 10.147.20.15/24 (Broadcast: 10.147.20.255)",
                sorted[0].DisplayLabel);

            Assert.Equal("{ts0}", sorted[1].Id);
            Assert.False(sorted[1].IsZeroTier);
            Assert.True(sorted[1].IsVpnLike);

            Assert.Equal("{wg0}", sorted[2].Id);
            Assert.False(sorted[2].IsZeroTier);
            Assert.True(sorted[2].IsVpnLike);

            Assert.Equal("{alpha}", sorted[3].Id);
            Assert.False(sorted[3].IsVpnLike);

            Assert.Equal("{eth0}", sorted[4].Id);
            Assert.False(sorted[4].IsVpnLike);
        }

        [Fact]
        public void ResolveBroadcastAddresses_matches_id_or_name_deduplicates_and_excludes_loopback()
        {
            var adapters = new List<LocalNetworkAdapterInfo>
            {
                NetworkAdapterService.CreateAdapterInfo(
                    "{GUID-ZT-1}",
                    "ZeroTier One",
                    "ZeroTier Virtual Port",
                    IPAddress.Parse("10.147.20.15"),
                    IPAddress.Parse("255.255.255.0"),
                    24,
                    IPAddress.Parse("10.147.20.255")),
                NetworkAdapterService.CreateAdapterInfo(
                    "{GUID-LAN-1}",
                    "Ethernet",
                    "Intel NIC",
                    IPAddress.Parse("192.168.1.40"),
                    IPAddress.Parse("255.255.255.0"),
                    24,
                    IPAddress.Parse("192.168.1.255"))
            };

            var service = new NetworkAdapterService(null, () => adapters);

            IReadOnlyList<IPAddress> resolved = service.ResolveBroadcastAddresses(
                new[] { "{guid-zt-1}", "ethernet", "nonexistent" },
                new[] { "10.147.20.255", "127.0.0.1", "10.20.30.255", "not-an-ip", "255.255.255.255", "10" },
                includeGlobalBroadcast: true);

            List<string> strings = resolved.Select(ip => ip.ToString()).ToList();
            Assert.Equal(4, strings.Count);
            Assert.Equal("255.255.255.255", strings[0]);
            Assert.Equal("10.147.20.255", strings[1]);
            Assert.Equal("192.168.1.255", strings[2]);
            Assert.Equal("10.20.30.255", strings[3]);
        }

        [Fact]
        public void GetConfiguredBroadcastIpStrings_excludes_global_broadcast_and_loopback()
        {
            var adapters = new List<LocalNetworkAdapterInfo>
            {
                NetworkAdapterService.CreateAdapterInfo(
                    "{zt}",
                    "ZeroTier",
                    "ZeroTier Virtual Port",
                    IPAddress.Parse("10.147.20.99"),
                    IPAddress.Parse("255.255.255.0"),
                    24,
                    IPAddress.Parse("10.147.20.255"))
            };

            var service = new NetworkAdapterService(null, () => adapters);
            var settings = new ApplicationSettings
            {
                LanSelectedNetworks = new List<string> { "zerotier" },
                LanExtraBroadcastIps = new List<string> { "255.255.255.255", "172.16.255.255", "127.0.0.1" }
            };

            IReadOnlyList<string> configured = service.GetConfiguredBroadcastIpStrings(settings);

            Assert.Equal(2, configured.Count);
            Assert.Equal("10.147.20.255", configured[0]);
            Assert.Equal("172.16.255.255", configured[1]);
        }

        [Fact]
        public void AppDataService_round_trips_lan_networks_extra_broadcasts_and_friend_hub_settings()
        {
            string configPath = Path.Combine(_tempRoot, "settings.ini");
            string uiPath = Path.Combine(_tempRoot, "ui_settings.ini");
            string globalDir = Path.Combine(_tempRoot, "global");
            var ini = new IniFileService();
            var appData = new AppDataService(configPath, globalDir, uiPath, ini);

            ApplicationSettings settings = appData.LoadApplicationSettings();
            Assert.Empty(settings.LanSelectedNetworks);
            Assert.Empty(settings.LanExtraBroadcastIps);
            Assert.Equal(string.Empty, settings.FriendHubUrl);
            Assert.Equal(string.Empty, settings.FriendHubAdminToken);

            settings.LanSelectedNetworks = new List<string> { " {GUID-1} ", "ZeroTier", "{guid-1}" };
            settings.LanExtraBroadcastIps = new List<string> { " 10.147.20.255 ", "192.168.50.255", "" };
            settings.FriendHubUrl = "  http://10.147.20.1:8080  ";
            settings.FriendHubAdminToken = "  test-token-value  ";

            ValidationResult saveResult = appData.SaveApplicationSettings(settings);
            Assert.True(saveResult.IsValid, saveResult.ErrorMessage);

            ApplicationSettings reloaded = appData.LoadApplicationSettings();
            Assert.Equal(new[] { "{GUID-1}", "ZeroTier" }, reloaded.LanSelectedNetworks);
            Assert.Equal(new[] { "10.147.20.255", "192.168.50.255" }, reloaded.LanExtraBroadcastIps);
            Assert.Equal("http://10.147.20.1:8080", reloaded.FriendHubUrl);
            Assert.Equal("test-token-value", reloaded.FriendHubAdminToken);

            Assert.Equal("http://10.147.20.1:8080", appData.GetFriendHubUrl());
            Assert.Equal("test-token-value", appData.GetFriendHubAdminToken());
            Assert.Equal(new[] { "{GUID-1}", "ZeroTier" }, appData.GetLanSelectedNetworks());
            Assert.Equal(new[] { "10.147.20.255", "192.168.50.255" }, appData.GetLanExtraBroadcastIps());

            // Verify INI keys are written using the exact expected constant keys.
            IniFile parsedIni = ini.ParseFile(configPath);
            Assert.Equal(
                "{GUID-1},ZeroTier",
                ini.GetValue(parsedIni, ApplicationConstants.SettingSectionApplication, ApplicationConstants.SettingKeyLanSelectedNetworks));
            Assert.Equal(
                "10.147.20.255,192.168.50.255",
                ini.GetValue(parsedIni, ApplicationConstants.SettingSectionApplication, ApplicationConstants.SettingKeyLanExtraBroadcastIps));
            Assert.Equal(
                "http://10.147.20.1:8080",
                ini.GetValue(parsedIni, ApplicationConstants.SettingSectionApplication, ApplicationConstants.SettingKeyFriendHubUrl));
            Assert.Equal(
                "test-token-value",
                ini.GetValue(parsedIni, ApplicationConstants.SettingSectionApplication, ApplicationConstants.SettingKeyFriendHubAdminToken));
        }
    }
}
