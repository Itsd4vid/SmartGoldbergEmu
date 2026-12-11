using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SmartGoldbergEmu.Abstractions;
using SmartGoldbergEmu.Constants;
using SmartGoldbergEmu.JsonKit;
using SmartGoldbergEmu.Models;

namespace SmartGoldbergEmu.Services
{
    public sealed class ModpackSyncService : IDisposable
    {
        public const string ShareCodePrefix = "SGE1:";
        private const string AdminTokenHeaderName = "X-Admin-Token";
        private const int MaxDecompressedShareCodeBytes = 2 * 1024 * 1024;
        private static readonly TimeSpan DefaultHttpTimeout = TimeSpan.FromSeconds(15);
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        private readonly HttpClient _httpClient;
        private readonly ILogService _logService;
        private readonly GameModStateService _modStateService;
        private readonly SteamCmdService _steamCmdService;
        private readonly ParadoxModSyncService _paradoxModSyncService;
        private bool _disposed;

        public ModpackSyncService(
            ILogService logService = null,
            GameModStateService modStateService = null,
            SteamCmdService steamCmdService = null,
            ParadoxModSyncService paradoxModSyncService = null)
        {
            _logService = logService;
            _modStateService = modStateService;
            _steamCmdService = steamCmdService;
            _paradoxModSyncService = paradoxModSyncService;
            _httpClient = new HttpClient
            {
                Timeout = DefaultHttpTimeout
            };
        }

        internal ModpackSyncService(
            HttpMessageHandler messageHandler,
            ILogService logService = null,
            GameModStateService modStateService = null,
            SteamCmdService steamCmdService = null,
            ParadoxModSyncService paradoxModSyncService = null)
        {
            if (messageHandler == null)
                throw new ArgumentNullException(nameof(messageHandler));

            _logService = logService;
            _modStateService = modStateService;
            _steamCmdService = steamCmdService;
            _paradoxModSyncService = paradoxModSyncService;
            _httpClient = new HttpClient(messageHandler, disposeHandler: false)
            {
                Timeout = DefaultHttpTimeout
            };
        }

        private GameModStateService ModStateService => _modStateService ?? ServiceLocator.GameModStateService;
        private SteamCmdService SteamCmd => _steamCmdService ?? ServiceLocator.SteamCmdService;
        private ParadoxModSyncService ParadoxSync => _paradoxModSyncService ?? ServiceLocator.ParadoxModSyncService;

        public static string NormalizeHubBaseUrl(string rawUrl)
        {
            if (string.IsNullOrWhiteSpace(rawUrl))
                return string.Empty;

            string trimmed = rawUrl.Trim();
            if (trimmed.IndexOf("://", StringComparison.Ordinal) >= 0)
            {
                if (!trimmed.StartsWith(ApplicationConstants.HttpUriSchemePrefix, StringComparison.OrdinalIgnoreCase)
                    && !trimmed.StartsWith(ApplicationConstants.HttpsUriSchemePrefix, StringComparison.OrdinalIgnoreCase))
                {
                    return string.Empty;
                }
            }
            else
            {
                trimmed = ApplicationConstants.HttpUriSchemePrefix + trimmed;
            }

            Uri uri;
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out uri))
                return string.Empty;

            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                return string.Empty;

            if (string.IsNullOrWhiteSpace(uri.Host))
                return string.Empty;

