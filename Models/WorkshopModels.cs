using System;
using System.Collections.Generic;
using System.IO;
using SmartGoldbergEmu.Constants;

namespace SmartGoldbergEmu.Models
{
    public enum WorkshopSortOrder
    {
        Trend = 0,
        MostSubscribed = 1,
        MostRecent = 2
    }

    public enum SteamCmdLoginMode
    {
        Anonymous = 0,
        Account = 1
    }

    public sealed class ParadoxGameSpec
    {
        public ParadoxGameSpec(ulong appId, string displayName, string documentsSubfolderName)
        {
            AppId = appId;
            DisplayName = displayName ?? string.Empty;
            DocumentsSubfolderName = documentsSubfolderName ?? string.Empty;
        }

        public ulong AppId { get; }
        public string DisplayName { get; }
        public string DocumentsSubfolderName { get; }

        public string GetUserDataDirectory(string documentsRootOverride = null)
        {
            string documentsRoot = !string.IsNullOrWhiteSpace(documentsRootOverride)
                ? documentsRootOverride
                : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

            return Path.Combine(
                documentsRoot,
                WorkshopConstants.ParadoxInteractiveFolderName,
                DocumentsSubfolderName);
        }
    }

    public sealed class WorkshopSearchItem
    {
        public string WorkshopId { get; set; } = string.Empty;
        public ulong AppId { get; set; }
        public string Title { get; set; } = string.Empty;
        public string Author { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string PreviewUrl { get; set; } = string.Empty;
        public long FileSizeBytes { get; set; }
        public long Subscriptions { get; set; }
        public long TimeUpdatedUnix { get; set; }
        public bool IsCollection { get; set; }

        public string WorkshopUrl =>
            string.IsNullOrWhiteSpace(WorkshopId)
                ? string.Empty
                : WorkshopConstants.SteamWorkshopItemBaseUrl + WorkshopId;
    }

    public sealed class WorkshopSearchPage
    {
        public ulong AppId { get; set; }
        public string Query { get; set; } = string.Empty;
        public WorkshopSortOrder Sort { get; set; }
        public int Page { get; set; } = 1;
        public bool HasNextPage { get; set; }
        public int TotalCount { get; set; }
        public List<WorkshopSearchItem> Items { get; set; } = new List<WorkshopSearchItem>();
    }

    public sealed class WorkshopDownloadRequest
    {
        public ulong AppId { get; set; }
        public List<string> WorkshopIds { get; set; } = new List<string>();
        public SteamCmdLoginMode LoginMode { get; set; } = SteamCmdLoginMode.Anonymous;
        public string Username { get; set; } = string.Empty;
        public string Password { get; set; } = string.Empty;
        public string DestinationModsDirectory { get; set; }
        public Dictionary<string, string> KnownTitles { get; set; } =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    public sealed class WorkshopDownloadProgress
    {
        public string CurrentWorkshopId { get; set; } = string.Empty;
        public int CompletedCount { get; set; }
        public int TotalCount { get; set; }
        public int Percent { get; set; }
        public string StatusMessage { get; set; } = string.Empty;
        public string LogLine { get; set; } = string.Empty;
    }

    public sealed class WorkshopDownloadItemResult
    {
        public string WorkshopId { get; set; } = string.Empty;
        public bool Succeeded { get; set; }
        public string InstalledPath { get; set; } = string.Empty;
        public string ErrorMessage { get; set; } = string.Empty;
        public bool RequiresAccountLogin { get; set; }
    }

    public sealed class WorkshopDownloadResult
    {
        public bool Succeeded { get; set; }
        public bool RequiresAccountLogin { get; set; }
        public string ErrorMessage { get; set; } = string.Empty;
        public List<WorkshopDownloadItemResult> Items { get; set; } = new List<WorkshopDownloadItemResult>();
        public List<string> SucceededWorkshopIds { get; set; } = new List<string>();
        public List<string> FailedWorkshopIds { get; set; } = new List<string>();
    }

    public sealed class GameModEntry
    {
        public string ModId { get; set; } = string.Empty;
        public string FolderName { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string WorkshopId { get; set; } = string.Empty;
        public bool Enabled { get; set; }
        public int LoadOrder { get; set; }
        public string LastUpdatedUtc { get; set; } = string.Empty;
        public string Source { get; set; } = WorkshopConstants.ModSourceLocal;
    }

    public sealed class GameModsManifest
    {
        public int SchemaVersion { get; set; } = 1;
        public ulong AppId { get; set; }
        public List<GameModEntry> Mods { get; set; } = new List<GameModEntry>();
    }

    public sealed class ParadoxModSyncResult
    {
        public bool Succeeded { get; set; }
        public bool IsSupportedParadoxGame { get; set; }
        public string GameDisplayName { get; set; } = string.Empty;
        public string ParadoxUserDataDirectory { get; set; } = string.Empty;
        public string DlcLoadJsonPath { get; set; } = string.Empty;
        public int SyncedModCount { get; set; }
        public int RemovedStaleDescriptorCount { get; set; }
        public List<string> GeneratedDescriptorFiles { get; set; } = new List<string>();
        public List<string> Warnings { get; set; } = new List<string>();
        public string ErrorMessage { get; set; } = string.Empty;
    }
}
