using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using SmartGoldbergEmu.Constants;
using SmartGoldbergEmu.Models;
using SmartGoldbergEmu.Services;
using SmartGoldbergEmu.Tests.TestSupport;
using Xunit;

namespace SmartGoldbergEmu.Tests
{
    public sealed class GameModStateServiceTests : IDisposable
    {
        private readonly string _tempRoot;
        private readonly string _gamesRoot;

        public GameModStateServiceTests()
        {
            _tempRoot = TestFileHelper.CreateTempDirectory("sge_mod_state_");
            _gamesRoot = Path.Combine(_tempRoot, "games");
            Directory.CreateDirectory(_gamesRoot);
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

        [Fact]
        public void SaveManifest_and_LoadManifest_round_trip_all_fields_via_JsonKit()
        {
            ulong appId = WorkshopConstants.StellarisAppId;
            var service = new GameModStateService(gamesDirectoryRootOverride: _gamesRoot);

            var manifest = new GameModsManifest
            {
                AppId = appId,
                Mods = new List<GameModEntry>
                {
                    new GameModEntry
                    {
                        ModId = "1623423360",
                        FolderName = "1623423360",
                        Name = "UI Overhaul Dynamic",
                        WorkshopId = "1623423360",
                        Enabled = true,
                        LoadOrder = 0,
                        LastUpdatedUtc = "2026-12-11T10:00:00Z",
                        Source = WorkshopConstants.ModSourceWorkshop
                    },
                    new GameModEntry
                    {
                        ModId = "my_local_pack",
                        FolderName = "my_local_pack",
                        Name = "My Local Tweaks",
                        WorkshopId = string.Empty,
                        Enabled = false,
                        LoadOrder = 1,
                        LastUpdatedUtc = "2026-12-11T11:00:00Z",
                        Source = WorkshopConstants.ModSourceLocal
                    }
                }
            };

            service.SaveManifest(appId, manifest);
            Assert.True(File.Exists(service.GetManifestPath(appId)));

            GameModsManifest loaded = service.LoadManifest(appId);
            Assert.Equal(appId, loaded.AppId);
            Assert.Equal(2, loaded.Mods.Count);

            Assert.Equal("1623423360", loaded.Mods[0].ModId);
            Assert.Equal("UI Overhaul Dynamic", loaded.Mods[0].Name);
            Assert.Equal("1623423360", loaded.Mods[0].WorkshopId);
            Assert.True(loaded.Mods[0].Enabled);
            Assert.Equal(0, loaded.Mods[0].LoadOrder);
            Assert.Equal("2026-12-11T10:00:00Z", loaded.Mods[0].LastUpdatedUtc);
            Assert.Equal(WorkshopConstants.ModSourceWorkshop, loaded.Mods[0].Source);

            Assert.Equal("my_local_pack", loaded.Mods[1].FolderName);
            Assert.Equal("My Local Tweaks", loaded.Mods[1].Name);
            Assert.False(loaded.Mods[1].Enabled);
            Assert.Equal(1, loaded.Mods[1].LoadOrder);
            Assert.Equal(WorkshopConstants.ModSourceLocal, loaded.Mods[1].Source);
        }

        [Fact]
        public void ReconcileWithDisk_preserves_enabled_and_load_order_reads_descriptor_and_removes_deleted()
        {
            ulong appId = WorkshopConstants.StellarisAppId;
            var service = new GameModStateService(gamesDirectoryRootOverride: _gamesRoot);
            string modsDir = service.GetModsDirectory(appId);

            string modFirst = Path.Combine(modsDir, "200001");
            string modSecond = Path.Combine(modsDir, "100002");
            string modNew = Path.Combine(modsDir, "300003");
            string modLocal = Path.Combine(modsDir, "custom_soundpack");
            Directory.CreateDirectory(modFirst);
            Directory.CreateDirectory(modSecond);
            Directory.CreateDirectory(modNew);
            Directory.CreateDirectory(modLocal);

            File.WriteAllText(
                Path.Combine(modNew, "descriptor.mod"),
                "# comment line\nversion=\"1.0\"\nname=\"StarTech AI\"\n",
                new UTF8Encoding(false));

            // Existing manifest: 200001 is at order 0 (disabled), 100002 at order 1 (enabled), 999999 was deleted from disk.
            service.SaveManifest(appId, new GameModsManifest
            {
                AppId = appId,
                Mods = new List<GameModEntry>
                {
                    new GameModEntry { ModId = "200001", FolderName = "200001", Name = "Keep Custom Name", WorkshopId = "200001", Enabled = false, LoadOrder = 0, Source = WorkshopConstants.ModSourceWorkshop },
                    new GameModEntry { ModId = "999999", FolderName = "999999", Name = "Deleted Mod", WorkshopId = "999999", Enabled = true, LoadOrder = 1, Source = WorkshopConstants.ModSourceWorkshop },
                    new GameModEntry { ModId = "100002", FolderName = "100002", Name = "Second Mod", WorkshopId = "100002", Enabled = true, LoadOrder = 2, Source = WorkshopConstants.ModSourceWorkshop }
                }
            });

            GameModsManifest reconciled = service.ReconcileWithDisk(appId, persistIfChanged: true);

            Assert.Equal(4, reconciled.Mods.Count);

            // Preserved order and Enabled flags for surviving entries.
            Assert.Equal("200001", reconciled.Mods[0].FolderName);
            Assert.Equal("Keep Custom Name", reconciled.Mods[0].Name);
            Assert.False(reconciled.Mods[0].Enabled);
            Assert.Equal(0, reconciled.Mods[0].LoadOrder);

            Assert.Equal("100002", reconciled.Mods[1].FolderName);
            Assert.True(reconciled.Mods[1].Enabled);
            Assert.Equal(1, reconciled.Mods[1].LoadOrder);

            // Newly discovered folders appended in deterministic sorted order.
            Assert.Equal("300003", reconciled.Mods[2].FolderName);
            Assert.Equal("StarTech AI", reconciled.Mods[2].Name);
            Assert.Equal("300003", reconciled.Mods[2].WorkshopId);
            Assert.Equal(WorkshopConstants.ModSourceWorkshop, reconciled.Mods[2].Source);
            Assert.Equal(2, reconciled.Mods[2].LoadOrder);

            Assert.Equal("custom_soundpack", reconciled.Mods[3].FolderName);
            Assert.Equal("custom_soundpack", reconciled.Mods[3].Name);
            Assert.Equal(string.Empty, reconciled.Mods[3].WorkshopId);
            Assert.Equal(WorkshopConstants.ModSourceLocal, reconciled.Mods[3].Source);
            Assert.Equal(3, reconciled.Mods[3].LoadOrder);
        }

        [Fact]
        public void RegisterDownloadedMods_uses_descriptor_or_fallback_title_and_keeps_existing_enabled_state()
        {
            ulong appId = WorkshopConstants.StellarisAppId;
            var service = new GameModStateService(gamesDirectoryRootOverride: _gamesRoot);
            string modsDir = service.GetModsDirectory(appId);

            string existingDir = Path.Combine(modsDir, "555555");
            string newDir = Path.Combine(modsDir, "666666");
            Directory.CreateDirectory(existingDir);
            Directory.CreateDirectory(newDir);

            service.SaveManifest(appId, new GameModsManifest
            {
                AppId = appId,
                Mods = new List<GameModEntry>
                {
                    new GameModEntry { ModId = "555555", FolderName = "555555", Name = "555555", WorkshopId = "555555", Enabled = false, LoadOrder = 0 }
                }
            });

            var titles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "555555", "Updated Workshop Mod" },
                { "666666", "Freshly Downloaded Mod" }
            };

