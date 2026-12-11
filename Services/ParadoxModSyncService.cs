using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using SmartGoldbergEmu.Abstractions;
using SmartGoldbergEmu.Constants;
using SmartGoldbergEmu.JsonKit;
using SmartGoldbergEmu.Models;

namespace SmartGoldbergEmu.Services
{
    public sealed class ParadoxModSyncService
    {
        internal const string ConflictBackupFolderName = "_sge_backup";
        private const string UgcDescriptorPrefix = "ugc_";

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        // Matches top-level path=, archive=, or remote_file_id= lines without stripping replace_path=.
        private static readonly Regex ConflictingDescriptorLineRegex = new Regex(
            @"^\s*(path|archive|remote_file_id)\s*=",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex DescriptorHasNameLineRegex = new Regex(
            @"^\s*name\s*=",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex DescriptorQuotedNameRegex = new Regex(
            @"^\s*name\s*=\s*""((?:\\.|[^""\\])*)""",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex DescriptorRemoteFileIdRegex = new Regex(
            @"^\s*remote_file_id\s*=\s*""?([^""\s#]+)""?",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private readonly GameModStateService _modStateService;
        private readonly ILogService _logService;
        private readonly string _gamesDirectoryRootOverride;
        private readonly string _documentsRootOverride;

        public ParadoxModSyncService(
            GameModStateService modStateService = null,
            ILogService logService = null,
            string gamesDirectoryRootOverride = null,
            string documentsRootOverride = null)
        {
            _logService = logService;
            _gamesDirectoryRootOverride = gamesDirectoryRootOverride;
            _documentsRootOverride = documentsRootOverride;
            _modStateService = modStateService ?? new GameModStateService(logService, gamesDirectoryRootOverride);
        }

        public bool IsSupportedParadoxGame(ulong appId)
        {
            return WorkshopConstants.IsSupportedParadoxGame(appId);
        }

        public ParadoxGameSpec GetParadoxGameSpec(ulong appId)
        {
            return WorkshopConstants.FindParadoxGame(appId);
        }

        public string ResolveParadoxUserDataDirectory(ulong appId, string documentsRootOverride = null)
        {
            ParadoxGameSpec spec = WorkshopConstants.FindParadoxGame(appId);
            if (spec == null)
                return null;

            string effectiveOverride = !string.IsNullOrWhiteSpace(documentsRootOverride)
                ? documentsRootOverride
                : _documentsRootOverride;

            return spec.GetUserDataDirectory(effectiveOverride);
        }

        public ParadoxModSyncResult SyncMods(ulong appId, string documentsRootOverride = null)
        {
            if (!IsSupportedParadoxGame(appId))
            {
                return new ParadoxModSyncResult
                {
                    Succeeded = false,
                    IsSupportedParadoxGame = false,
                    ErrorMessage = "AppId " + appId + " is not a supported Paradox game."
                };
            }

            GameModsManifest manifest = _modStateService.ReconcileWithDisk(appId, persistIfChanged: true);
            return SyncMods(appId, manifest.Mods, documentsRootOverride);
        }

        public ParadoxModSyncResult SyncMods(
            ulong appId,
            IEnumerable<GameModEntry> mods,
            string documentsRootOverride = null)
        {
            ParadoxGameSpec spec = WorkshopConstants.FindParadoxGame(appId);
            if (spec == null)
            {
                return new ParadoxModSyncResult
                {
                    Succeeded = false,
                    IsSupportedParadoxGame = false,
                    ErrorMessage = "AppId " + appId + " is not a supported Paradox game."
                };
            }

            string userDataDir = ResolveParadoxUserDataDirectory(appId, documentsRootOverride);
            string paradoxModDir = Path.Combine(userDataDir, WorkshopConstants.ParadoxModsFolderName);
            string dlcLoadPath = Path.Combine(userDataDir, WorkshopConstants.ParadoxDlcLoadFileName);

            var result = new ParadoxModSyncResult
            {
                IsSupportedParadoxGame = true,
                GameDisplayName = spec.DisplayName,
                ParadoxUserDataDirectory = userDataDir,
                DlcLoadJsonPath = dlcLoadPath
            };

            try
            {
                Directory.CreateDirectory(userDataDir);
                Directory.CreateDirectory(paradoxModDir);

                string gameModsRoot = WorkshopConstants.GetGameModsDirectory(_gamesDirectoryRootOverride, appId);

                List<GameModEntry> orderedEnabledMods = (mods ?? Enumerable.Empty<GameModEntry>())
                    .Where(m => m != null && m.Enabled && !string.IsNullOrWhiteSpace(m.FolderName))
                    .OrderBy(m => m.LoadOrder)
                    .ThenBy(m => m.FolderName, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var activeDescriptorFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var activeModNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var activeModIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var enabledModEntriesForJson = new List<string>();

                for (int i = 0; i < orderedEnabledMods.Count; i++)
                {
                    GameModEntry entry = orderedEnabledMods[i];
                    string modFolderFullPath = Path.Combine(gameModsRoot, entry.FolderName);
                    if (!Directory.Exists(modFolderFullPath))
                    {
                        result.Warnings.Add("Mod folder missing on disk, skipped: " + entry.FolderName);
                        continue;
                    }

                    string descriptorFileName = BuildSgeDescriptorFileName(entry.FolderName);
                    if (!activeDescriptorFileNames.Add(descriptorFileName))
                    {
                        // Handle rare collision after filename sanitization deterministically.
                        int suffix = 2;
                        string baseName = Path.GetFileNameWithoutExtension(descriptorFileName);
                        do
                        {
                            descriptorFileName = baseName + "_" + suffix + WorkshopConstants.ModDescriptorExtension;
                            suffix++;
                        }
                        while (!activeDescriptorFileNames.Add(descriptorFileName));
                    }

                    string descriptorFullPath = Path.Combine(paradoxModDir, descriptorFileName);
                    string descriptorContent = BuildDescriptorContent(modFolderFullPath, entry);
                    File.WriteAllText(descriptorFullPath, descriptorContent, Utf8NoBom);

                    CollectActiveModIdentifiers(modFolderFullPath, entry, descriptorContent, activeModNames, activeModIds);

                    result.GeneratedDescriptorFiles.Add(descriptorFullPath);
                    enabledModEntriesForJson.Add(WorkshopConstants.ParadoxModsFolderName + "/" + descriptorFileName);
                }

                // Remove stale sge_*.mod files while preserving any user-managed non-SGE .mod files.
                string stalePattern = WorkshopConstants.SgeModDescriptorPrefix + "*" + WorkshopConstants.ModDescriptorExtension;
                foreach (string existingDescriptor in Directory.GetFiles(paradoxModDir, stalePattern))
                {
                    string fileName = Path.GetFileName(existingDescriptor);
                    if (!activeDescriptorFileNames.Contains(fileName))
                    {
                        File.Delete(existingDescriptor);
                        result.RemovedStaleDescriptorCount++;
                    }
                }

                // Move any conflicting non-SGE .mod files (e.g. Irony/UGC duplicates) into _sge_backup\
                // so Stellaris/Paradox does not fail to load active SGE mods due to duplicate descriptors.
                BackupConflictingNonSgeDescriptors(paradoxModDir, activeModNames, activeModIds, result.Warnings);

                WriteDlcLoadJson(dlcLoadPath, enabledModEntriesForJson, result.Warnings);

                result.SyncedModCount = enabledModEntriesForJson.Count;
                result.Succeeded = true;

                _logService?.LogMessage(
                    "Synced " + result.SyncedModCount + " mod(s) for " + spec.DisplayName + " to " + dlcLoadPath);
                return result;
            }
            catch (Exception ex)
            {
                result.Succeeded = false;
                result.ErrorMessage = ex.Message;
                _logService?.LogError("Failed to sync Paradox mods for " + spec.DisplayName + ": " + ex.Message, ex);
                return result;
            }
        }

        internal static string BuildSgeDescriptorFileName(string folderName)
        {
            string safe = SanitizeDescriptorToken(folderName);
            return WorkshopConstants.SgeModDescriptorPrefix + safe + WorkshopConstants.ModDescriptorExtension;
        }

        internal static string BuildDescriptorContent(string modDirectoryPath, GameModEntry entry)
        {
            string fullForwardPath = Path.GetFullPath(modDirectoryPath)
                .Replace('\\', '/')
                .TrimEnd('/');

            string sourceDescriptorPath = Path.Combine(modDirectoryPath, WorkshopConstants.ParadoxDescriptorFileName);
            var lines = new List<string>();
            bool hasNameLine = false;

            if (File.Exists(sourceDescriptorPath))
            {
                string[] rawLines = File.ReadAllLines(sourceDescriptorPath, Encoding.UTF8);
                for (int i = 0; i < rawLines.Length; i++)
                {
                    string line = rawLines[i];
                    if (ConflictingDescriptorLineRegex.IsMatch(line))
                        continue;

                    if (DescriptorHasNameLineRegex.IsMatch(line))
                        hasNameLine = true;

                    lines.Add(line);
                }
            }

            if (!hasNameLine)
            {
                string displayName = entry != null && !string.IsNullOrWhiteSpace(entry.Name)
                    ? entry.Name
                    : (entry != null && !string.IsNullOrWhiteSpace(entry.FolderName)
                        ? entry.FolderName
                        : Path.GetFileName(modDirectoryPath));

                lines.Insert(0, "name=\"" + EscapeParadoxQuotedString(displayName) + "\"");
            }

            lines.Add("path=\"" + EscapeParadoxQuotedString(fullForwardPath) + "\"");
            return string.Join("\n", lines) + "\n";
        }

        private static void WriteDlcLoadJson(
            string dlcLoadPath,
            List<string> enabledMods,
            List<string> warnings)
        {
            JsonObject root = null;
            if (File.Exists(dlcLoadPath))
            {
                try
                {
                    string existingJson = File.ReadAllText(dlcLoadPath, Encoding.UTF8);
                    if (!string.IsNullOrWhiteSpace(existingJson))
                        root = JsonValue.Parse(existingJson) as JsonObject;
                }
                catch (Exception ex)
                {
                    warnings?.Add("Existing dlc_load.json could not be parsed and was recreated: " + ex.Message);
                    root = null;
                }
            }

            if (root == null)
                root = new JsonObject();

            if (root["disabled_dlcs"] == null || root["disabled_dlcs"].Kind != JsonValueKind.Array)
                root["disabled_dlcs"] = new JsonArray();

            var enabledModsArray = new JsonArray();
            for (int i = 0; i < enabledMods.Count; i++)
                enabledModsArray.Add(new JsonString(enabledMods[i]));

            root["enabled_mods"] = enabledModsArray;

            string json = root.ToJsonString(JsonFormatting.Indented) + "\n";
            File.WriteAllText(dlcLoadPath, json, Utf8NoBom);
        }

        private static string SanitizeDescriptorToken(string folderName)
        {
            if (string.IsNullOrWhiteSpace(folderName))
                return "mod";

            var sb = new StringBuilder(folderName.Length);
            for (int i = 0; i < folderName.Length; i++)
            {
                char c = folderName[i];
                bool allowed = (c >= 'a' && c <= 'z')
                    || (c >= 'A' && c <= 'Z')
                    || (c >= '0' && c <= '9')
                    || c == '_'
                    || c == '-'
                    || c == '.';
                sb.Append(allowed ? c : '_');
            }

            string sanitized = sb.ToString().Trim('.');
            return string.IsNullOrEmpty(sanitized) ? "mod" : sanitized;
        }

        private static void CollectActiveModIdentifiers(
            string modFolderFullPath,
            GameModEntry entry,
            string generatedDescriptorContent,
            HashSet<string> activeModNames,
            HashSet<string> activeModIds)
        {
            if (entry != null)
            {
                if (!string.IsNullOrWhiteSpace(entry.Name))
                    activeModNames.Add(entry.Name.Trim());
                if (!string.IsNullOrWhiteSpace(entry.WorkshopId))
                    activeModIds.Add(entry.WorkshopId.Trim());
                if (!string.IsNullOrWhiteSpace(entry.FolderName))
                    activeModIds.Add(entry.FolderName.Trim());
            }

            if (!string.IsNullOrEmpty(generatedDescriptorContent))
            {
                string generatedName;
                string ignoredRemoteId;
                ParseDescriptorMetadataFromLines(
                    generatedDescriptorContent.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries),
                    out generatedName,
                    out ignoredRemoteId);

                if (!string.IsNullOrWhiteSpace(generatedName))
                    activeModNames.Add(generatedName);
            }

            string sourceDescriptorPath = Path.Combine(modFolderFullPath, WorkshopConstants.ParadoxDescriptorFileName);
            if (File.Exists(sourceDescriptorPath))
            {
                string sourceName;
                string sourceRemoteId;
                if (TryReadDescriptorMetadata(sourceDescriptorPath, out sourceName, out sourceRemoteId))
                {
                    if (!string.IsNullOrWhiteSpace(sourceName))
                        activeModNames.Add(sourceName);
                    if (!string.IsNullOrWhiteSpace(sourceRemoteId))
                        activeModIds.Add(sourceRemoteId);
                }
            }
        }

        private void BackupConflictingNonSgeDescriptors(
            string paradoxModDir,
            HashSet<string> activeModNames,
            HashSet<string> activeModIds,
            List<string> warnings)
        {
            if ((activeModNames == null || activeModNames.Count == 0)
                && (activeModIds == null || activeModIds.Count == 0))
            {
                return;
            }

            string modFilePattern = "*" + WorkshopConstants.ModDescriptorExtension;
            string[] allDescriptors = Directory.GetFiles(paradoxModDir, modFilePattern, SearchOption.TopDirectoryOnly);
            if (allDescriptors.Length == 0)
                return;

            string backupDir = Path.Combine(paradoxModDir, ConflictBackupFolderName);

            for (int i = 0; i < allDescriptors.Length; i++)
            {
                string filePath = allDescriptors[i];
                string fileName = Path.GetFileName(filePath);
                if (string.IsNullOrEmpty(fileName))
                    continue;

                if (fileName.StartsWith(WorkshopConstants.SgeModDescriptorPrefix, StringComparison.OrdinalIgnoreCase))
                    continue;

                string conflictReason = FindNonSgeConflictReason(filePath, fileName, activeModNames, activeModIds);
                if (string.IsNullOrEmpty(conflictReason))
                    continue;

                try
                {
                    Directory.CreateDirectory(backupDir);
                    string backupPath = Path.Combine(backupDir, fileName);
                    if (File.Exists(backupPath))
                    {
                        File.Copy(filePath, backupPath, overwrite: true);
                        File.Delete(filePath);
                    }
                    else
                    {
                        File.Move(filePath, backupPath);
                    }

                    string warning = "Moved conflicting descriptor '" + fileName + "' to "
                        + ConflictBackupFolderName + " (" + conflictReason + ").";
                    warnings?.Add(warning);
                    _logService?.LogWarning(warning);
                }
                catch (Exception ex)
                {
                    string failureWarning = "Could not move conflicting descriptor '" + fileName + "' to "
                        + ConflictBackupFolderName + ": " + ex.Message;
                    warnings?.Add(failureWarning);
                    _logService?.LogWarning(failureWarning);
                }
            }
        }

        private static string FindNonSgeConflictReason(
            string filePath,
            string fileName,
            HashSet<string> activeModNames,
            HashSet<string> activeModIds)
        {
            if (activeModIds != null && activeModIds.Count > 0)
            {
                string fileStem = Path.GetFileNameWithoutExtension(fileName);
                if (!string.IsNullOrEmpty(fileStem))
                {
                    if (activeModIds.Contains(fileStem))
                        return "matches active mod ID filename " + fileStem;

                    if (fileStem.StartsWith(UgcDescriptorPrefix, StringComparison.OrdinalIgnoreCase)
                        && fileStem.Length > UgcDescriptorPrefix.Length)
                    {
                        string ugcId = fileStem.Substring(UgcDescriptorPrefix.Length);
                        if (activeModIds.Contains(ugcId))
                            return "matches active mod UGC filename " + ugcId;
                    }
                }
            }

            string descriptorName;
            string remoteFileId;
            if (!TryReadDescriptorMetadata(filePath, out descriptorName, out remoteFileId))
                return null;

            if (!string.IsNullOrEmpty(remoteFileId)
                && activeModIds != null
                && activeModIds.Contains(remoteFileId))
            {
                return "matches active mod remote_file_id " + remoteFileId;
            }

            if (!string.IsNullOrEmpty(descriptorName)
                && activeModNames != null
                && activeModNames.Contains(descriptorName))
            {
                return "matches active mod name \"" + descriptorName + "\"";
            }

            return null;
        }

        private static bool TryReadDescriptorMetadata(
            string filePath,
            out string modName,
            out string remoteFileId)
        {
            modName = string.Empty;
            remoteFileId = string.Empty;

            try
            {
                string[] lines = File.ReadAllLines(filePath, Encoding.UTF8);
                ParseDescriptorMetadataFromLines(lines, out modName, out remoteFileId);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void ParseDescriptorMetadataFromLines(
            string[] lines,
            out string modName,
            out string remoteFileId)
        {
            modName = string.Empty;
            remoteFileId = string.Empty;
            if (lines == null)
                return;

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                if (string.IsNullOrEmpty(modName))
                {
                    Match nameMatch = DescriptorQuotedNameRegex.Match(line);
                    if (nameMatch.Success)
                        modName = UnescapeParadoxQuotedString(nameMatch.Groups[1].Value).Trim();
                }

                if (string.IsNullOrEmpty(remoteFileId))
                {
                    Match remoteMatch = DescriptorRemoteFileIdRegex.Match(line);
                    if (remoteMatch.Success)
                        remoteFileId = remoteMatch.Groups[1].Value.Trim();
                }

                if (!string.IsNullOrEmpty(modName) && !string.IsNullOrEmpty(remoteFileId))
                    break;
            }
        }

        private static string EscapeParadoxQuotedString(string value)
        {
            if (string.IsNullOrEmpty(value))
                return string.Empty;

            return value.Replace("\"", "\\\"");
        }

        private static string UnescapeParadoxQuotedString(string value)
        {
            if (string.IsNullOrEmpty(value))
                return string.Empty;

            return value.Replace("\\\"", "\"");
        }
    }
}
