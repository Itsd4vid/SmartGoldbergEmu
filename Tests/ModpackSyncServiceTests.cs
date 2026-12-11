using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SmartGoldbergEmu.Constants;
using SmartGoldbergEmu.JsonKit;
using SmartGoldbergEmu.Models;
using SmartGoldbergEmu.Services;
using SmartGoldbergEmu.Tests.TestSupport;
using Xunit;

namespace SmartGoldbergEmu.Tests
{
    public sealed class ModpackSyncServiceTests : IDisposable
    {
        private sealed class FakeHubHttpHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _responder;

            public FakeHubHttpHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> responder)
            {
                _responder = responder;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                return _responder(request);
            }
        }

        private readonly string _tempRoot;
        private readonly string _gamesRoot;
        private readonly string _documentsRoot;

        public ModpackSyncServiceTests()
        {
            _tempRoot = TestFileHelper.CreateTempDirectory("sge_modpack_sync_");
            _gamesRoot = Path.Combine(_tempRoot, "games");
            _documentsRoot = Path.Combine(_tempRoot, "Documents");
            Directory.CreateDirectory(_gamesRoot);
            Directory.CreateDirectory(_documentsRoot);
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
        [InlineData("http://10.147.20.1:8080/", "http://10.147.20.1:8080")]
        [InlineData("  10.147.20.1:8080  ", "http://10.147.20.1:8080")]
        [InlineData("https://hub.example.org/subpath/", "https://hub.example.org/subpath")]
        [InlineData("", "")]
        [InlineData("   ", "")]
        [InlineData("ftp://invalid.example", "")]
        public void NormalizeHubBaseUrl_handles_schemes_trailing_slashes_and_invalid_inputs(
            string raw,
            string expected)
        {
            Assert.Equal(expected, ModpackSyncService.NormalizeHubBaseUrl(raw));
        }

        [Fact]
        public void ShareCode_encode_and_decode_round_trips_rfc1952_gzip_camelCase_json()
        {
            var mods = new List<GameModEntry>
            {
                new GameModEntry
                {
                    WorkshopId = "1121692237",
                    FolderName = "1121692237",
                    Name = "Gigastructural Engineering",
                    Enabled = true,
                    LoadOrder = 5,
                    Source = WorkshopConstants.ModSourceWorkshop
                },
                new GameModEntry
                {
                    WorkshopId = "1623423360",
                    FolderName = "1623423360",
                    Name = "UI Overhaul Dynamic",
                    Enabled = false,
                    LoadOrder = 1,
                    Source = WorkshopConstants.ModSourceWorkshop
                }
            };

            string code = ModpackSyncService.EncodeShareCode(WorkshopConstants.StellarisAppId, "Stellaris", mods);
            Assert.StartsWith("SGE1:", code, StringComparison.Ordinal);

            // Verify raw gzip magic header (RFC 1952: 0x1F 0x8B) and camelCase JSON payload.
            byte[] gzBytes = Convert.FromBase64String(code.Substring("SGE1:".Length));
            Assert.True(gzBytes.Length > 10);
            Assert.Equal(0x1F, gzBytes[0]);
            Assert.Equal(0x8B, gzBytes[1]);

            string rawJson;
            using (var ms = new MemoryStream(gzBytes))
            using (var gz = new GZipStream(ms, CompressionMode.Decompress))
            using (var reader = new StreamReader(gz, Encoding.UTF8))
            {
                rawJson = reader.ReadToEnd();
            }

            Assert.Contains("\"schemaVersion\":1", rawJson);
            Assert.Contains("\"appId\":281990", rawJson);
            Assert.Contains("\"gameName\":\"Stellaris\"", rawJson);
            Assert.Contains("\"workshopId\":\"1623423360\"", rawJson);
            Assert.Contains("\"folderName\":\"1623423360\"", rawJson);
            Assert.Contains("\"loadOrder\":0", rawJson);

            RemoteModpackResult decoded = ModpackSyncService.DecodeShareCode(code);
            Assert.True(decoded.Succeeded, decoded.ErrorMessage);
            Assert.Equal(WorkshopConstants.StellarisAppId, decoded.AppId);
            Assert.Equal("Stellaris", decoded.GameName);
            Assert.Equal(2, decoded.Mods.Count);

            // Sorted by LoadOrder and renumbered 0..1.
            Assert.Equal("1623423360", decoded.Mods[0].WorkshopId);
            Assert.False(decoded.Mods[0].Enabled);
            Assert.Equal(0, decoded.Mods[0].LoadOrder);

            Assert.Equal("1121692237", decoded.Mods[1].WorkshopId);
            Assert.True(decoded.Mods[1].Enabled);
            Assert.Equal(1, decoded.Mods[1].LoadOrder);

            Assert.Equal(ModpackSyncService.ComputeModpackHash(WorkshopConstants.StellarisAppId, decoded.Mods), decoded.Hash);
            Assert.Equal(16, decoded.Hash.Length);
        }

        [Fact]
        public void DecodeShareCode_rejects_invalid_prefix_base64_and_corrupt_gzip()
        {
            RemoteModpackResult badPrefix = ModpackSyncService.DecodeShareCode("BAD:abc");
            Assert.False(badPrefix.Succeeded);

            RemoteModpackResult badBase64 = ModpackSyncService.DecodeShareCode("SGE1:not-valid-base64!!!");
            Assert.False(badBase64.Succeeded);

            RemoteModpackResult badGzip = ModpackSyncService.DecodeShareCode("SGE1:" + Convert.ToBase64String(Encoding.UTF8.GetBytes("not gzip")));
            Assert.False(badGzip.Succeeded);
        }

        [Fact]
        public void ComputeModpackHash_matches_friend_hub_sha256_format()
        {
            var mods = new List<GameModEntry>
            {
                new GameModEntry { LoadOrder = 0, Enabled = true, WorkshopId = "1623423360", FolderName = "1623423360" },
                new GameModEntry { LoadOrder = 1, Enabled = false, WorkshopId = "", FolderName = "local_tweaks" }
            };

            string hash1 = ModpackSyncService.ComputeModpackHash(281990UL, mods);
            string hash2 = ModpackSyncService.ComputeModpackHash(281990UL, mods);
            Assert.Equal(16, hash1.Length);
            Assert.Equal(hash1, hash2);
            Assert.Matches("^[0-9a-f]{16}$", hash1);

            // Flipping Enabled changes the hash.
            mods[1].Enabled = true;
            string hashChanged = ModpackSyncService.ComputeModpackHash(281990UL, mods);
            Assert.NotEqual(hash1, hashChanged);
        }

        [Fact]
        public async Task CheckHubHealthAsync_sends_optional_admin_token_and_parses_health_json()
        {
            string capturedToken = null;
            string capturedUri = null;

            var handler = new FakeHubHttpHandler(request =>
            {
                capturedUri = request.RequestUri.ToString();
                IEnumerable<string> tokenValues;
                if (request.Headers.TryGetValues("X-Admin-Token", out tokenValues))
                {
                    foreach (string v in tokenValues)
                        capturedToken = v;
                }

                const string json =
                    "{\"ok\":true,\"hubName\":\"Weekend LAN Hub\",\"clientIp\":\"10.147.20.42\",\"isAdmin\":true,\"memberName\":\"Alice\"}";
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                });
            });

            using (var service = new ModpackSyncService(handler))
            {
                FriendHubHealthResult health = await service.CheckHubHealthAsync("10.147.20.1:8080/", "secret-token");

                Assert.Equal("http://10.147.20.1:8080/api/health", capturedUri);
                Assert.Equal("secret-token", capturedToken);
                Assert.True(health.Reachable);
                Assert.Equal("Weekend LAN Hub", health.HubName);
                Assert.True(health.IsAdmin);
                Assert.Equal("10.147.20.42", health.ClientIp);
                Assert.Equal("Alice", health.MemberName);
            }
        }

        [Fact]
        public async Task PushModpackToHubAsync_and_FetchModpackFromHubAsync_round_trip_modpack_payload()
        {
            string postedBody = null;
            string capturedAdminHeader = null;

            var handler = new FakeHubHttpHandler(async request =>
            {
                if (request.Method == HttpMethod.Post && request.RequestUri.AbsolutePath == "/api/modpacks/281990")
                {
                    IEnumerable<string> tokenValues;
                    if (request.Headers.TryGetValues("X-Admin-Token", out tokenValues))
                    {
                        foreach (string v in tokenValues)
                            capturedAdminHeader = v;
                    }

                    postedBody = await request.Content.ReadAsStringAsync().ConfigureAwait(false);

                    string shareCode = ModpackSyncService.EncodeShareCode(
                        281990UL,
                        "Stellaris",
                        new[]
                        {
                            new GameModEntry { WorkshopId = "1623423360", FolderName = "1623423360", Name = "UI Overhaul Dynamic", Enabled = true, LoadOrder = 0, Source = "workshop" }
                        });

                    var respObj = new JsonObject();
                    respObj["schemaVersion"] = new JsonNumber(1);
                    respObj["appId"] = new JsonNumber(281990);
                    respObj["gameName"] = new JsonString("Stellaris");
                    respObj["updatedAtUtc"] = new JsonString("2026-12-11T22:00:00Z");
                    respObj["hash"] = new JsonString("0123456789abcdef");
                    respObj["shareCode"] = new JsonString(shareCode);
                    respObj["mods"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["workshopId"] = new JsonString("1623423360"),
                            ["folderName"] = new JsonString("1623423360"),
                            ["name"] = new JsonString("UI Overhaul Dynamic"),
                            ["enabled"] = new JsonBool(true),
                            ["loadOrder"] = new JsonNumber(0),
                            ["source"] = new JsonString("workshop")
                        }
                    };

                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(respObj.ToJsonString(), Encoding.UTF8, "application/json")
                    };
                }

                if (request.Method == HttpMethod.Get && request.RequestUri.AbsolutePath == "/api/modpacks/281990")
                {
                    const string notFound = "{\"error\":\"No modpack saved for AppID 281990.\"}";
                    return new HttpResponseMessage(HttpStatusCode.NotFound)
                    {
                        Content = new StringContent(notFound, Encoding.UTF8, "application/json")
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            });

            using (var service = new ModpackSyncService(handler))
            {
                var manifest = new GameModsManifest
                {
                    AppId = 281990UL,
                    Mods = new List<GameModEntry>
                    {
                        new GameModEntry
                        {
                            WorkshopId = "1623423360",
                            FolderName = "1623423360",
                            Name = "UI Overhaul Dynamic",
                            Enabled = true,
                            LoadOrder = 0,
                            Source = WorkshopConstants.ModSourceWorkshop
                        }
                    }
                };

                RemoteModpackResult pushed = await service.PushModpackToHubAsync(
                    "http://10.147.20.1:8080",
                    "admin-secret",
                    281990UL,
                    "Stellaris",
                    manifest);

                Assert.Equal("admin-secret", capturedAdminHeader);
                Assert.Contains("\"gameName\":\"Stellaris\"", postedBody);
                Assert.Contains("\"workshopId\":\"1623423360\"", postedBody);
                Assert.True(pushed.Succeeded, pushed.ErrorMessage);
                Assert.Equal(281990UL, pushed.AppId);
                Assert.Equal("0123456789abcdef", pushed.Hash);
                Assert.StartsWith("SGE1:", pushed.ShareCode, StringComparison.Ordinal);
                Assert.Single(pushed.Mods);

                RemoteModpackResult missing = await service.FetchModpackFromHubAsync("http://10.147.20.1:8080", 281990UL);
                Assert.False(missing.Succeeded);
                Assert.Equal("No modpack saved for AppID 281990.", missing.ErrorMessage);
            }
        }

        [Fact]
        public async Task ApplyModpackAsync_reorders_enables_disables_extra_local_mods_and_syncs_paradox()
        {
            ulong appId = WorkshopConstants.StellarisAppId;
            var modStateService = new GameModStateService(gamesDirectoryRootOverride: _gamesRoot);
            var paradoxSyncService = new ParadoxModSyncService(
                modStateService,
                gamesDirectoryRootOverride: _gamesRoot,
                documentsRootOverride: _documentsRoot);
            var steamCmdService = new SteamCmdService(steamCmdDirectoryOverride: Path.Combine(_tempRoot, "steamcmd"));

            string modsDir = modStateService.GetModsDirectory(appId);
            string modA = Path.Combine(modsDir, "111111");
            string modB = Path.Combine(modsDir, "222222");
            string modExtraLocal = Path.Combine(modsDir, "my_extra_local_mod");
            Directory.CreateDirectory(modA);
            Directory.CreateDirectory(modB);
            Directory.CreateDirectory(modExtraLocal);

            File.WriteAllText(Path.Combine(modA, "descriptor.mod"), "name=\"Mod Alpha\"\n", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(modB, "descriptor.mod"), "name=\"Mod Beta\"\n", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(modExtraLocal, "descriptor.mod"), "name=\"Extra Local Mod\"\n", new UTF8Encoding(false));

            // Initial local state: extra local mod was enabled at order 0, Mod A enabled, Mod B disabled.
            modStateService.SaveManifest(appId, new GameModsManifest
            {
                AppId = appId,
                Mods = new List<GameModEntry>
                {
                    new GameModEntry { ModId = "my_extra_local_mod", FolderName = "my_extra_local_mod", Name = "Extra Local Mod", Enabled = true, LoadOrder = 0, Source = WorkshopConstants.ModSourceLocal },
                    new GameModEntry { ModId = "111111", FolderName = "111111", Name = "Mod Alpha", WorkshopId = "111111", Enabled = true, LoadOrder = 1, Source = WorkshopConstants.ModSourceWorkshop },
                    new GameModEntry { ModId = "222222", FolderName = "222222", Name = "Mod Beta", WorkshopId = "222222", Enabled = false, LoadOrder = 2, Source = WorkshopConstants.ModSourceWorkshop }
                }
            });

            // Remote modpack wants: Mod B enabled at order 0, Mod A disabled at order 1 (no extra local mod).
            var remotePack = new RemoteModpackResult
            {
                Succeeded = true,
                AppId = appId,
                GameName = "Stellaris",
                Mods = new List<GameModEntry>
                {
                    new GameModEntry { WorkshopId = "222222", FolderName = "222222", Name = "Mod Beta", Enabled = true, LoadOrder = 0, Source = WorkshopConstants.ModSourceWorkshop },
                    new GameModEntry { WorkshopId = "111111", FolderName = "111111", Name = "Mod Alpha", Enabled = false, LoadOrder = 1, Source = WorkshopConstants.ModSourceWorkshop }
                }
            };

            using (var handler = new FakeHubHttpHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))))
            using (var service = new ModpackSyncService(handler, null, modStateService, steamCmdService, paradoxSyncService))
            {
                ModpackApplyResult applyResult = await service.ApplyModpackAsync(appId, remotePack);

                Assert.True(applyResult.Succeeded, applyResult.ErrorMessage);
                Assert.Equal(2, applyResult.TotalModsInPack);
                Assert.Equal(1, applyResult.EnabledModsCount);
                Assert.Equal(0, applyResult.DownloadedCount);
                Assert.Equal(1, applyResult.AlreadyInstalledCount);
                Assert.True(applyResult.ParadoxSynced);

                GameModsManifest saved = modStateService.LoadManifest(appId);
                Assert.Equal(3, saved.Mods.Count);

                Assert.Equal("222222", saved.Mods[0].FolderName);
                Assert.True(saved.Mods[0].Enabled);
                Assert.Equal(0, saved.Mods[0].LoadOrder);

                Assert.Equal("111111", saved.Mods[1].FolderName);
                Assert.False(saved.Mods[1].Enabled);
                Assert.Equal(1, saved.Mods[1].LoadOrder);

                Assert.Equal("my_extra_local_mod", saved.Mods[2].FolderName);
                Assert.False(saved.Mods[2].Enabled);
                Assert.Equal(2, saved.Mods[2].LoadOrder);

                string dlcLoadPath = Path.Combine(_documentsRoot, "Paradox Interactive", "Stellaris", "dlc_load.json");
                Assert.True(File.Exists(dlcLoadPath));
                string dlcLoadJson = File.ReadAllText(dlcLoadPath, Encoding.UTF8);
                Assert.Contains("mod/sge_222222.mod", dlcLoadJson);
                Assert.DoesNotContain("sge_111111.mod", dlcLoadJson);
                Assert.DoesNotContain("sge_my_extra_local_mod.mod", dlcLoadJson);
            }
        }
    }
}
