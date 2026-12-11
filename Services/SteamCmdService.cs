using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using SmartGoldbergEmu.Abstractions;
using SmartGoldbergEmu.Constants;
using SmartGoldbergEmu.Models;

namespace SmartGoldbergEmu.Services
{
    public sealed class SteamCmdService
    {
        private const int AnonymousBatchSize = 25;

        private static readonly Regex DigitsOnlyRegex = new Regex(
            @"^\d+$",
            RegexOptions.Compiled);

        private static readonly Regex DownloadingItemRegex = new Regex(
            @"Downloading\s+item\s+(\d+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex DownloadSuccessPathRegex = new Regex(
            @"Success\.\s+Downloaded\s+item\s+(\d+)\s+to\s+""([^""]+)""",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex DownloadSuccessIdRegex = new Regex(
            @"Success\.\s+Downloaded\s+item\s+(\d+)\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex DownloadFailedRegex = new Regex(
            @"ERROR!\s+Download\s+item\s+(\d+)\s+failed\s*\(([^)]+)\)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly TimeSpan PromptWaitTimeout = TimeSpan.FromMinutes(2);
        private static readonly TimeSpan LoginWaitTimeout = TimeSpan.FromMinutes(3);
        private static readonly TimeSpan ItemDownloadTimeout = TimeSpan.FromMinutes(30);
        private static readonly TimeSpan SelfUpdateTimeout = TimeSpan.FromMinutes(5);

        private readonly ILogService _logService;

        public SteamCmdService(ILogService logService = null, string steamCmdDirectoryOverride = null)
        {
            _logService = logService;
            SteamCmdDirectory = !string.IsNullOrWhiteSpace(steamCmdDirectoryOverride)
                ? steamCmdDirectoryOverride
                : WorkshopConstants.SteamCmdDirectory;
            SteamCmdExecutablePath = Path.Combine(SteamCmdDirectory, WorkshopConstants.SteamCmdExecutableFileName);
        }

        public string SteamCmdDirectory { get; }

        public string SteamCmdExecutablePath { get; }

        public bool IsSteamCmdInstalled()
        {
            return File.Exists(SteamCmdExecutablePath);
        }

        public async Task<bool> EnsureSteamCmdInstalledAsync(
            IProgress<string> progress = null,
            CancellationToken cancellationToken = default)
        {
            bool freshlyExtracted = false;

            if (!IsSteamCmdInstalled())
            {
                Directory.CreateDirectory(SteamCmdDirectory);
                string zipPath = Path.Combine(SteamCmdDirectory, WorkshopConstants.SteamCmdZipFileName);

                try
                {
                    progress?.Report("Downloading SteamCMD...");
                    using (IHttpService http = HttpServiceFactory.Create(TimeSpan.FromMinutes(5)))
                    {
                        await http.DownloadFileAsync(
                            WorkshopConstants.SteamCmdDownloadUrl,
                            zipPath,
                            (received, total) =>
                            {
                                if (total > 0)
                                {
                                    int pct = (int)Math.Min(100L, (received * 100L) / total);
                                    progress?.Report("Downloading SteamCMD... " + pct.ToString(CultureInfo.InvariantCulture) + "%");
                                }
                                else if (received > 0)
                                {
                                    progress?.Report("Downloading SteamCMD... " + (received / 1024L).ToString(CultureInfo.InvariantCulture) + " KB");
                                }
                            },
                            cancellationToken).ConfigureAwait(false);
                    }

                    progress?.Report("Extracting SteamCMD...");
                    await Task.Run(() =>
                    {
                        SmartGoldbergEmu.ExtractKit.ExtractKit.ExtractAll(
                            zipPath,
                            SteamCmdDirectory,
                            cancellationCheck: () => cancellationToken.IsCancellationRequested);
                    }, cancellationToken).ConfigureAwait(false);

                    freshlyExtracted = true;
                }
                finally
                {
                    try
                    {
                        if (File.Exists(zipPath))
                            File.Delete(zipPath);
                    }
                    catch
                    {
                    }
                }
            }

            if (!IsSteamCmdInstalled())
                return false;

            // Run initial self-update bootstrap once when SteamCMD has not unpacked its runtime package yet.
            string packageDir = Path.Combine(SteamCmdDirectory, "package");
            if (freshlyExtracted || !Directory.Exists(packageDir))
            {
                progress?.Report("Initializing SteamCMD (first-time self-update)...");
                await RunSteamCmdBootstrapUpdateAsync(progress, cancellationToken).ConfigureAwait(false);
            }

            return IsSteamCmdInstalled();
        }

        public async Task<bool> UpdateSteamCmdAsync(
            IProgress<string> progress = null,
            CancellationToken cancellationToken = default)
        {
            bool existed = IsSteamCmdInstalled();
            if (!existed)
                return await EnsureSteamCmdInstalledAsync(progress, cancellationToken).ConfigureAwait(false);

            progress?.Report("Updating SteamCMD...");
            await RunSteamCmdBootstrapUpdateAsync(progress, cancellationToken).ConfigureAwait(false);
            return IsSteamCmdInstalled();
        }

        public async Task<WorkshopDownloadResult> DownloadWorkshopItemsAsync(
            WorkshopDownloadRequest request,
            IProgress<WorkshopDownloadProgress> progress = null,
            Func<string, CancellationToken, Task<string>> steamGuardCodeProvider = null,
            CancellationToken cancellationToken = default)
        {
            var result = new WorkshopDownloadResult();
            if (request == null)
            {
                result.ErrorMessage = "Download request is required.";
                return result;
            }

            if (request.AppId == 0)
            {
                result.ErrorMessage = "A valid Steam AppId is required.";
                return result;
            }

            var workshopIds = new List<string>();
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            if (request.WorkshopIds != null)
            {
                for (int i = 0; i < request.WorkshopIds.Count; i++)
                {
                    string raw = request.WorkshopIds[i] == null ? string.Empty : request.WorkshopIds[i].Trim();
                    if (DigitsOnlyRegex.IsMatch(raw) && seenIds.Add(raw))
                        workshopIds.Add(raw);
                }
            }

            if (workshopIds.Count == 0)
            {
                result.ErrorMessage = "At least one valid numeric Workshop item ID is required.";
                return result;
            }

            if (request.LoginMode == SteamCmdLoginMode.Account && string.IsNullOrWhiteSpace(request.Username))
            {
                result.ErrorMessage = "Steam username is required when using Steam Account login.";
                return result;
            }

            string destinationModsDir = !string.IsNullOrWhiteSpace(request.DestinationModsDirectory)
                ? request.DestinationModsDirectory
                : WorkshopConstants.GetGameModsDirectory(request.AppId);
            Directory.CreateDirectory(destinationModsDir);

            if (!IsSteamCmdInstalled())
            {
                ReportProgress(progress, string.Empty, 0, workshopIds.Count, 0, "Installing SteamCMD...", "SteamCMD not found; downloading...");
                var installProgress = new Progress<string>(msg =>
                    ReportProgress(progress, string.Empty, 0, workshopIds.Count, 0, msg, msg));

                bool installed = await EnsureSteamCmdInstalledAsync(installProgress, cancellationToken).ConfigureAwait(false);
                if (!installed)
                {
                    result.ErrorMessage = "Failed to install SteamCMD into " + SteamCmdDirectory;
                    return result;
                }
            }

            if (request.LoginMode == SteamCmdLoginMode.Anonymous)
            {
                await DownloadAnonymousItemsAsync(
                    request,
                    workshopIds,
                    destinationModsDir,
                    progress,
                    result,
                    cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await DownloadWithInteractiveSessionAsync(
                    request,
                    workshopIds,
                    destinationModsDir,
                    progress,
                    steamGuardCodeProvider,
                    result,
                    cancellationToken).ConfigureAwait(false);
            }

            result.Succeeded = result.FailedWorkshopIds.Count == 0 && result.SucceededWorkshopIds.Count > 0;
            if (!result.Succeeded && string.IsNullOrWhiteSpace(result.ErrorMessage))
            {
                for (int i = 0; i < result.Items.Count; i++)
                {
                    if (!result.Items[i].Succeeded && !string.IsNullOrWhiteSpace(result.Items[i].ErrorMessage))
                    {
                        result.ErrorMessage = result.Items[i].ErrorMessage;
                        break;
                    }
                }

                if (string.IsNullOrWhiteSpace(result.ErrorMessage))
                    result.ErrorMessage = "One or more Workshop downloads failed.";
            }

            ReportProgress(
                progress,
                string.Empty,
                result.SucceededWorkshopIds.Count,
                workshopIds.Count,
                100,
                result.Succeeded ? "Workshop download complete." : result.ErrorMessage,
                result.Succeeded ? "Completed " + result.SucceededWorkshopIds.Count + " item(s)." : result.ErrorMessage);

            return result;
        }

        internal static string BuildAnonymousBatchArguments(ulong appId, IList<string> workshopIds)
        {
            var sb = new StringBuilder("+login anonymous");
            if (workshopIds != null)
            {
                for (int i = 0; i < workshopIds.Count; i++)
                {
                    string id = workshopIds[i] == null ? string.Empty : workshopIds[i].Trim();
                    if (!DigitsOnlyRegex.IsMatch(id))
                        continue;

                    // Explicitly allow only workshop_download_item — never app_update.
                    sb.Append(" +workshop_download_item ");
                    sb.Append(appId.ToString(CultureInfo.InvariantCulture));
                    sb.Append(' ');
                    sb.Append(id);
                    sb.Append(" validate");
                }
            }

            sb.Append(" +quit");
            return sb.ToString();
        }

        private async Task DownloadAnonymousItemsAsync(
            WorkshopDownloadRequest request,
            List<string> workshopIds,
            string destinationModsDir,
            IProgress<WorkshopDownloadProgress> progress,
            WorkshopDownloadResult result,
            CancellationToken cancellationToken)
        {
            int totalItems = workshopIds.Count;
            int completedOverall = 0;

            for (int batchOffset = 0; batchOffset < totalItems; batchOffset += AnonymousBatchSize)
            {
                cancellationToken.ThrowIfCancellationRequested();

                int batchCount = Math.Min(AnonymousBatchSize, totalItems - batchOffset);
                var batchIds = new List<string>(batchCount);
                for (int i = 0; i < batchCount; i++)
                    batchIds.Add(workshopIds[batchOffset + i]);

                string arguments = BuildAnonymousBatchArguments(request.AppId, batchIds);
                var startInfo = new ProcessStartInfo
                {
                    FileName = SteamCmdExecutablePath,
                    WorkingDirectory = SteamCmdDirectory,
                    Arguments = arguments,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };

                var batchSucceededPaths = new Dictionary<string, string>(StringComparer.Ordinal);
                var batchFailedReasons = new Dictionary<string, string>(StringComparer.Ordinal);
                var batchSawDownloadStart = new HashSet<string>(StringComparer.Ordinal);
                string activeWorkshopId = batchIds.Count > 0 ? batchIds[0] : string.Empty;
                string batchLastErrorLine = null;
                bool batchTimedOut = false;
                int processExitCode = -1;

                using (var process = new Process { StartInfo = startInfo })
                {
                    var outputQueue = new ConcurrentQueue<string>();
                    using (var outputSignal = new SemaphoreSlim(0))
                    using (CancellationTokenRegistration cancelReg = cancellationToken.Register(() => TryKillProcess(process)))
                    {
                        if (!process.Start())
                        {
                            result.ErrorMessage = "Failed to start steamcmd.exe.";
                            return;
                        }

                        // Close stdin immediately in anonymous batch mode so SteamCMD never hangs on an interactive prompt.
                        try
                        {
                            process.StandardInput.Close();
                        }
                        catch
                        {
                        }

                        Task stdoutTask = PumpStreamToQueueAsync(process.StandardOutput, outputQueue, outputSignal);
                        Task stderrTask = PumpStreamToQueueAsync(process.StandardError, outputQueue, outputSignal);

                        try
                        {
                            int startPercent = 5 + (int)((completedOverall * 85.0) / totalItems);
                            ReportProgress(
                                progress,
                                activeWorkshopId,
                                completedOverall,
                                totalItems,
                                startPercent,
                                "Downloading anonymously via SteamCMD...",
                                "steamcmd " + arguments);

                            double batchMinutes = Math.Min(240.0, Math.Max(30.0, ItemDownloadTimeout.TotalMinutes * batchCount));
                            DateTime deadline = DateTime.UtcNow.AddMinutes(batchMinutes);

                            while (true)
                            {
                                cancellationToken.ThrowIfCancellationRequested();

                                if (process.HasExited && stdoutTask.IsCompleted && stderrTask.IsCompleted && outputQueue.IsEmpty)
                                    break;

                                if (DateTime.UtcNow >= deadline)
                                {
                                    batchTimedOut = true;
                                    break;
                                }

                                string line = await TryDequeueLineAsync(outputQueue, outputSignal, deadline, cancellationToken).ConfigureAwait(false);
                                if (line == null)
                                    continue;

                                Match downloadingMatch = DownloadingItemRegex.Match(line);
                                if (downloadingMatch.Success)
                                {
                                    activeWorkshopId = downloadingMatch.Groups[1].Value;
                                    batchSawDownloadStart.Add(activeWorkshopId);
                                }

                                int reportedDone = completedOverall + batchSucceededPaths.Count + batchFailedReasons.Count;
                                int currentPercent = 10 + (int)((Math.Min(totalItems, reportedDone) * 80.0) / totalItems);
                                string activeLabel = !string.IsNullOrEmpty(activeWorkshopId)
                                    ? GetDisplayTitle(request, activeWorkshopId)
                                    : "Workshop items";

                                ReportProgress(
                                    progress,
                                    activeWorkshopId,
                                    Math.Min(totalItems, reportedDone),
                                    totalItems,
                                    currentPercent,
                                    "Downloading " + activeLabel + " (" + Math.Min(totalItems, reportedDone + 1) + "/" + totalItems + ")...",
                                    line);

                                Match successPathMatch = DownloadSuccessPathRegex.Match(line);
                                if (successPathMatch.Success)
                                {
                                    string id = successPathMatch.Groups[1].Value;
                                    string path = successPathMatch.Groups[2].Value.Trim();
                                    batchSucceededPaths[id] = path;
                                    continue;
                                }

                                Match successIdMatch = DownloadSuccessIdRegex.Match(line);
                                if (successIdMatch.Success)
                                {
                                    string id = successIdMatch.Groups[1].Value;
                                    if (!batchSucceededPaths.ContainsKey(id))
                                        batchSucceededPaths[id] = string.Empty;
                                    continue;
                                }

                                Match failMatch = DownloadFailedRegex.Match(line);
                                if (failMatch.Success)
                                {
                                    string id = failMatch.Groups[1].Value;
                                    string reason = failMatch.Groups[2].Value.Trim();
                                    batchFailedReasons[id] = reason;
                                    batchLastErrorLine = line;
                                    continue;
                                }

                                if (line.IndexOf("No License", StringComparison.OrdinalIgnoreCase) >= 0
                                    || line.IndexOf("Access Denied", StringComparison.OrdinalIgnoreCase) >= 0
                                    || line.IndexOf("No Subscription", StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    batchLastErrorLine = line;
                                    if (!string.IsNullOrEmpty(activeWorkshopId) && !batchFailedReasons.ContainsKey(activeWorkshopId))
                                        batchFailedReasons[activeWorkshopId] = line;
                                    continue;
                                }

                                if (line.IndexOf("ERROR!", StringComparison.OrdinalIgnoreCase) >= 0
                                    || line.IndexOf("FAILED (", StringComparison.OrdinalIgnoreCase) >= 0
                                    || line.IndexOf("Rate Limit Exceeded", StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    batchLastErrorLine = line;
                                }
                            }

                            await WaitForProcessExitAsync(process, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                            if (process.HasExited)
                                processExitCode = process.ExitCode;
                        }
                        finally
                        {
                            TryKillProcess(process);
                            try
                            {
                                await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
                            }
                            catch
                            {
                            }
                        }
                    }
                }

                for (int i = 0; i < batchIds.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    string workshopId = batchIds[i];
                    var itemResult = new WorkshopDownloadItemResult
                    {
                        WorkshopId = workshopId
                    };

                    string downloadedPath;
                    bool reportedSuccess = batchSucceededPaths.TryGetValue(workshopId, out downloadedPath);
                    string rawFailureReason;
                    bool reportedFailure = batchFailedReasons.TryGetValue(workshopId, out rawFailureReason);

                    if (!reportedSuccess && !reportedFailure && !batchTimedOut
                        && batchSawDownloadStart.Contains(workshopId)
                        && string.IsNullOrWhiteSpace(batchLastErrorLine)
                        && processExitCode == 0)
                    {
                        string expectedDir = WorkshopConstants.GetSteamCmdWorkshopContentDirectory(
                            SteamCmdDirectory, request.AppId, workshopId);
                        if (Directory.Exists(expectedDir) && Directory.GetFileSystemEntries(expectedDir).Length > 0)
                        {
                            reportedSuccess = true;
                            downloadedPath = expectedDir;
                        }
                    }

                    if (reportedSuccess)
                    {
                        string sourceDir = downloadedPath;
                        if (string.IsNullOrWhiteSpace(sourceDir) || !Directory.Exists(sourceDir))
                            sourceDir = WorkshopConstants.GetSteamCmdWorkshopContentDirectory(SteamCmdDirectory, request.AppId, workshopId);

                        if (!Directory.Exists(sourceDir))
                        {
                            itemResult.Succeeded = false;
                            itemResult.ErrorMessage = "SteamCMD reported success, but downloaded content folder was not found: " + sourceDir;
                        }
                        else
                        {
                            string targetDir = Path.Combine(destinationModsDir, workshopId);
                            int installPercent = Math.Min(98, 85 + (int)(((completedOverall + i + 1) * 13.0) / totalItems));
                            string itemLabel = GetDisplayTitle(request, workshopId);
                            ReportProgress(
                                progress,
                                workshopId,
                                completedOverall + i,
                                totalItems,
                                installPercent,
                                "Installing " + itemLabel + "...",
                                "Copying to " + targetDir);

                            await Task.Run(() => CopyDirectorySafe(sourceDir, targetDir), cancellationToken).ConfigureAwait(false);
                            itemResult.Succeeded = true;
                            itemResult.InstalledPath = targetDir;
                        }
                    }
                    else if (reportedFailure)
                    {
                        bool requiresAccount;
                        itemResult.ErrorMessage = ClassifyDownloadFailure(
                            rawFailureReason,
                            request.AppId,
                            SteamCmdLoginMode.Anonymous,
                            out requiresAccount);
                        itemResult.RequiresAccountLogin = requiresAccount;
                        itemResult.Succeeded = false;
                    }
                    else if (batchTimedOut)
                    {
                        itemResult.Succeeded = false;
                        itemResult.ErrorMessage = "Timed out downloading Workshop item " + workshopId + ".";
                    }
                    else
                    {
                        bool requiresAccount;
                        string fallbackReason = !string.IsNullOrWhiteSpace(batchLastErrorLine)
                            ? batchLastErrorLine
                            : "SteamCMD did not download item " + workshopId;
                        itemResult.ErrorMessage = ClassifyDownloadFailure(
                            fallbackReason,
                            request.AppId,
                            SteamCmdLoginMode.Anonymous,
                            out requiresAccount);
                        itemResult.RequiresAccountLogin = requiresAccount;
                        itemResult.Succeeded = false;
                    }

                    result.Items.Add(itemResult);
                    if (itemResult.Succeeded)
                    {
                        result.SucceededWorkshopIds.Add(workshopId);
                    }
                    else
                    {
                        result.FailedWorkshopIds.Add(workshopId);
                        if (itemResult.RequiresAccountLogin)
                            result.RequiresAccountLogin = true;
                    }
                }

                completedOverall += batchIds.Count;
            }
        }

        private async Task DownloadWithInteractiveSessionAsync(
            WorkshopDownloadRequest request,
            List<string> workshopIds,
            string destinationModsDir,
            IProgress<WorkshopDownloadProgress> progress,
            Func<string, CancellationToken, Task<string>> steamGuardCodeProvider,
            WorkshopDownloadResult result,
            CancellationToken cancellationToken)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = SteamCmdExecutablePath,
                WorkingDirectory = SteamCmdDirectory,
                Arguments = string.Empty,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            using (var process = new Process { StartInfo = startInfo })
            {
                var outputQueue = new ConcurrentQueue<string>();
                using (var outputSignal = new SemaphoreSlim(0))
                using (CancellationTokenRegistration cancelReg = cancellationToken.Register(() => TryKillProcess(process)))
                {
                    if (!process.Start())
                    {
                        result.ErrorMessage = "Failed to start steamcmd.exe.";
                        return;
                    }

                    Task stdoutTask = PumpStreamToQueueAsync(process.StandardOutput, outputQueue, outputSignal);
                    Task stderrTask = PumpStreamToQueueAsync(process.StandardError, outputQueue, outputSignal);

                    try
                    {
                        ReportProgress(progress, string.Empty, 0, workshopIds.Count, 2, "Starting SteamCMD...", "Starting SteamCMD...");

                        // 1. Wait for SteamCMD to finish loading and present Steam> prompt.
                        bool sawInitialPrompt = await WaitForInitialPromptAsync(
                            process, outputQueue, outputSignal, progress, workshopIds.Count, cancellationToken).ConfigureAwait(false);

                        if (!sawInitialPrompt)
                        {
                            result.ErrorMessage = "SteamCMD exited or timed out before becoming ready.";
                            return;
                        }

                        // 2. Authenticate via stdin — password is never saved or logged.
                        string loginStatus = "Logging in to Steam as " + request.Username.Trim() + "...";
                        ReportProgress(progress, string.Empty, 0, workshopIds.Count, 5, loginStatus, loginStatus);

                        string loginCommand = BuildLoginCommand(request);
                        await process.StandardInput.WriteLineAsync(loginCommand).ConfigureAwait(false);
                        await process.StandardInput.FlushAsync().ConfigureAwait(false);

                        LoginAttemptResult loginResult = await WaitForLoginResultAsync(
                            process,
                            outputQueue,
                            outputSignal,
                            request,
                            workshopIds.Count,
                            progress,
                            steamGuardCodeProvider,
                            cancellationToken).ConfigureAwait(false);

                        if (!loginResult.Succeeded)
                        {
                            result.ErrorMessage = string.IsNullOrWhiteSpace(loginResult.ErrorMessage)
                                ? "SteamCMD login failed."
                                : loginResult.ErrorMessage;
                            return;
                        }

                        // 3. Download each Workshop item (ONLY workshop_download_item — never app_update).
                        for (int i = 0; i < workshopIds.Count; i++)
                        {
                            cancellationToken.ThrowIfCancellationRequested();

                            string workshopId = workshopIds[i];
                            int basePercent = 10 + (int)((i * 85.0) / workshopIds.Count);
                            string itemLabel = GetDisplayTitle(request, workshopId);
                            ReportProgress(
                                progress,
                                workshopId,
                                i,
                                workshopIds.Count,
                                basePercent,
                                "Downloading " + itemLabel + " (" + (i + 1) + "/" + workshopIds.Count + ")...",
                                "workshop_download_item " + request.AppId + " " + workshopId);

                            // Explicitly allow only workshop_download_item.
                            string command = string.Format(
                                CultureInfo.InvariantCulture,
                                "workshop_download_item {0} {1} validate",
                                request.AppId,
                                workshopId);

                            await process.StandardInput.WriteLineAsync(command).ConfigureAwait(false);
                            await process.StandardInput.FlushAsync().ConfigureAwait(false);

                            WorkshopDownloadItemResult itemResult = await WaitForWorkshopItemDownloadAsync(
                                process,
                                outputQueue,
                                outputSignal,
                                request,
                                workshopId,
                                i,
                                workshopIds.Count,
                                progress,
                                cancellationToken).ConfigureAwait(false);

                            if (itemResult.Succeeded)
                            {
                                string sourceDir = itemResult.InstalledPath;
                                if (string.IsNullOrWhiteSpace(sourceDir) || !Directory.Exists(sourceDir))
                                    sourceDir = WorkshopConstants.GetSteamCmdWorkshopContentDirectory(SteamCmdDirectory, request.AppId, workshopId);

                                if (!Directory.Exists(sourceDir))
                                {
                                    itemResult.Succeeded = false;
                                    itemResult.ErrorMessage = "SteamCMD reported success, but downloaded content folder was not found: " + sourceDir;
                                }
                                else
                                {
                                    string targetDir = Path.Combine(destinationModsDir, workshopId);
                                    ReportProgress(
                                        progress,
                                        workshopId,
                                        i,
                                        workshopIds.Count,
                                        Math.Min(98, basePercent + 5),
                                        "Installing " + itemLabel + "...",
                                        "Copying to " + targetDir);

                                    await Task.Run(() => CopyDirectorySafe(sourceDir, targetDir), cancellationToken).ConfigureAwait(false);
                                    itemResult.InstalledPath = targetDir;
                                }
                            }

                            result.Items.Add(itemResult);
                            if (itemResult.Succeeded)
                            {
                                result.SucceededWorkshopIds.Add(workshopId);
                            }
                            else
                            {
                                result.FailedWorkshopIds.Add(workshopId);
                                if (itemResult.RequiresAccountLogin)
                                    result.RequiresAccountLogin = true;
                            }
                        }

                        // 4. Exit SteamCMD cleanly.
                        try
                        {
                            if (!process.HasExited)
                            {
                                await process.StandardInput.WriteLineAsync("quit").ConfigureAwait(false);
                                await process.StandardInput.FlushAsync().ConfigureAwait(false);
                            }
                        }
                        catch
                        {
                        }

                        await WaitForProcessExitAsync(process, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                    }
                    finally
                    {
                        TryKillProcess(process);
                        try
                        {
                            await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
                        }
                        catch
                        {
                        }
                    }
                }
            }
        }

        internal static bool TryParseDownloadedPath(string line, string workshopId, out string downloadedPath)
        {
            downloadedPath = null;
            if (string.IsNullOrWhiteSpace(line))
                return false;

            Match match = DownloadSuccessPathRegex.Match(line);
            if (!match.Success)
                return false;

            if (!string.IsNullOrEmpty(workshopId)
                && !string.Equals(match.Groups[1].Value, workshopId, StringComparison.Ordinal))
                return false;

            downloadedPath = match.Groups[2].Value.Trim();
            return true;
        }

        internal static bool IsSteamGuardPrompt(string line)
        {
            if (string.IsNullOrWhiteSpace(line))
                return false;

            return line.IndexOf("Two-factor code", StringComparison.OrdinalIgnoreCase) >= 0
                || line.IndexOf("Steam Guard code", StringComparison.OrdinalIgnoreCase) >= 0
                || line.IndexOf("Enter the current code", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        internal static bool IsSteamMobileConfirmationPrompt(string line)
        {
            if (string.IsNullOrWhiteSpace(line))
                return false;

            return line.IndexOf("confirm the login in the Steam Mobile App", StringComparison.OrdinalIgnoreCase) >= 0
                || line.IndexOf("Waiting for confirmation", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        internal static string ClassifyDownloadFailure(
            string rawReason,
            ulong appId,
            SteamCmdLoginMode loginMode,
            out bool requiresAccountLogin)
        {
            requiresAccountLogin = false;
            string reason = string.IsNullOrWhiteSpace(rawReason) ? "Unknown error" : rawReason.Trim();

            bool isPermissionOrOwnershipError =
                reason.IndexOf("No License", StringComparison.OrdinalIgnoreCase) >= 0
                || reason.IndexOf("Access Denied", StringComparison.OrdinalIgnoreCase) >= 0
                || reason.IndexOf("No Subscription", StringComparison.OrdinalIgnoreCase) >= 0;

            if (loginMode == SteamCmdLoginMode.Anonymous && isPermissionOrOwnershipError)
            {
                requiresAccountLogin = true;
                return "Steam rejected anonymous download (" + reason + "). "
                    + "This Workshop item requires a Steam Account login that owns the game.";
            }

            return "SteamCMD failed to download item (" + reason + ").";
        }

        internal static void CopyDirectorySafe(string sourceDirectory, string destinationDirectory)
        {
            if (string.IsNullOrWhiteSpace(sourceDirectory) || !Directory.Exists(sourceDirectory))
                throw new DirectoryNotFoundException("Source mod directory not found: " + sourceDirectory);
            if (string.IsNullOrWhiteSpace(destinationDirectory))
                throw new ArgumentException("Destination directory is required.", nameof(destinationDirectory));

            string parentDir = Path.GetDirectoryName(destinationDirectory);
            if (!string.IsNullOrEmpty(parentDir))
                Directory.CreateDirectory(parentDir);

            string stagingDir = destinationDirectory + ".sge_tmp";
            if (Directory.Exists(stagingDir))
                Directory.Delete(stagingDir, recursive: true);

            CopyDirectoryRecursive(sourceDirectory, stagingDir);

            if (Directory.Exists(destinationDirectory))
                Directory.Delete(destinationDirectory, recursive: true);

            Directory.Move(stagingDir, destinationDirectory);
        }

        private async Task RunSteamCmdBootstrapUpdateAsync(
            IProgress<string> progress,
            CancellationToken cancellationToken)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = SteamCmdExecutablePath,
                WorkingDirectory = SteamCmdDirectory,
                Arguments = "+quit",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            using (var process = new Process { StartInfo = startInfo })
            using (CancellationTokenRegistration cancelReg = cancellationToken.Register(() => TryKillProcess(process)))
            {
                if (!process.Start())
                    return;

                Task stdoutTask = ReadAndReportLinesAsync(process.StandardOutput, progress);
                Task stderrTask = ReadAndReportLinesAsync(process.StandardError, progress);

                await WaitForProcessExitAsync(process, SelfUpdateTimeout).ConfigureAwait(false);
                TryKillProcess(process);

                try
                {
                    await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
                }
                catch
                {
                }
            }
        }

        private static async Task ReadAndReportLinesAsync(StreamReader reader, IProgress<string> progress)
        {
            try
            {
                string line;
                while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null)
                {
                    string trimmed = line.Trim();
                    if (trimmed.Length > 0)
                        progress?.Report(trimmed);
                }
            }
            catch
            {
            }
        }

        private async Task<bool> WaitForInitialPromptAsync(
            Process process,
            ConcurrentQueue<string> outputQueue,
            SemaphoreSlim outputSignal,
            IProgress<WorkshopDownloadProgress> progress,
            int totalItems,
            CancellationToken cancellationToken)
        {
            DateTime deadline = DateTime.UtcNow.Add(PromptWaitTimeout);
            while (DateTime.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string line = await TryDequeueLineAsync(outputQueue, outputSignal, deadline, cancellationToken).ConfigureAwait(false);
                if (line == null)
                {
                    if (process.HasExited)
                        return false;
                    continue;
                }

                ReportProgress(progress, string.Empty, 0, totalItems, 3, "Initializing SteamCMD...", line);
                if (IsSteamPrompt(line))
                    return true;
            }

            return false;
        }

        private sealed class LoginAttemptResult
        {
            public bool Succeeded { get; set; }
            public string ErrorMessage { get; set; } = string.Empty;
        }

        private async Task<LoginAttemptResult> WaitForLoginResultAsync(
            Process process,
            ConcurrentQueue<string> outputQueue,
            SemaphoreSlim outputSignal,
            WorkshopDownloadRequest request,
            int totalItems,
            IProgress<WorkshopDownloadProgress> progress,
            Func<string, CancellationToken, Task<string>> steamGuardCodeProvider,
            CancellationToken cancellationToken)
        {
            DateTime deadline = DateTime.UtcNow.Add(LoginWaitTimeout);
            bool sawLoginProgress = false;

            while (DateTime.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string line = await TryDequeueLineAsync(outputQueue, outputSignal, deadline, cancellationToken).ConfigureAwait(false);
                if (line == null)
                {
                    if (process.HasExited)
                    {
                        return new LoginAttemptResult
                        {
                            Succeeded = false,
                            ErrorMessage = "SteamCMD exited unexpectedly during login."
                        };
                    }
                    continue;
                }

                string safeLogLine = RedactPassword(line, request.Password);
                ReportProgress(progress, string.Empty, 0, totalItems, 7, "Authenticating with Steam...", safeLogLine);

                if (IsSteamGuardPrompt(line))
                {
                    if (steamGuardCodeProvider == null)
                    {
                        return new LoginAttemptResult
                        {
                            Succeeded = false,
                            ErrorMessage = "Steam Guard verification code is required to sign in."
                        };
                    }

                    ReportProgress(progress, string.Empty, 0, totalItems, 8, "Waiting for Steam Guard code...", safeLogLine);
                    string code = await steamGuardCodeProvider(safeLogLine, cancellationToken).ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(code))
                    {
                        return new LoginAttemptResult
                        {
                            Succeeded = false,
                            ErrorMessage = "Steam Guard authentication was cancelled."
                        };
                    }

                    await process.StandardInput.WriteLineAsync(code.Trim()).ConfigureAwait(false);
                    await process.StandardInput.FlushAsync().ConfigureAwait(false);
                    deadline = DateTime.UtcNow.Add(LoginWaitTimeout);
                    continue;
                }

                if (IsSteamMobileConfirmationPrompt(line))
                {
                    ReportProgress(
                        progress,
                        string.Empty,
                        0,
                        totalItems,
                        8,
                        "Please confirm login in your Steam Mobile App...",
                        safeLogLine);
                    deadline = DateTime.UtcNow.Add(LoginWaitTimeout);
                    continue;
                }

                if (line.IndexOf("password:", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (!string.IsNullOrEmpty(request.Password))
                    {
                        await process.StandardInput.WriteLineAsync(request.Password).ConfigureAwait(false);
                        await process.StandardInput.FlushAsync().ConfigureAwait(false);
                        continue;
                    }

                    return new LoginAttemptResult
                    {
                        Succeeded = false,
                        ErrorMessage = "Steam password is required (no cached SteamCMD login token found)."
                    };
                }

                if (line.IndexOf("Invalid Password", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return new LoginAttemptResult
                    {
                        Succeeded = false,
                        ErrorMessage = "Steam login failed: Invalid username or password."
                    };
                }

                if (line.IndexOf("Rate Limit Exceeded", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return new LoginAttemptResult
                    {
                        Succeeded = false,
                        ErrorMessage = "Steam login failed: Rate limit exceeded. Wait a few minutes and try again."
                    };
                }

                if (line.IndexOf("Two-factor code mismatch", StringComparison.OrdinalIgnoreCase) >= 0
                    || line.IndexOf("Invalid Login Auth Code", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return new LoginAttemptResult
                    {
                        Succeeded = false,
                        ErrorMessage = "Steam login failed: Incorrect Steam Guard code."
                    };
                }

                if (line.IndexOf("Account Logon Denied", StringComparison.OrdinalIgnoreCase) >= 0
                    || line.IndexOf("Login Failure", StringComparison.OrdinalIgnoreCase) >= 0
                    || line.IndexOf("FAILED (", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return new LoginAttemptResult
                    {
                        Succeeded = false,
                        ErrorMessage = "Steam login failed: " + safeLogLine
                    };
                }

                if (line.IndexOf("Waiting for user info...OK", StringComparison.OrdinalIgnoreCase) >= 0
                    || line.IndexOf("Logged in OK", StringComparison.OrdinalIgnoreCase) >= 0
                    || line.IndexOf("Connecting anonymously to Steam Public...OK", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    sawLoginProgress = true;
                }

                if (sawLoginProgress && IsSteamPrompt(line))
                    return new LoginAttemptResult { Succeeded = true };

                if (line.IndexOf("Waiting for user info...OK", StringComparison.OrdinalIgnoreCase) >= 0)
                    return new LoginAttemptResult { Succeeded = true };
            }

            return new LoginAttemptResult
            {
                Succeeded = false,
                ErrorMessage = "Timed out waiting for SteamCMD login to complete."
            };
        }

        private async Task<WorkshopDownloadItemResult> WaitForWorkshopItemDownloadAsync(
            Process process,
            ConcurrentQueue<string> outputQueue,
            SemaphoreSlim outputSignal,
            WorkshopDownloadRequest request,
            string workshopId,
            int itemIndex,
            int totalItems,
            IProgress<WorkshopDownloadProgress> progress,
            CancellationToken cancellationToken)
        {
            var itemResult = new WorkshopDownloadItemResult
            {
                WorkshopId = workshopId
            };

            DateTime deadline = DateTime.UtcNow.Add(ItemDownloadTimeout);
            int basePercent = 10 + (int)((itemIndex * 85.0) / totalItems);
            string itemLabel = GetDisplayTitle(request, workshopId);
            bool sawDownloadStart = false;
            string lastErrorLine = null;

            while (DateTime.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string line = await TryDequeueLineAsync(outputQueue, outputSignal, deadline, cancellationToken).ConfigureAwait(false);
                if (line == null)
                {
                    if (process.HasExited)
                    {
                        if (!string.IsNullOrWhiteSpace(lastErrorLine))
                        {
                            bool requiresAccountOnExit;
                            itemResult.ErrorMessage = ClassifyDownloadFailure(
                                lastErrorLine,
                                request.AppId,
                                request.LoginMode,
                                out requiresAccountOnExit);
                            itemResult.RequiresAccountLogin = requiresAccountOnExit;
                        }
                        else
                        {
                            itemResult.ErrorMessage = "SteamCMD exited unexpectedly while downloading item " + workshopId + ".";
                        }
                        return itemResult;
                    }
                    continue;
                }

                ReportProgress(
                    progress,
                    workshopId,
                    itemIndex,
                    totalItems,
                    basePercent,
                    "Downloading " + itemLabel + " (" + (itemIndex + 1) + "/" + totalItems + ")...",
                    line);

                if (line.IndexOf("Downloading item " + workshopId, StringComparison.OrdinalIgnoreCase) >= 0)
                    sawDownloadStart = true;

                string downloadedPath;
                if (TryParseDownloadedPath(line, workshopId, out downloadedPath))
                {
                    itemResult.Succeeded = true;
                    itemResult.InstalledPath = downloadedPath;
                    return itemResult;
                }

                if (line.IndexOf("Success. Downloaded item " + workshopId, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    itemResult.Succeeded = true;
                    return itemResult;
                }

                Match failMatch = DownloadFailedRegex.Match(line);
                if (failMatch.Success && string.Equals(failMatch.Groups[1].Value, workshopId, StringComparison.Ordinal))
                {
                    bool requiresAccount;
                    itemResult.ErrorMessage = ClassifyDownloadFailure(
                        failMatch.Groups[2].Value,
                        request.AppId,
                        request.LoginMode,
                        out requiresAccount);
                    itemResult.RequiresAccountLogin = requiresAccount;
                    itemResult.Succeeded = false;
                    return itemResult;
                }

                if (line.IndexOf("No License", StringComparison.OrdinalIgnoreCase) >= 0
                    || line.IndexOf("Access Denied", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    bool requiresAccount;
                    itemResult.ErrorMessage = ClassifyDownloadFailure(
                        line,
                        request.AppId,
                        request.LoginMode,
                        out requiresAccount);
                    itemResult.RequiresAccountLogin = requiresAccount;
                    itemResult.Succeeded = false;
                    return itemResult;
                }

                if (line.IndexOf("ERROR!", StringComparison.OrdinalIgnoreCase) >= 0)
                    lastErrorLine = line;

                if (IsSteamPrompt(line) && !string.IsNullOrWhiteSpace(lastErrorLine))
                {
                    bool requiresAccount;
                    itemResult.ErrorMessage = ClassifyDownloadFailure(
                        lastErrorLine,
                        request.AppId,
                        request.LoginMode,
                        out requiresAccount);
                    itemResult.RequiresAccountLogin = requiresAccount;
                    itemResult.Succeeded = false;
                    return itemResult;
                }

                if (sawDownloadStart && IsSteamPrompt(line))
                {
                    string expectedDir = WorkshopConstants.GetSteamCmdWorkshopContentDirectory(
                        SteamCmdDirectory, request.AppId, workshopId);
                    if (Directory.Exists(expectedDir))
                    {
                        itemResult.Succeeded = true;
                        itemResult.InstalledPath = expectedDir;
                        return itemResult;
                    }

                    bool requiresAccount;
                    itemResult.ErrorMessage = ClassifyDownloadFailure(
                        "Failure",
                        request.AppId,
                        request.LoginMode,
                        out requiresAccount);
                    itemResult.RequiresAccountLogin = requiresAccount;
                    return itemResult;
                }
            }

            itemResult.ErrorMessage = "Timed out downloading Workshop item " + workshopId + ".";
            return itemResult;
        }

        private static async Task PumpStreamToQueueAsync(
            StreamReader reader,
            ConcurrentQueue<string> queue,
            SemaphoreSlim signal)
        {
            var buffer = new char[1024];
            var pending = new StringBuilder();

            try
            {
                while (true)
                {
                    int read = await reader.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
                    if (read <= 0)
                        break;

                    for (int i = 0; i < read; i++)
                    {
                        char c = buffer[i];
                        if (c == '\r' || c == '\n')
                        {
                            FlushPendingLine(pending, queue, signal);
                        }
                        else
                        {
                            pending.Append(c);
                        }
                    }

                    if (pending.Length > 0 && LooksLikeInteractivePrompt(pending.ToString()))
                        FlushPendingLine(pending, queue, signal);
                }

                FlushPendingLine(pending, queue, signal);
            }
            catch
            {
            }
        }

        private static void FlushPendingLine(
            StringBuilder pending,
            ConcurrentQueue<string> queue,
            SemaphoreSlim signal)
        {
            if (pending.Length == 0)
                return;

            string line = pending.ToString().Trim();
            pending.Clear();
            if (line.Length == 0)
                return;

            queue.Enqueue(line);
            signal.Release();
        }

        private static bool LooksLikeInteractivePrompt(string text)
        {
            string trimmed = text.Trim();
            return IsSteamPrompt(trimmed)
                || IsSteamGuardPrompt(trimmed)
                || IsSteamMobileConfirmationPrompt(trimmed)
                || trimmed.EndsWith("password:", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsSteamPrompt(string line)
        {
            if (string.IsNullOrWhiteSpace(line))
                return false;

            string trimmed = line.Trim();
            return string.Equals(trimmed, "Steam>", StringComparison.Ordinal)
                || trimmed.EndsWith("Steam>", StringComparison.Ordinal);
        }

        private static async Task<string> TryDequeueLineAsync(
            ConcurrentQueue<string> queue,
            SemaphoreSlim signal,
            DateTime deadlineUtc,
            CancellationToken cancellationToken)
        {
            string line;
            if (queue.TryDequeue(out line))
                return line;

            TimeSpan remaining = deadlineUtc - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
                return null;

            int waitMs = (int)Math.Min(500.0, Math.Max(1.0, remaining.TotalMilliseconds));
            bool acquired = await signal.WaitAsync(waitMs, cancellationToken).ConfigureAwait(false);
            if (!acquired)
                return null;

            return queue.TryDequeue(out line) ? line : null;
        }

        private static string BuildLoginCommand(WorkshopDownloadRequest request)
        {
            if (request.LoginMode == SteamCmdLoginMode.Anonymous)
                return "login anonymous";

            string escapedUser = EscapeSteamCmdArg(request.Username.Trim());
            if (string.IsNullOrEmpty(request.Password))
                return "login " + escapedUser;

            string escapedPass = EscapeSteamCmdArg(request.Password);
            return "login " + escapedUser + " " + escapedPass;
        }

        private static string EscapeSteamCmdArg(string value)
        {
            if (string.IsNullOrEmpty(value))
                return "\"\"";

            return "\"" + value.Replace("\"", "\\\"") + "\"";
        }

        private static string RedactPassword(string text, string password)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(password))
                return text ?? string.Empty;

            return text.Replace(password, "********");
        }

        private static string GetDisplayTitle(WorkshopDownloadRequest request, string workshopId)
        {
            if (request != null && request.KnownTitles != null)
            {
                string title;
                if (request.KnownTitles.TryGetValue(workshopId, out title) && !string.IsNullOrWhiteSpace(title))
                    return title.Trim();
            }

            return "Workshop #" + workshopId;
        }

        private static void ReportProgress(
            IProgress<WorkshopDownloadProgress> progress,
            string currentWorkshopId,
            int completedCount,
            int totalCount,
            int percent,
            string statusMessage,
            string logLine)
        {
            if (progress == null)
                return;

            progress.Report(new WorkshopDownloadProgress
            {
                CurrentWorkshopId = currentWorkshopId ?? string.Empty,
                CompletedCount = completedCount,
                TotalCount = totalCount,
                Percent = Math.Max(0, Math.Min(100, percent)),
                StatusMessage = statusMessage ?? string.Empty,
                LogLine = logLine ?? string.Empty
            });
        }

        private static void CopyDirectoryRecursive(string sourceDir, string destinationDir)
        {
            Directory.CreateDirectory(destinationDir);

            foreach (string filePath in Directory.GetFiles(sourceDir))
            {
                string destFile = Path.Combine(destinationDir, Path.GetFileName(filePath));
                File.Copy(filePath, destFile, overwrite: true);
            }

            foreach (string subDir in Directory.GetDirectories(sourceDir))
            {
                string destSubDir = Path.Combine(destinationDir, Path.GetFileName(subDir));
                CopyDirectoryRecursive(subDir, destSubDir);
            }
        }

        private static async Task WaitForProcessExitAsync(Process process, TimeSpan timeout)
        {
            DateTime deadline = DateTime.UtcNow.Add(timeout);
            while (!process.HasExited && DateTime.UtcNow < deadline)
            {
                await Task.Delay(100).ConfigureAwait(false);
            }
        }

        private static void TryKillProcess(Process process)
        {
            try
            {
                if (process != null && !process.HasExited)
                    process.Kill();
            }
            catch
            {
            }
        }
    }
}