            GameModsManifest updated = service.RegisterDownloadedMods(
                appId,
                new[] { "555555", "666666" },
                titles,
                enableNewMods: true);

            Assert.Equal(2, updated.Mods.Count);
            Assert.Equal("555555", updated.Mods[0].FolderName);
            Assert.Equal("Updated Workshop Mod", updated.Mods[0].Name);
            Assert.False(updated.Mods[0].Enabled);
            Assert.Equal(WorkshopConstants.ModSourceWorkshop, updated.Mods[0].Source);

            Assert.Equal("666666", updated.Mods[1].FolderName);
            Assert.Equal("Freshly Downloaded Mod", updated.Mods[1].Name);
            Assert.True(updated.Mods[1].Enabled);
            Assert.Equal(WorkshopConstants.ModSourceWorkshop, updated.Mods[1].Source);
        }

        [Fact]
        public void TryReadDescriptorModName_ignores_comments_and_unescapes_quotes()
        {
            string modDir = Path.Combine(_tempRoot, "mod_desc_test");
            Directory.CreateDirectory(modDir);
            File.WriteAllText(
                Path.Combine(modDir, "descriptor.mod"),
                "# name=\"Commented Name\"\n   name = \"Real \\\"Quoted\\\" Mod\"\n",
                new UTF8Encoding(false));

            string parsed = GameModStateService.TryReadDescriptorModName(modDir);
            Assert.Equal("Real \"Quoted\" Mod", parsed);
        }
    }
}
