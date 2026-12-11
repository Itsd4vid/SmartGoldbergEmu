using System;
using System.Collections.Generic;
using System.IO;
using SmartGoldbergEmu.Models;

namespace SmartGoldbergEmu.Constants
{
    public static class WorkshopConstants
    {
        // Kept outside legacy tools\ (startup migration removes legacy tools\ beside the launcher).
        public const string WorkshopRootFolderName = "workshop";
        public const string SteamCmdFolderName = "steamcmd";
        public const string SteamCmdExecutableFileName = "steamcmd.exe";
        public const string SteamCmdZipFileName = "steamcmd.zip";
        public const string SteamCmdDownloadUrl = "https://steamcdn-a.akamaihd.net/client/installer/steamcmd.zip";

        public const string WorkshopModsManifestFileName = "workshop_mods.json";

        public const string SteamCmdSteamAppsFolderName = "steamapps";
        public const string SteamCmdWorkshopFolderName = "workshop";
        public const string SteamCmdContentFolderName = "content";

        public const string SteamWorkshopBrowseBaseUrl = "https://steamcommunity.com/workshop/browse/";
        public const string SteamWorkshopItemBaseUrl = "https://steamcommunity.com/sharedfiles/filedetails/?id=";
        public const string SteamPublishedFileDetailsUrl = "https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/";
        public const string SteamCollectionDetailsUrl = "https://api.steampowered.com/ISteamRemoteStorage/GetCollectionDetails/v1/";

        public const string ParadoxInteractiveFolderName = "Paradox Interactive";
        public const string ParadoxModsFolderName = "mod";
        public const string ParadoxDlcLoadFileName = "dlc_load.json";
        public const string ParadoxDescriptorFileName = "descriptor.mod";
        public const string SgeModDescriptorPrefix = "sge_";
        public const string ModDescriptorExtension = ".mod";

        public const string ModSourceWorkshop = "workshop";
        public const string ModSourceLocal = "local";

        public const ulong StellarisAppId = 281990UL;
        public const ulong HeartsOfIron4AppId = 394360UL;
        public const ulong EuropaUniversalis4AppId = 236850UL;
        public const ulong CrusaderKings3AppId = 1158310UL;
        public const ulong Victoria3AppId = 529340UL;

        private static readonly IReadOnlyList<ParadoxGameSpec> _supportedParadoxGames = new List<ParadoxGameSpec>
        {
            new ParadoxGameSpec(StellarisAppId, "Stellaris", "Stellaris"),
            new ParadoxGameSpec(HeartsOfIron4AppId, "Hearts of Iron IV", "Hearts of Iron IV"),
            new ParadoxGameSpec(EuropaUniversalis4AppId, "Europa Universalis IV", "Europa Universalis IV"),
            new ParadoxGameSpec(CrusaderKings3AppId, "Crusader Kings III", "Crusader Kings III"),
            new ParadoxGameSpec(Victoria3AppId, "Victoria 3", "Victoria 3")
        }.AsReadOnly();

        public static IReadOnlyList<ParadoxGameSpec> SupportedParadoxGames => _supportedParadoxGames;

        public static string WorkshopRootDirectory =>
            Path.Combine(PathConstants.AppBaseDirectory, WorkshopRootFolderName);

        public static string SteamCmdDirectory =>
            Path.Combine(WorkshopRootDirectory, SteamCmdFolderName);

        public static string SteamCmdExecutablePath =>
            Path.Combine(SteamCmdDirectory, SteamCmdExecutableFileName);

        public static string GetSteamCmdWorkshopContentDirectory(string steamCmdDirectory, ulong appId, string workshopId)
        {
            string baseDir = string.IsNullOrWhiteSpace(steamCmdDirectory) ? SteamCmdDirectory : steamCmdDirectory;
            return Path.Combine(
                baseDir,
                SteamCmdSteamAppsFolderName,
                SteamCmdWorkshopFolderName,
                SteamCmdContentFolderName,
                appId.ToString(),
                workshopId ?? string.Empty);
        }

        public static string GetGameModsManifestPath(ulong appId)
        {
            return Path.Combine(PathConstants.GetGameFolder(appId), WorkshopModsManifestFileName);
        }

        public static string GetGameModsManifestPath(string gamesDirectoryRoot, ulong appId)
        {
            string root = string.IsNullOrWhiteSpace(gamesDirectoryRoot) ? PathConstants.GamesDirectory : gamesDirectoryRoot;
            return Path.Combine(PathConstants.CombineGameFolder(root, appId.ToString()), WorkshopModsManifestFileName);
        }

        public static string GetGameModsDirectory(ulong appId)
        {
            return Path.Combine(
                PathConstants.GetGameSteamSettingsPath(appId),
                PathConstants.GoldbergSteamSettingsModsFolderName);
        }

        public static string GetGameModsDirectory(string gamesDirectoryRoot, ulong appId)
        {
            string root = string.IsNullOrWhiteSpace(gamesDirectoryRoot) ? PathConstants.GamesDirectory : gamesDirectoryRoot;
            return Path.Combine(
                PathConstants.CombineGameSteamSettingsDirectory(root, appId.ToString()),
                PathConstants.GoldbergSteamSettingsModsFolderName);
        }

        public static ParadoxGameSpec FindParadoxGame(ulong appId)
        {
            for (int i = 0; i < _supportedParadoxGames.Count; i++)
            {
                if (_supportedParadoxGames[i].AppId == appId)
                    return _supportedParadoxGames[i];
            }

            return null;
        }

        public static bool IsSupportedParadoxGame(ulong appId)
        {
            return FindParadoxGame(appId) != null;
        }
    }
}
