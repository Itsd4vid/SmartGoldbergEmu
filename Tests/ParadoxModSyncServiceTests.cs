using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using SmartGoldbergEmu.Constants;
using SmartGoldbergEmu.JsonKit;
using SmartGoldbergEmu.Models;
using SmartGoldbergEmu.Services;
using SmartGoldbergEmu.Tests.TestSupport;
using Xunit;

namespace SmartGoldbergEmu.Tests
{
    public sealed class ParadoxModSyncServiceTests : IDisposable
    {
        private readonly string _tempRoot;
        private readonly string _gamesRoot;
        private readonly string _documentsRoot;

        public ParadoxModSyncServiceTests()
        {
            _tempRoot = TestFileHelper.CreateTempDirectory("sge_pdx_sync_");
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

        [Fact]
        public void SupportedParadoxGames_detects_stellaris_and_other_paradox_titles()
        {
            var service = new ParadoxModSyncService(
                gamesDirectoryRootOverride: _gamesRoot,
                documentsRootOverride: _documentsRoot);

            Assert.True(service.IsSupportedParadoxGame(WorkshopConstants.StellarisAppId));
            Assert.True(service.IsSupportedParadoxGame(WorkshopConstants.HeartsOfIron4AppId));
            Assert.True(service.IsSupportedParadoxGame(WorkshopConstants.EuropaUniversalis4AppId));
            Assert.True(service.IsSupportedParadoxGame(WorkshopConstants.CrusaderKings3AppId));
            Assert.True(service.IsSupportedParadoxGame(WorkshopConstants.Victoria3AppId));
            Assert.False(service.IsSupportedParadoxGame(480UL));

            string stellarisDir = service.ResolveParadoxUserDataDirectory(WorkshopConstants.StellarisAppId);
            Assert.Equal(
                Path.Combine(_documentsRoot, "Paradox Interactive", "Stellaris"),
                stellarisDir);
        }

        [Fact]
        public void SyncMods_generates_descriptors_strips_conflicting_paths_preserves_replace_path_and_orders_dlc_load()
        {
            ulong appId = WorkshopConstants.StellarisAppId;
            string modsDir = WorkshopConstants.GetGameModsDirectory(_gamesRoot, appId);
            string modA = Path.Combine(modsDir, "111111");
            string modB = Path.Combine(modsDir, "222222");
            string modDisabled = Path.Combine(modsDir, "333333");
            Directory.CreateDirectory(modA);
            Directory.CreateDirectory(modB);
            Directory.CreateDirectory(modDisabled);

            File.WriteAllText(
                Path.Combine(modA, "descriptor.mod"),
                "version=\"3.12\"\n"
                + "tags={\n\t\"Gameplay\"\n}\n"
                + "name=\"Gigastructural Engineering\"\n"
                + "path=\"C:/old/wrong/path\"\n"
                + "archive=\"workshop/content/281990/111111/mod.zip\"\n"
                + "remote_file_id=\"111111\"\n"
                + "replace_path=\"common/solar_system_initializers\"\n"
                + "supported_version=\"3.12.*\"\n",
                new UTF8Encoding(false));

            // Mod B intentionally has no descriptor.mod to test minimal descriptor fallback.

            string paradoxDir = Path.Combine(_documentsRoot, "Paradox Interactive", "Stellaris");
            string paradoxModDir = Path.Combine(paradoxDir, "mod");
            Directory.CreateDirectory(paradoxModDir);

            // Pre-existing dlc_load.json with disabled_dlcs that must be preserved.
            File.WriteAllText(
                Path.Combine(paradoxDir, "dlc_load.json"),
                "{\n  \"disabled_dlcs\": [\"dlc/dlc001_plantoids/dlc001.dlc\"],\n  \"enabled_mods\": [\"mod/sge_stale.mod\"]\n}\n",
                new UTF8Encoding(false));

            // Stale SGE descriptor and a user-managed non-SGE descriptor.
            string staleSgeMod = Path.Combine(paradoxModDir, "sge_stale.mod");
            string userMod = Path.Combine(paradoxModDir, "ugc_999999.mod");
            File.WriteAllText(staleSgeMod, "name=\"Old\"\n", new UTF8Encoding(false));
            File.WriteAllText(userMod, "name=\"User Managed\"\n", new UTF8Encoding(false));

            var entries = new List<GameModEntry>
            {
                new GameModEntry { ModId = "222222", FolderName = "222222", Name = "UI Overhaul Dynamic", WorkshopId = "222222", Enabled = true, LoadOrder = 0 },
                new GameModEntry { ModId = "333333", FolderName = "333333", Name = "Disabled Mod", WorkshopId = "333333", Enabled = false, LoadOrder = 1 },
                new GameModEntry { ModId = "111111", FolderName = "111111", Name = "Gigastructural Engineering", WorkshopId = "111111", Enabled = true, LoadOrder = 2 }
            };

            var service = new ParadoxModSyncService(
                gamesDirectoryRootOverride: _gamesRoot,
                documentsRootOverride: _documentsRoot);

            ParadoxModSyncResult result = service.SyncMods(appId, entries);

            Assert.True(result.Succeeded, result.ErrorMessage);
            Assert.True(result.IsSupportedParadoxGame);
            Assert.Equal("Stellaris", result.GameDisplayName);
            Assert.Equal(2, result.SyncedModCount);
            Assert.Equal(1, result.RemovedStaleDescriptorCount);

            // Stale SGE descriptor deleted; user non-SGE descriptor preserved.
            Assert.False(File.Exists(staleSgeMod));
            Assert.True(File.Exists(userMod));

            // Disabled mod must not get a descriptor.
            Assert.False(File.Exists(Path.Combine(paradoxModDir, "sge_333333.mod")));

            // Verify descriptor for Mod A (descriptor.mod transformed).
            string modADescriptorPath = Path.Combine(paradoxModDir, "sge_111111.mod");
            Assert.True(File.Exists(modADescriptorPath));
            string modADescriptor = File.ReadAllText(modADescriptorPath, Encoding.UTF8);
            Assert.Contains("name=\"Gigastructural Engineering\"", modADescriptor);
            Assert.Contains("replace_path=\"common/solar_system_initializers\"", modADescriptor);
            Assert.Contains("supported_version=\"3.12.*\"", modADescriptor);
            Assert.DoesNotContain("C:/old/wrong/path", modADescriptor);
            Assert.DoesNotContain("archive=", modADescriptor);
            Assert.DoesNotContain("remote_file_id=", modADescriptor);
            string expectedModAPath = Path.GetFullPath(modA).Replace('\\', '/').TrimEnd('/');
            Assert.Contains("path=\"" + expectedModAPath + "\"", modADescriptor);

            // Verify minimal descriptor for Mod B (no descriptor.mod).
            string modBDescriptorPath = Path.Combine(paradoxModDir, "sge_222222.mod");
            Assert.True(File.Exists(modBDescriptorPath));
            string modBDescriptor = File.ReadAllText(modBDescriptorPath, Encoding.UTF8);
            Assert.Contains("name=\"UI Overhaul Dynamic\"", modBDescriptor);
            string expectedModBPath = Path.GetFullPath(modB).Replace('\\', '/').TrimEnd('/');
            Assert.Contains("path=\"" + expectedModBPath + "\"", modBDescriptor);

            // Verify dlc_load.json preserves disabled_dlcs and has exact LoadOrder.
            string dlcLoadJson = File.ReadAllText(Path.Combine(paradoxDir, "dlc_load.json"), Encoding.UTF8);
            JsonObject root = JsonValue.Parse(dlcLoadJson) as JsonObject;
            Assert.NotNull(root);

            JsonArray disabledDlcs = root["disabled_dlcs"] as JsonArray;
            Assert.NotNull(disabledDlcs);
            Assert.Equal(1, disabledDlcs.Count);
            Assert.Equal("dlc/dlc001_plantoids/dlc001.dlc", disabledDlcs[0].ToString());

            JsonArray enabledMods = root["enabled_mods"] as JsonArray;
            Assert.NotNull(enabledMods);
            Assert.Equal(2, enabledMods.Count);
            Assert.Equal("mod/sge_222222.mod", enabledMods[0].ToString());
            Assert.Equal("mod/sge_111111.mod", enabledMods[1].ToString());
        }

        [Fact]
        public void SyncMods_for_unsupported_game_returns_non_paradox_result()
        {
            var service = new ParadoxModSyncService(
                gamesDirectoryRootOverride: _gamesRoot,
                documentsRootOverride: _documentsRoot);

            ParadoxModSyncResult result = service.SyncMods(480UL, new List<GameModEntry>());

            Assert.False(result.Succeeded);
            Assert.False(result.IsSupportedParadoxGame);
            Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        }

        [Fact]
        public void SyncMods_strips_remote_file_id_and_moves_conflicting_non_sge_descriptors_to_backup()
        {
            ulong appId = WorkshopConstants.StellarisAppId;
            string modsDir = WorkshopConstants.GetGameModsDirectory(_gamesRoot, appId);
            string activeModDir = Path.Combine(modsDir, "1623423360");
            Directory.CreateDirectory(activeModDir);

            File.WriteAllText(
                Path.Combine(activeModDir, "descriptor.mod"),
                "name=\"UI Overhaul Dynamic\"\n"
                + "remote_file_id=\"1623423360\"\n"
                + "supported_version=\"3.14.*\"\n",
                new UTF8Encoding(false));

            string paradoxDir = Path.Combine(_documentsRoot, "Paradox Interactive", "Stellaris");
            string paradoxModDir = Path.Combine(paradoxDir, "mod");
            string backupDir = Path.Combine(paradoxModDir, ParadoxModSyncService.ConflictBackupFolderName);
            Directory.CreateDirectory(paradoxModDir);
            Directory.CreateDirectory(backupDir);

            // Pre-existing backup file with same name to verify overwrite behavior.
            string preExistingBackup = Path.Combine(backupDir, "1623423360.mod");
            File.WriteAllText(preExistingBackup, "name=\"Old Backup\"\n", new UTF8Encoding(false));

            // 1. Conflicting Irony descriptor matching filename <workshopId>.mod.
            string ironyConflict = Path.Combine(paradoxModDir, "1623423360.mod");
            File.WriteAllText(ironyConflict, "name=\"UI Overhaul Dynamic\"\nremote_file_id=\"1623423360\"\n", new UTF8Encoding(false));

            // 2. Conflicting UGC descriptor matching filename ugc_<workshopId>.mod.
            string ugcConflict = Path.Combine(paradoxModDir, "ugc_1623423360.mod");
            File.WriteAllText(ugcConflict, "name=\"Old UGC Copy\"\n", new UTF8Encoding(false));

            // 3. Conflicting descriptor with unrelated filename matching name="..." case-insensitively.
            string nameConflict = Path.Combine(paradoxModDir, "custom_irony_ui.mod");
            File.WriteAllText(nameConflict, "name=\"ui overhaul dynamic\"\npath=\"C:/other\"\n", new UTF8Encoding(false));

            // 4. Conflicting descriptor with unrelated filename & name matching remote_file_id="...".
            string remoteIdConflict = Path.Combine(paradoxModDir, "renamed_mod.mod");
            File.WriteAllText(remoteIdConflict, "name=\"Different Local Alias\"\nremote_file_id=\"1623423360\"\n", new UTF8Encoding(false));

            // 5. Unrelated non-SGE user mod that MUST stay untouched.
            string unrelatedUserMod = Path.Combine(paradoxModDir, "my_personal_mod.mod");
            File.WriteAllText(unrelatedUserMod, "name=\"My Personal Mod\"\nremote_file_id=\"999888777\"\n", new UTF8Encoding(false));

            var entries = new List<GameModEntry>
            {
                new GameModEntry
                {
                    ModId = "1623423360",
                    FolderName = "1623423360",
                    Name = "UI Overhaul Dynamic",
                    WorkshopId = "1623423360",
                    Enabled = true,
                    LoadOrder = 0
                }
            };

            var service = new ParadoxModSyncService(
                gamesDirectoryRootOverride: _gamesRoot,
                documentsRootOverride: _documentsRoot);

            ParadoxModSyncResult result = service.SyncMods(appId, entries);

            Assert.True(result.Succeeded, result.ErrorMessage);
            Assert.Equal(1, result.SyncedModCount);

            // Generated SGE descriptor must strip remote_file_id= and keep name + path.
            string sgeDescriptorPath = Path.Combine(paradoxModDir, "sge_1623423360.mod");
            Assert.True(File.Exists(sgeDescriptorPath));
            string sgeContent = File.ReadAllText(sgeDescriptorPath, Encoding.UTF8);
            Assert.Contains("name=\"UI Overhaul Dynamic\"", sgeContent);
            Assert.DoesNotContain("remote_file_id=", sgeContent);

            // All 4 conflicting non-SGE descriptors moved out of mod\ into mod\_sge_backup\.
            Assert.False(File.Exists(ironyConflict));
            Assert.False(File.Exists(ugcConflict));
            Assert.False(File.Exists(nameConflict));
            Assert.False(File.Exists(remoteIdConflict));

            Assert.True(File.Exists(preExistingBackup));
            Assert.Contains("UI Overhaul Dynamic", File.ReadAllText(preExistingBackup, Encoding.UTF8));
            Assert.True(File.Exists(Path.Combine(backupDir, "ugc_1623423360.mod")));
            Assert.True(File.Exists(Path.Combine(backupDir, "custom_irony_ui.mod")));
            Assert.True(File.Exists(Path.Combine(backupDir, "renamed_mod.mod")));

            // Unrelated non-SGE user descriptor must remain untouched.
            Assert.True(File.Exists(unrelatedUserMod));
            Assert.False(File.Exists(Path.Combine(backupDir, "my_personal_mod.mod")));

            // Warnings logged for moved conflicts.
            Assert.True(result.Warnings.Count >= 4);
        }
    }
}
