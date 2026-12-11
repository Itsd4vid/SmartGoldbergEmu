using System;
using System.Collections.Generic;
using System.Globalization;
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
    public sealed class GameModStateService
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        private static readonly Regex DescriptorNameLineRegex = new Regex(
            @"^\s*name\s*=\s*""((?:[^""\\]|\\.)*)""",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private readonly ILogService _logService;
        private readonly string _gamesDirectoryRootOverride;

        public GameModStateService(ILogService logService = null, string gamesDirectoryRootOverride = null)
        {
            _logService = logService;
            _gamesDirectoryRootOverride = gamesDirectoryRootOverride;
        }

        public string GetManifestPath(ulong appId)
        {
            return WorkshopConstants.GetGameModsManifestPath(_gamesDirectoryRootOverride, appId);
        }

        public string GetModsDirectory(ulong appId)
        {
            return WorkshopConstants.GetGameModsDirectory(_gamesDirectoryRootOverride, appId);
        }

        public GameModsManifest LoadManifest(ulong appId)
        {
            var empty = new GameModsManifest { AppId = appId };
            if (appId == 0)
                return empty;

            string manifestPath = GetManifestPath(appId);
            if (!File.Exists(manifestPath))
                return empty;

            try
            {
                string json = File.ReadAllText(manifestPath, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json))
                    return empty;

                JsonObject root = JsonValue.Parse(json) as JsonObject;
                if (root == null)
                    return empty;

                var manifest = new GameModsManifest
                {
                    SchemaVersion = root["schemaVersion"] != null ? root["schemaVersion"].ToInt32() : 1,
                    AppId = appId
                };

                JsonArray modsArray = root["mods"] as JsonArray;
                if (modsArray != null)
                {
                    foreach (JsonValue item in modsArray)
                    {
                        JsonObject obj = item as JsonObject;
                        if (obj == null)
                            continue;

                        string folderName = GetString(obj, "folderName");
                        if (string.IsNullOrWhiteSpace(folderName))
                            continue;

                        string modId = GetString(obj, "modId");
                        string workshopId = GetString(obj, "workshopId");
                        string name = GetString(obj, "name");
                        string source = GetString(obj, "source");

                        manifest.Mods.Add(new GameModEntry
                        {
                            ModId = string.IsNullOrWhiteSpace(modId) ? folderName : modId,
                            FolderName = folderName,
                            Name = string.IsNullOrWhiteSpace(name) ? folderName : name,
                            WorkshopId = workshopId ?? string.Empty,
                            Enabled = obj["enabled"] != null && obj["enabled"].ToBoolean(),
                            LoadOrder = obj["loadOrder"] != null ? obj["loadOrder"].ToInt32() : manifest.Mods.Count,
                            LastUpdatedUtc = GetString(obj, "lastUpdatedUtc") ?? string.Empty,
                            Source = string.IsNullOrWhiteSpace(source)
                                ? (IsNumericId(folderName) ? WorkshopConstants.ModSourceWorkshop : WorkshopConstants.ModSourceLocal)
                                : source
                        });
                    }
                }

                manifest.Mods = manifest.Mods
                    .OrderBy(m => m.LoadOrder)
                    .ThenBy(m => m.FolderName, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                NormalizeLoadOrder(manifest.Mods);
                return manifest;
            }
            catch (Exception ex)
            {
                _logService?.LogWarning("Failed to read workshop_mods.json for AppId " + appId + ": " + ex.Message);
                return empty;
            }
        }

        public void SaveManifest(ulong appId, GameModsManifest manifest)
        {
            if (appId == 0)
                throw new ArgumentOutOfRangeException(nameof(appId), "AppId must be greater than zero.");
            if (manifest == null)
                throw new ArgumentNullException(nameof(manifest));

            manifest.AppId = appId;
            if (manifest.SchemaVersion <= 0)
                manifest.SchemaVersion = 1;
            if (manifest.Mods == null)
                manifest.Mods = new List<GameModEntry>();

            NormalizeLoadOrder(manifest.Mods);

            var root = new JsonObject();
            root["schemaVersion"] = new JsonNumber(manifest.SchemaVersion);
            root["appId"] = new JsonNumber((long)appId);

            var modsArray = new JsonArray();
            for (int i = 0; i < manifest.Mods.Count; i++)
            {
                GameModEntry entry = manifest.Mods[i];
                if (entry == null || string.IsNullOrWhiteSpace(entry.FolderName))
                    continue;

                var obj = new JsonObject();
                obj["modId"] = new JsonString(string.IsNullOrWhiteSpace(entry.ModId) ? entry.FolderName : entry.ModId);
                obj["folderName"] = new JsonString(entry.FolderName);
                obj["name"] = new JsonString(string.IsNullOrWhiteSpace(entry.Name) ? entry.FolderName : entry.Name);
                obj["workshopId"] = new JsonString(entry.WorkshopId ?? string.Empty);
                obj["enabled"] = new JsonBool(entry.Enabled);
                obj["loadOrder"] = new JsonNumber(entry.LoadOrder);
                obj["lastUpdatedUtc"] = new JsonString(entry.LastUpdatedUtc ?? string.Empty);
                obj["source"] = new JsonString(string.IsNullOrWhiteSpace(entry.Source)
                    ? WorkshopConstants.ModSourceLocal
                    : entry.Source);
                modsArray.Add(obj);
            }

            root["mods"] = modsArray;

            string manifestPath = GetManifestPath(appId);
            string directory = Path.GetDirectoryName(manifestPath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            string json = root.ToJsonString(JsonFormatting.Indented) + Environment.NewLine;
            string tempPath = manifestPath + ".tmp";
            File.WriteAllText(tempPath, json, Utf8NoBom);
            if (File.Exists(manifestPath))
                File.Delete(manifestPath);
            File.Move(tempPath, manifestPath);
        }

        public GameModsManifest ReconcileWithDisk(ulong appId, bool persistIfChanged = true)
        {
            GameModsManifest manifest = LoadManifest(appId);
            string modsDirectory = GetModsDirectory(appId);

            var diskFolders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (Directory.Exists(modsDirectory))
            {
                foreach (string dirPath in Directory.GetDirectories(modsDirectory))
                {
                    string folderName = Path.GetFileName(dirPath);
                    if (!string.IsNullOrWhiteSpace(folderName) && !folderName.EndsWith(".sge_tmp", StringComparison.OrdinalIgnoreCase))
                        diskFolders[folderName] = dirPath;
                }
            }

            bool changed = false;
            var reconciled = new List<GameModEntry>();
            var matchedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            List<GameModEntry> existingOrdered = (manifest.Mods ?? new List<GameModEntry>())
                .OrderBy(m => m.LoadOrder)
                .ThenBy(m => m.FolderName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            for (int i = 0; i < existingOrdered.Count; i++)
            {
                GameModEntry existing = existingOrdered[i];
                if (existing == null || string.IsNullOrWhiteSpace(existing.FolderName))
                {
                    changed = true;
                    continue;
                }

                string fullDirPath;
                if (!diskFolders.TryGetValue(existing.FolderName, out fullDirPath))
                {
                    changed = true;
                    continue;
                }

                if (!matchedFolders.Add(existing.FolderName))
                {
                    changed = true;
                    continue;
                }

                string actualFolderName = Path.GetFileName(fullDirPath);
                if (!string.Equals(existing.FolderName, actualFolderName, StringComparison.Ordinal))
                {
                    existing.FolderName = actualFolderName;
                    changed = true;
                }

                if (string.IsNullOrWhiteSpace(existing.ModId))
                {
                    existing.ModId = actualFolderName;
                    changed = true;
                }

                if (string.IsNullOrWhiteSpace(existing.Name)
                    || string.Equals(existing.Name, actualFolderName, StringComparison.OrdinalIgnoreCase))
                {
                    string descriptorName = TryReadDescriptorModName(fullDirPath);
                    if (!string.IsNullOrWhiteSpace(descriptorName)
                        && !string.Equals(existing.Name, descriptorName, StringComparison.Ordinal))
                    {
                        existing.Name = descriptorName;
                        changed = true;
                    }
                    else if (string.IsNullOrWhiteSpace(existing.Name))
                    {
                        existing.Name = actualFolderName;
                        changed = true;
                    }
                }

                if (string.IsNullOrWhiteSpace(existing.WorkshopId) && IsNumericId(actualFolderName))
                {
                    existing.WorkshopId = actualFolderName;
                    changed = true;
                }

                reconciled.Add(existing);
            }

            List<string> newFolderNames = diskFolders.Keys
                .Where(name => !matchedFolders.Contains(name))
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            for (int i = 0; i < newFolderNames.Count; i++)
            {
                string folderName = newFolderNames[i];
                string dirPath = diskFolders[folderName];
                bool isWorkshop = IsNumericId(folderName);
                string descriptorName = TryReadDescriptorModName(dirPath);

                reconciled.Add(new GameModEntry
                {
                    ModId = folderName,
                    FolderName = folderName,
                    Name = !string.IsNullOrWhiteSpace(descriptorName) ? descriptorName : folderName,
                    WorkshopId = isWorkshop ? folderName : string.Empty,
                    Enabled = true,
                    LoadOrder = reconciled.Count,
                    LastUpdatedUtc = GetDirectoryLastWriteUtcString(dirPath),
                    Source = isWorkshop ? WorkshopConstants.ModSourceWorkshop : WorkshopConstants.ModSourceLocal
                });
                changed = true;
            }

            for (int i = 0; i < reconciled.Count; i++)
            {
                if (reconciled[i].LoadOrder != i)
                {
                    reconciled[i].LoadOrder = i;
                    changed = true;
                }
            }

            manifest.AppId = appId;
            manifest.Mods = reconciled;

            if (persistIfChanged && (changed || (reconciled.Count > 0 && !File.Exists(GetManifestPath(appId)))))
                SaveManifest(appId, manifest);

            return manifest;
        }

        public GameModsManifest RegisterDownloadedMods(
            ulong appId,
            IEnumerable<string> workshopIds,
            IDictionary<string, string> titlesByWorkshopId = null,
            bool enableNewMods = true)
        {
            GameModsManifest existingBefore = LoadManifest(appId);
            var previouslyKnown = new HashSet<string>(
                (existingBefore.Mods ?? new List<GameModEntry>()).Select(m => m.FolderName),
                StringComparer.OrdinalIgnoreCase);

            GameModsManifest manifest = ReconcileWithDisk(appId, persistIfChanged: false);
            if (workshopIds == null)
            {
                SaveManifest(appId, manifest);
                return manifest;
            }

            var downloadedSet = new HashSet<string>(
                workshopIds.Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim()),
                StringComparer.OrdinalIgnoreCase);

            string nowUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            string modsDir = GetModsDirectory(appId);

            for (int i = 0; i < manifest.Mods.Count; i++)
            {
                GameModEntry entry = manifest.Mods[i];
                if (!downloadedSet.Contains(entry.FolderName) && !downloadedSet.Contains(entry.WorkshopId))
                    continue;

                entry.Source = WorkshopConstants.ModSourceWorkshop;
                if (string.IsNullOrWhiteSpace(entry.WorkshopId) && IsNumericId(entry.FolderName))
                    entry.WorkshopId = entry.FolderName;
                entry.LastUpdatedUtc = nowUtc;

                string modDir = Path.Combine(modsDir, entry.FolderName);
                string descriptorName = TryReadDescriptorModName(modDir);
                if (!string.IsNullOrWhiteSpace(descriptorName))
                {
                    entry.Name = descriptorName;
                }
                else if (titlesByWorkshopId != null)
                {
                    string lookupKey = !string.IsNullOrWhiteSpace(entry.WorkshopId) ? entry.WorkshopId : entry.FolderName;
                    string knownTitle;
                    if (titlesByWorkshopId.TryGetValue(lookupKey, out knownTitle) && !string.IsNullOrWhiteSpace(knownTitle))
                        entry.Name = knownTitle.Trim();
                }

                if (!previouslyKnown.Contains(entry.FolderName))
                    entry.Enabled = enableNewMods;
            }

            SaveManifest(appId, manifest);
            return manifest;
        }

        public static string TryReadDescriptorModName(string modDirectoryPath)
        {
            if (string.IsNullOrWhiteSpace(modDirectoryPath))
                return null;

            string descriptorPath = Path.Combine(modDirectoryPath, WorkshopConstants.ParadoxDescriptorFileName);
            if (!File.Exists(descriptorPath))
                return null;

            try
            {
                foreach (string rawLine in File.ReadLines(descriptorPath, Encoding.UTF8))
                {
                    if (string.IsNullOrWhiteSpace(rawLine))
                        continue;

                    string trimmed = rawLine.TrimStart();
                    if (trimmed.StartsWith("#", StringComparison.Ordinal))
                        continue;

                    Match match = DescriptorNameLineRegex.Match(rawLine);
                    if (match.Success)
                    {
                        string extracted = match.Groups[1].Value.Replace("\\\"", "\"").Trim();
                        if (!string.IsNullOrWhiteSpace(extracted))
                            return extracted;
                    }
                }
            }
            catch
            {
            }

            return null;
        }

        private static void NormalizeLoadOrder(List<GameModEntry> mods)
        {
            if (mods == null)
                return;

            for (int i = 0; i < mods.Count; i++)
            {
                if (mods[i] != null)
                    mods[i].LoadOrder = i;
            }
        }

        private static string GetString(JsonObject obj, string key)
        {
            JsonValue token = obj[key];
            return token == null || token.Kind == JsonValueKind.Null ? null : token.ToString();
        }

        private static bool IsNumericId(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return false;

            for (int i = 0; i < value.Length; i++)
            {
                if (value[i] < '0' || value[i] > '9')
                    return false;
            }

            return true;
        }

        private static string GetDirectoryLastWriteUtcString(string directoryPath)
        {
            try
            {
                return Directory.GetLastWriteTimeUtc(directoryPath)
                    .ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            }
            catch
            {
                return DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            }
        }
    }
}