            return uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        }

        public static string ComputeModpackHash(ulong appId, IEnumerable<GameModEntry> mods)
        {
            var sb = new StringBuilder();
            sb.Append(appId.ToString(CultureInfo.InvariantCulture));
            sb.Append('\n');

            if (mods != null)
            {
                foreach (GameModEntry entry in mods)
                {
                    if (entry == null)
                        continue;

                    sb.Append(entry.LoadOrder.ToString(CultureInfo.InvariantCulture));
                    sb.Append('|');
                    sb.Append(entry.Enabled ? "1" : "0");
                    sb.Append('|');
                    sb.Append(entry.WorkshopId ?? string.Empty);
                    sb.Append('|');
                    sb.Append(entry.FolderName ?? string.Empty);
                    sb.Append('\n');
                }
            }

            byte[] inputBytes = Utf8NoBom.GetBytes(sb.ToString());
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hashBytes = sha.ComputeHash(inputBytes);
                var hex = new StringBuilder(16);
                for (int i = 0; i < 8; i++)
                    hex.Append(hashBytes[i].ToString("x2", CultureInfo.InvariantCulture));
                return hex.ToString();
            }
        }

        public static string EncodeShareCode(ulong appId, string gameName, IEnumerable<GameModEntry> mods)
        {
            List<GameModEntry> normalized = NormalizeMods(mods);
            string effectiveGameName = string.IsNullOrWhiteSpace(gameName)
                ? DefaultGameName(appId)
                : gameName.Trim();

            var root = new JsonObject();
            root["schemaVersion"] = new JsonNumber(1);
            root["appId"] = new JsonNumber((long)appId);
            root["gameName"] = new JsonString(effectiveGameName);
            root["mods"] = BuildModsJsonArray(normalized);

            string json = root.ToJsonString(JsonFormatting.None);
            byte[] jsonBytes = Utf8NoBom.GetBytes(json);

            byte[] compressedBytes;
            using (var output = new MemoryStream())
            {
                using (var gzip = new GZipStream(output, CompressionMode.Compress, leaveOpen: true))
                {
                    gzip.Write(jsonBytes, 0, jsonBytes.Length);
                }

                compressedBytes = output.ToArray();
            }

            return ShareCodePrefix + Convert.ToBase64String(compressedBytes);
        }

        public static RemoteModpackResult DecodeShareCode(string shareCode)
        {
            if (string.IsNullOrWhiteSpace(shareCode))
            {
                return new RemoteModpackResult
                {
                    Succeeded = false,
                    ErrorMessage = "Share code is empty."
                };
            }

            string trimmed = shareCode.Trim();
            if (!trimmed.StartsWith(ShareCodePrefix, StringComparison.Ordinal))
            {
                return new RemoteModpackResult
                {
                    Succeeded = false,
                    ErrorMessage = "Share code must start with SGE1:."
                };
            }

            string base64Part = trimmed.Substring(ShareCodePrefix.Length).Trim();
            byte[] compressedBytes;
            try
            {
                compressedBytes = Convert.FromBase64String(base64Part);
            }
            catch (Exception ex)
            {
                return new RemoteModpackResult
                {
                    Succeeded = false,
                    ErrorMessage = "Invalid base64 in share code: " + ex.Message
                };
            }

            string json;
            try
            {
                using (var input = new MemoryStream(compressedBytes))
                using (var gzip = new GZipStream(input, CompressionMode.Decompress))
                using (var decompressed = new MemoryStream())
                {
                    var buffer = new byte[8192];
                    int totalRead = 0;
                    int bytesRead;
                    while ((bytesRead = gzip.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        totalRead += bytesRead;
                        if (totalRead > MaxDecompressedShareCodeBytes)
                        {
                            return new RemoteModpackResult
                            {
                                Succeeded = false,
                                ErrorMessage = "Share code payload exceeds maximum allowed size."
                            };
                        }

                        decompressed.Write(buffer, 0, bytesRead);
                    }

                    json = Utf8NoBom.GetString(decompressed.ToArray());
                }
            }
            catch (Exception ex)
            {
                return new RemoteModpackResult
                {
                    Succeeded = false,
                    ErrorMessage = "Failed to decompress share code: " + ex.Message
                };
            }

            JsonObject root;
            try
            {
                root = JsonValue.Parse(json) as JsonObject;
            }
            catch (Exception ex)
            {
                return new RemoteModpackResult
                {
                    Succeeded = false,
                    ErrorMessage = "Invalid modpack JSON inside share code: " + ex.Message
                };
            }

            if (root == null)
            {
                return new RemoteModpackResult
                {
                    Succeeded = false,
                    ErrorMessage = "Modpack share code JSON root must be an object."
                };
            }

            int schemaVersion = root["schemaVersion"] != null ? root["schemaVersion"].ToInt32() : 1;
            if (schemaVersion > 1)
            {
                return new RemoteModpackResult
                {
                    Succeeded = false,
                    ErrorMessage = "Unsupported modpack schema version: " + schemaVersion.ToString(CultureInfo.InvariantCulture) + "."
                };
            }

            ulong appId = ParseAppId(root["appId"]);
            string rawGameName = GetJsonString(root, "gameName");
            string gameName = string.IsNullOrWhiteSpace(rawGameName)
                ? DefaultGameName(appId)
                : rawGameName.Trim();

            List<GameModEntry> mods = NormalizeMods(ParseModsArray(root["mods"] as JsonArray));
            string hash = ComputeModpackHash(appId, mods);

            return new RemoteModpackResult
            {
                Succeeded = true,
                AppId = appId,
                GameName = gameName,
                Hash = hash,
                ShareCode = trimmed,
                Mods = mods
            };
        }

        public async Task<FriendHubHealthResult> CheckHubHealthAsync(
            string hubUrl,
            string adminToken = null,
            CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();

            string baseUrl = NormalizeHubBaseUrl(hubUrl);
            if (string.IsNullOrEmpty(baseUrl))
            {
                return new FriendHubHealthResult
                {
                    Reachable = false,
                    ErrorMessage = "Friend Hub URL is empty or invalid."
                };
            }

            string url = baseUrl + "/api/health";
            try
            {
                using (var request = new HttpRequestMessage(HttpMethod.Get, url))
                {
                    ApplyAdminTokenHeader(request, adminToken);
                    using (HttpResponseMessage response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false))
                    {
                        string body = response.Content != null
                            ? await response.Content.ReadAsStringAsync().ConfigureAwait(false)
                            : string.Empty;

                        JsonObject root = TryParseJsonObject(body);
                        if (!response.IsSuccessStatusCode)
                        {
                            return new FriendHubHealthResult
                            {
                                Reachable = false,
                                ErrorMessage = ExtractErrorMessage(root, response)
                            };
                        }

                        if (root == null)
                        {
                            return new FriendHubHealthResult
                            {
                                Reachable = false,
                                ErrorMessage = "Friend Hub returned an invalid health response."
                            };
                        }

                        bool ok = root["ok"] == null || root["ok"].ToBoolean();
                        return new FriendHubHealthResult
                        {
                            Reachable = ok,
                            HubName = GetJsonString(root, "hubName"),
                            IsAdmin = root["isAdmin"] != null && root["isAdmin"].ToBoolean(),
                            ClientIp = GetJsonString(root, "clientIp"),
                            MemberName = GetJsonString(root, "memberName"),
                            ErrorMessage = ok ? string.Empty : ExtractErrorMessage(root, response)
                        };
                    }
                }
            }
            catch (OperationCanceledException)
            {
                if (cancellationToken.IsCancellationRequested)
                    throw;

                return new FriendHubHealthResult
                {
                    Reachable = false,
                    ErrorMessage = "Connection to Friend Hub timed out."
                };
            }
            catch (Exception ex)
            {
                return new FriendHubHealthResult
                {
                    Reachable = false,
                    ErrorMessage = ex.Message
                };
            }
        }

        public async Task<RemoteModpackResult> PushModpackToHubAsync(
            string hubUrl,
            string adminToken,
            ulong appId,
            string gameName,
            GameModsManifest manifest,
            CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();

            if (appId == 0)
            {
                return new RemoteModpackResult
                {
                    Succeeded = false,
                    ErrorMessage = "AppId must be greater than zero."
                };
            }

            if (manifest == null)
            {
                return new RemoteModpackResult
                {
                    Succeeded = false,
                    AppId = appId,
                    ErrorMessage = "Mod manifest is required."
                };
            }

            string baseUrl = NormalizeHubBaseUrl(hubUrl);
            if (string.IsNullOrEmpty(baseUrl))
            {
                return new RemoteModpackResult
                {
                    Succeeded = false,
                    AppId = appId,
                    ErrorMessage = "Friend Hub URL is empty or invalid."
                };
            }

            List<GameModEntry> normalized = NormalizeMods(manifest.Mods);
            string effectiveGameName = string.IsNullOrWhiteSpace(gameName)
                ? DefaultGameName(appId)
                : gameName.Trim();

            var payloadObj = new JsonObject();
            payloadObj["gameName"] = new JsonString(effectiveGameName);
            payloadObj["mods"] = BuildModsJsonArray(normalized);
            string payloadJson = payloadObj.ToJsonString(JsonFormatting.None);

            string url = baseUrl + "/api/modpacks/" + appId.ToString(CultureInfo.InvariantCulture);
            try
            {
                using (var request = new HttpRequestMessage(HttpMethod.Post, url))
                {
                    ApplyAdminTokenHeader(request, adminToken);
                    request.Content = new StringContent(payloadJson, Utf8NoBom, "application/json");

                    using (HttpResponseMessage response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false))
                    {
                        string body = response.Content != null
                            ? await response.Content.ReadAsStringAsync().ConfigureAwait(false)
                            : string.Empty;

                        return ParseRemoteModpackHttpResponse(appId, body, response);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                if (cancellationToken.IsCancellationRequested)
                    throw;

                return new RemoteModpackResult
                {
                    Succeeded = false,
                    AppId = appId,
                    ErrorMessage = "Timed out pushing modpack to Friend Hub."
                };
            }
            catch (Exception ex)
            {
                return new RemoteModpackResult
                {
                    Succeeded = false,
                    AppId = appId,
                    ErrorMessage = ex.Message
                };
            }
        }

        public async Task<RemoteModpackResult> FetchModpackFromHubAsync(
            string hubUrl,
            ulong appId,
            CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();

            if (appId == 0)
            {
                return new RemoteModpackResult
                {
                    Succeeded = false,
                    ErrorMessage = "AppId must be greater than zero."
                };
            }

            string baseUrl = NormalizeHubBaseUrl(hubUrl);
            if (string.IsNullOrEmpty(baseUrl))
            {
                return new RemoteModpackResult
                {
                    Succeeded = false,
                    AppId = appId,
                    ErrorMessage = "Friend Hub URL is empty or invalid."
                };
            }

            string url = baseUrl + "/api/modpacks/" + appId.ToString(CultureInfo.InvariantCulture);
            try
            {
                using (var request = new HttpRequestMessage(HttpMethod.Get, url))
                using (HttpResponseMessage response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false))
                {
                    string body = response.Content != null
                        ? await response.Content.ReadAsStringAsync().ConfigureAwait(false)
                        : string.Empty;

                    return ParseRemoteModpackHttpResponse(appId, body, response);
                }
            }
            catch (OperationCanceledException)
            {
                if (cancellationToken.IsCancellationRequested)
                    throw;

                return new RemoteModpackResult
                {
                    Succeeded = false,
                    AppId = appId,
                    ErrorMessage = "Timed out fetching modpack from Friend Hub."
                };
            }
            catch (Exception ex)
            {
                return new RemoteModpackResult
                {
                    Succeeded = false,
                    AppId = appId,
                    ErrorMessage = ex.Message
                };
            }
        }

        public async Task<ModpackApplyResult> ApplyModpackAsync(
            ulong appId,
            RemoteModpackResult remotePack,
            IProgress<string> progress = null,
            CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();

            if (appId == 0)
            {
                return new ModpackApplyResult
                {
                    Succeeded = false,
                    ErrorMessage = "AppId must be greater than zero."
                };
            }

            if (remotePack == null || !remotePack.Succeeded)
            {
                return new ModpackApplyResult
                {
                    Succeeded = false,
                    ErrorMessage = remotePack != null && !string.IsNullOrWhiteSpace(remotePack.ErrorMessage)
                        ? remotePack.ErrorMessage
                        : "A valid modpack is required."
                };
            }

            if (remotePack.AppId != 0 && remotePack.AppId != appId)
            {
                return new ModpackApplyResult
                {
                    Succeeded = false,
                    ErrorMessage = string.Format(
                        CultureInfo.InvariantCulture,
                        "Modpack is for AppId {0}, which does not match target AppId {1}.",
                        remotePack.AppId,
                        appId)
                };
            }

            List<GameModEntry> packMods = NormalizeMods(remotePack.Mods);
            int totalInPack = packMods.Count;
            int enabledCount = packMods.Count(m => m.Enabled);

            progress?.Report("Scanning installed mods...");
            GameModsManifest beforeManifest = ModStateService.ReconcileWithDisk(appId, persistIfChanged: false);
            string modsDir = ModStateService.GetModsDirectory(appId);

            var missingWorkshopIds = new List<string>();
            var missingWorkshopSet = new HashSet<string>(StringComparer.Ordinal);
            var knownTitles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var missingLocalNames = new List<string>();
            int alreadyInstalledCount = 0;

            for (int i = 0; i < packMods.Count; i++)
            {
                GameModEntry entry = packMods[i];
                if (!entry.Enabled)
                    continue;

                if (IsModPresentOnDisk(modsDir, beforeManifest.Mods, entry))
                {
                    alreadyInstalledCount++;
                    continue;
                }

                if (IsNumericId(entry.WorkshopId))
                {
                    if (missingWorkshopSet.Add(entry.WorkshopId))
                    {
                        missingWorkshopIds.Add(entry.WorkshopId);
                        if (!string.IsNullOrWhiteSpace(entry.Name))
                            knownTitles[entry.WorkshopId] = entry.Name;
                    }
                }
                else
                {
                    missingLocalNames.Add(string.IsNullOrWhiteSpace(entry.Name) ? entry.FolderName : entry.Name);
                }
            }

            int downloadedCount = 0;
            if (missingWorkshopIds.Count > 0)
            {
                progress?.Report("Checking SteamCMD...");
                bool steamCmdReady = await SteamCmd.EnsureSteamCmdInstalledAsync(progress, cancellationToken).ConfigureAwait(false);
                if (!steamCmdReady)
                {
                    return new ModpackApplyResult
                    {
                        Succeeded = false,
                        TotalModsInPack = totalInPack,
                        EnabledModsCount = enabledCount,
                        AlreadyInstalledCount = alreadyInstalledCount,
                        ErrorMessage = "Failed to install or initialize SteamCMD."
                    };
                }

                var request = new WorkshopDownloadRequest
                {
                    AppId = appId,
                    WorkshopIds = missingWorkshopIds,
                    LoginMode = SteamCmdLoginMode.Anonymous,
                    DestinationModsDirectory = modsDir,
                    KnownTitles = knownTitles
                };

                IProgress<WorkshopDownloadProgress> dlProgress = new Progress<WorkshopDownloadProgress>(p =>
                {
                    if (p != null && !string.IsNullOrWhiteSpace(p.StatusMessage))
                        progress?.Report(p.StatusMessage);
                });

                WorkshopDownloadResult dlResult = await SteamCmd.DownloadWorkshopItemsAsync(
                    request,
                    dlProgress,
                    steamGuardCodeProvider: null,
                    cancellationToken: cancellationToken).ConfigureAwait(false);

                downloadedCount = dlResult != null ? dlResult.SucceededWorkshopIds.Count : 0;
                if (dlResult == null || !dlResult.Succeeded)
                {
                    string dlError = dlResult != null && !string.IsNullOrWhiteSpace(dlResult.ErrorMessage)
                        ? dlResult.ErrorMessage
                        : "One or more Workshop mod downloads failed.";
                    if (dlResult != null && dlResult.RequiresAccountLogin)
                        dlError += " (Steam Account login may be required via the Workshop tab.)";

                    return new ModpackApplyResult
                    {
                        Succeeded = false,
                        TotalModsInPack = totalInPack,
                        EnabledModsCount = enabledCount,
                        DownloadedCount = downloadedCount,
                        AlreadyInstalledCount = alreadyInstalledCount,
                        ErrorMessage = dlError
                    };
                }
            }

            progress?.Report("Applying mod load order...");
            GameModsManifest afterDisk = ModStateService.ReconcileWithDisk(appId, persistIfChanged: false);
            List<GameModEntry> appliedMods = MergeAndOrderManifest(afterDisk.Mods, packMods, knownTitles);
            afterDisk.Mods = appliedMods;
            ModStateService.SaveManifest(appId, afterDisk);

            bool paradoxSynced = false;
            if (WorkshopConstants.IsSupportedParadoxGame(appId))
            {
                progress?.Report("Syncing Paradox mod configuration...");
                ParadoxModSyncResult syncResult = ParadoxSync.SyncMods(appId);
                paradoxSynced = syncResult != null && syncResult.Succeeded;
                if (!paradoxSynced)
                {
                    return new ModpackApplyResult
                    {
                        Succeeded = false,
                        TotalModsInPack = totalInPack,
                        EnabledModsCount = enabledCount,
                        DownloadedCount = downloadedCount,
                        AlreadyInstalledCount = alreadyInstalledCount,
                        ParadoxSynced = false,
                        ErrorMessage = syncResult != null && !string.IsNullOrWhiteSpace(syncResult.ErrorMessage)
                            ? "Mods applied, but Paradox sync failed: " + syncResult.ErrorMessage
                            : "Mods applied, but Paradox sync failed."
                    };
                }
            }

            var summary = new StringBuilder();
            summary.AppendFormat(
                CultureInfo.InvariantCulture,
                "Applied modpack: {0} enabled ({1} downloaded, {2} already installed)",
                enabledCount,
                downloadedCount,
                alreadyInstalledCount);

            if (paradoxSynced)
                summary.Append("; Paradox load order synced");

            if (missingLocalNames.Count > 0)
            {
                summary.AppendFormat(
                    CultureInfo.InvariantCulture,
                    "; {0} local mod(s) missing on disk",
                    missingLocalNames.Count);
            }

            summary.Append('.');

            _logService?.LogMessage(summary.ToString());

            return new ModpackApplyResult
            {
                Succeeded = true,
                TotalModsInPack = totalInPack,
                EnabledModsCount = enabledCount,
                DownloadedCount = downloadedCount,
                AlreadyInstalledCount = alreadyInstalledCount,
                ParadoxSynced = paradoxSynced,
                SummaryMessage = summary.ToString()
            };
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                _httpClient?.Dispose();
                _disposed = true;
            }
        }

        internal static List<GameModEntry> NormalizeMods(IEnumerable<GameModEntry> mods)
        {
            var result = new List<GameModEntry>();
            if (mods == null)
                return result;

            var indexed = new List<Tuple<int, int, GameModEntry>>();
            int sourceIndex = 0;
            foreach (GameModEntry item in mods)
            {
                if (item != null)
                    indexed.Add(Tuple.Create(item.LoadOrder, sourceIndex, item));
                sourceIndex++;
            }

            indexed.Sort((a, b) =>
            {
                int cmp = a.Item1.CompareTo(b.Item1);
                return cmp != 0 ? cmp : a.Item2.CompareTo(b.Item2);
            });

            for (int i = 0; i < indexed.Count; i++)
            {
                GameModEntry raw = indexed[i].Item3;
                string workshopId = raw.WorkshopId != null ? raw.WorkshopId.Trim() : string.Empty;
                string folderName = raw.FolderName != null ? raw.FolderName.Trim() : string.Empty;
                if (string.IsNullOrEmpty(folderName))
                    folderName = workshopId;
                if (string.IsNullOrEmpty(folderName) && string.IsNullOrEmpty(workshopId))
                    continue;

                string name = !string.IsNullOrWhiteSpace(raw.Name) ? raw.Name.Trim() : folderName;
                string source = !string.IsNullOrWhiteSpace(raw.Source)
                    ? raw.Source.Trim()
                    : (IsNumericId(workshopId) ? WorkshopConstants.ModSourceWorkshop : WorkshopConstants.ModSourceLocal);

                result.Add(new GameModEntry
                {
                    ModId = string.IsNullOrWhiteSpace(raw.ModId) ? folderName : raw.ModId.Trim(),
                    FolderName = folderName,
                    Name = name,
                    WorkshopId = workshopId,
                    Enabled = raw.Enabled,
                    LoadOrder = result.Count,
                    LastUpdatedUtc = raw.LastUpdatedUtc ?? string.Empty,
                    Source = source
                });
            }

            return result;
        }

        private static List<GameModEntry> MergeAndOrderManifest(
            IList<GameModEntry> diskEntries,
            IList<GameModEntry> packEntries,
            IDictionary<string, string> knownTitles)
        {
            var remaining = new List<GameModEntry>(diskEntries ?? Array.Empty<GameModEntry>());
            var byFolder = new Dictionary<string, GameModEntry>(StringComparer.OrdinalIgnoreCase);
            var byWorkshopId = new Dictionary<string, GameModEntry>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < remaining.Count; i++)
            {
                GameModEntry entry = remaining[i];
                if (entry == null)
                    continue;

                if (!string.IsNullOrWhiteSpace(entry.FolderName) && !byFolder.ContainsKey(entry.FolderName))
                    byFolder[entry.FolderName] = entry;
                if (!string.IsNullOrWhiteSpace(entry.WorkshopId) && !byWorkshopId.ContainsKey(entry.WorkshopId))
                    byWorkshopId[entry.WorkshopId] = entry;
            }

            var consumed = new HashSet<GameModEntry>();
            var finalMods = new List<GameModEntry>();

            for (int i = 0; i < packEntries.Count; i++)
            {
                GameModEntry packEntry = packEntries[i];
                if (packEntry == null)
                    continue;

                GameModEntry matched = null;
                if (!string.IsNullOrWhiteSpace(packEntry.FolderName))
                    byFolder.TryGetValue(packEntry.FolderName, out matched);

                if (matched == null && !string.IsNullOrWhiteSpace(packEntry.WorkshopId))
                    byWorkshopId.TryGetValue(packEntry.WorkshopId, out matched);

                if (matched == null || !consumed.Add(matched))
                    continue;

                matched.Enabled = packEntry.Enabled;
                matched.LoadOrder = finalMods.Count;

                if (string.IsNullOrWhiteSpace(matched.WorkshopId) && !string.IsNullOrWhiteSpace(packEntry.WorkshopId))
                    matched.WorkshopId = packEntry.WorkshopId;

                if (string.IsNullOrWhiteSpace(matched.Name)
                    || string.Equals(matched.Name, matched.FolderName, StringComparison.OrdinalIgnoreCase))
                {
                    string preferredName = packEntry.Name;
                    if (string.IsNullOrWhiteSpace(preferredName)
                        && knownTitles != null
                        && !string.IsNullOrWhiteSpace(matched.WorkshopId))
                    {
                        knownTitles.TryGetValue(matched.WorkshopId, out preferredName);
                    }

                    if (!string.IsNullOrWhiteSpace(preferredName))
                        matched.Name = preferredName.Trim();
                }

                finalMods.Add(matched);
            }

            // Extra local mods not present in the modpack remain installed at the end, disabled.
            for (int i = 0; i < remaining.Count; i++)
            {
                GameModEntry extra = remaining[i];
                if (extra == null || consumed.Contains(extra))
                    continue;

                extra.Enabled = false;
                extra.LoadOrder = finalMods.Count;
                finalMods.Add(extra);
            }

            return finalMods;
        }

        private static bool IsModPresentOnDisk(
            string modsDir,
            IList<GameModEntry> diskEntries,
            GameModEntry packEntry)
        {
            if (!string.IsNullOrWhiteSpace(packEntry.FolderName)
                && Directory.Exists(Path.Combine(modsDir, packEntry.FolderName)))
            {
                return true;
            }

            if (!string.IsNullOrWhiteSpace(packEntry.WorkshopId)
                && Directory.Exists(Path.Combine(modsDir, packEntry.WorkshopId)))
            {
                return true;
            }

            if (diskEntries != null)
            {
                for (int i = 0; i < diskEntries.Count; i++)
                {
                    GameModEntry local = diskEntries[i];
                    if (local == null)
                        continue;

                    if (!string.IsNullOrWhiteSpace(packEntry.FolderName)
                        && string.Equals(local.FolderName, packEntry.FolderName, StringComparison.OrdinalIgnoreCase))
                        return true;

                    if (!string.IsNullOrWhiteSpace(packEntry.WorkshopId)
                        && string.Equals(local.WorkshopId, packEntry.WorkshopId, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }

            return false;
        }

        private static RemoteModpackResult ParseRemoteModpackHttpResponse(
            ulong requestedAppId,
            string body,
            HttpResponseMessage response)
        {
            JsonObject root = TryParseJsonObject(body);
            if (!response.IsSuccessStatusCode)
            {
                return new RemoteModpackResult
                {
                    Succeeded = false,
                    AppId = requestedAppId,
                    ErrorMessage = ExtractErrorMessage(root, response)
                };
            }

            if (root == null)
            {
                return new RemoteModpackResult
                {
                    Succeeded = false,
                    AppId = requestedAppId,
                    ErrorMessage = "Friend Hub returned an invalid modpack JSON response."
                };
            }

            ulong appId = ParseAppId(root["appId"]);
            if (appId == 0)
                appId = requestedAppId;

            string rawGameName = GetJsonString(root, "gameName");
            string gameName = string.IsNullOrWhiteSpace(rawGameName)
                ? DefaultGameName(appId)
                : rawGameName.Trim();

            List<GameModEntry> mods = NormalizeMods(ParseModsArray(root["mods"] as JsonArray));
            string hash = GetJsonString(root, "hash");
            if (string.IsNullOrWhiteSpace(hash))
                hash = ComputeModpackHash(appId, mods);

            string shareCode = GetJsonString(root, "shareCode");
            if (string.IsNullOrWhiteSpace(shareCode))
                shareCode = EncodeShareCode(appId, gameName, mods);

            return new RemoteModpackResult
            {
                Succeeded = true,
                AppId = appId,
                GameName = gameName,
                UpdatedAtUtc = GetJsonString(root, "updatedAtUtc"),
                Hash = hash,
                ShareCode = shareCode,
                Mods = mods
            };
        }

        private static JsonArray BuildModsJsonArray(IList<GameModEntry> mods)
        {
            var array = new JsonArray();
            if (mods == null)
                return array;

            for (int i = 0; i < mods.Count; i++)
            {
                GameModEntry entry = mods[i];
                if (entry == null)
                    continue;

                var obj = new JsonObject();
                obj["workshopId"] = new JsonString(entry.WorkshopId ?? string.Empty);
                obj["folderName"] = new JsonString(entry.FolderName ?? string.Empty);
                obj["name"] = new JsonString(entry.Name ?? string.Empty);
                obj["enabled"] = new JsonBool(entry.Enabled);
                obj["loadOrder"] = new JsonNumber(entry.LoadOrder);
                obj["source"] = new JsonString(string.IsNullOrWhiteSpace(entry.Source)
                    ? WorkshopConstants.ModSourceLocal
                    : entry.Source);
                array.Add(obj);
            }

            return array;
        }

        private static List<GameModEntry> ParseModsArray(JsonArray modsArray)
        {
            var result = new List<GameModEntry>();
            if (modsArray == null)
                return result;

            foreach (JsonValue item in modsArray)
            {
                JsonObject obj = item as JsonObject;
                if (obj == null)
                    continue;

                string workshopId = GetJsonString(obj, "workshopId");
                string folderName = GetJsonString(obj, "folderName");
                string name = GetJsonString(obj, "name");
                string source = GetJsonString(obj, "source");
                bool enabled = obj["enabled"] == null || obj["enabled"].ToBoolean();
                int loadOrder = obj["loadOrder"] != null ? obj["loadOrder"].ToInt32() : result.Count;

                result.Add(new GameModEntry
                {
                    ModId = string.IsNullOrWhiteSpace(folderName) ? workshopId : folderName,
                    WorkshopId = workshopId,
                    FolderName = folderName,
                    Name = name,
                    Enabled = enabled,
                    LoadOrder = loadOrder,
                    Source = source
                });
            }

            return result;
        }

        private static void ApplyAdminTokenHeader(HttpRequestMessage request, string adminToken)
        {
            // Never log adminToken.
            if (request == null || string.IsNullOrWhiteSpace(adminToken))
                return;

            request.Headers.TryAddWithoutValidation(AdminTokenHeaderName, adminToken.Trim());
        }

        private static JsonObject TryParseJsonObject(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return null;

            try
            {
                return JsonValue.Parse(json) as JsonObject;
            }
            catch
            {
                return null;
            }
        }

        private static string ExtractErrorMessage(JsonObject root, HttpResponseMessage response)
        {
            string jsonError = GetJsonString(root, "error");
            if (!string.IsNullOrWhiteSpace(jsonError))
                return jsonError.Trim();

            if (response != null)
            {
                return string.Format(
                    CultureInfo.InvariantCulture,
                    "HTTP {0} ({1})",
                    (int)response.StatusCode,
                    response.ReasonPhrase ?? response.StatusCode.ToString());
            }

            return "Request failed.";
        }

        private static string GetJsonString(JsonObject obj, string key)
        {
            if (obj == null || string.IsNullOrEmpty(key))
                return string.Empty;

            JsonValue token = obj[key];
            if (token == null || token.Kind == JsonValueKind.Null)
                return string.Empty;

            return token.ToString() ?? string.Empty;
        }

        private static ulong ParseAppId(JsonValue token)
        {
            if (token == null || token.Kind == JsonValueKind.Null)
                return 0UL;

            long raw;
            if (token.TryGetInt64(out raw) && raw > 0)
                return (ulong)raw;

            ulong parsed;
            if (ulong.TryParse(token.ToString().Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out parsed))
                return parsed;

            return 0UL;
        }

        private static string DefaultGameName(ulong appId)
        {
            ParadoxGameSpec spec = WorkshopConstants.FindParadoxGame(appId);
            if (spec != null && !string.IsNullOrWhiteSpace(spec.DisplayName))
                return spec.DisplayName;

            return appId > 0
                ? "App " + appId.ToString(CultureInfo.InvariantCulture)
                : string.Empty;
        }

        private static bool IsNumericId(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return false;

            string trimmed = value.Trim();
            for (int i = 0; i < trimmed.Length; i++)
            {
                if (trimmed[i] < '0' || trimmed[i] > '9')
                    return false;
            }

            ulong numeric;
            return ulong.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out numeric) && numeric > 0;
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(ModpackSyncService));
        }
    }
}
