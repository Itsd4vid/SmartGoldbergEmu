using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace SmartGoldbergEmu.Installer
{
    internal enum InstallMode
    {
        Migrate,
        Fresh,
        Update
    }

    internal sealed class InstallOptions
    {
        public InstallMode Mode { get; set; }
        public string SourceDirectory { get; set; }
        public string TargetDirectory { get; set; }
        public bool CreateDesktopShortcut { get; set; }
        public bool CreateStartMenuShortcut { get; set; }
    }

    internal sealed class ValidationOutcome
    {
        public bool IsValid { get; private set; }
        public string ErrorMessage { get; private set; }
        public string WarningMessage { get; private set; }

        public static ValidationOutcome Ok(string warningMessage = null)
        {
            return new ValidationOutcome
            {
                IsValid = true,
                WarningMessage = warningMessage
            };
        }

        public static ValidationOutcome Fail(string errorMessage)
        {
            return new ValidationOutcome
            {
                IsValid = false,
                ErrorMessage = errorMessage
            };
        }
    }

    internal sealed class InstallProgressUpdate
    {
        public int Percent { get; set; }
        public string Message { get; set; }
        public bool IsWarning { get; set; }
    }

    internal sealed class InstallResult
    {
        public bool Success { get; set; }
        public string ErrorMessage { get; set; }
        public string TargetDirectory { get; set; }
        public string InstalledExePath { get; set; }
        public string SourceDirectory { get; set; }
        public InstallMode Mode { get; set; }
        public List<string> ExtractedFiles { get; } = new List<string>();
        public List<string> MigratedItems { get; } = new List<string>();
        public List<string> PreservedItems { get; } = new List<string>();
        public List<string> CreatedShortcuts { get; } = new List<string>();
    }

    internal sealed class InstallerEngine
    {
        internal const string MainExeFileName = "SmartGoldbergEmu.exe";
        internal const string ReadmeFileName = "README.md";
        internal const string LicenseFileName = "LICENSE";
        internal const string SettingsIniFileName = "settings.ini";
        internal const string GamesDirName = "games";
        internal const string GoldbergDirName = "goldberg";
        internal const string WorkshopDirName = "workshop";
        internal const string DefaultForkFolderName = "SmartGoldbergEmu-Fork";
        internal const string ShortcutDisplayName = "SmartGoldbergEmu Fork";

        private const string PayloadExeResource = "Payload.SmartGoldbergEmu.exe";
        private const string PayloadReadmeResource = "Payload.README.md";
        private const string PayloadLicenseResource = "Payload.LICENSE";
        private const string UriProtocolCommandSubKey = @"Software\Classes\sge\shell\open\command";

        private static readonly Regex QuotedExeRegex = new Regex(
            "\"([^\"]+SmartGoldbergEmu\\.exe)\"",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex UnquotedExeRegex = new Regex(
            "([^\\s\"]+SmartGoldbergEmu\\.exe)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static string GetDisplayVersion()
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            AssemblyInformationalVersionAttribute infoAttr =
                Attribute.GetCustomAttribute(asm, typeof(AssemblyInformationalVersionAttribute))
                as AssemblyInformationalVersionAttribute;

            if (infoAttr != null && !string.IsNullOrWhiteSpace(infoAttr.InformationalVersion))
                return infoAttr.InformationalVersion.Trim();

            Version ver = asm.GetName().Version;
            return ver != null ? "v" + ver.ToString(3) : "v1.0.0";
        }

        public static bool TryNormalizeDirectoryPath(string rawPath, out string normalized, out string error)
        {
            normalized = null;
            error = null;

            if (string.IsNullOrWhiteSpace(rawPath))
            {
                error = "Folder path cannot be empty.";
                return false;
            }

            string trimmed = rawPath.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                error = "Folder path cannot be empty.";
                return false;
            }

            try
            {
                string full = Path.GetFullPath(trimmed);
                string root = Path.GetPathRoot(full);
                if (string.IsNullOrEmpty(root))
                {
                    error = "Folder path must be a full path including drive letter.";
                    return false;
                }

                if (full.Length > root.Length)
                {
                    full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                }

                normalized = full;
                return true;
            }
            catch (Exception ex) when (
                ex is ArgumentException ||
                ex is NotSupportedException ||
                ex is PathTooLongException)
            {
                error = "Invalid folder path: " + ex.Message;
                return false;
            }
        }

        public static bool IsSameOrNestedPath(string pathA, string pathB)
        {
            string normA;
            string normB;
            string ignore;

            if (!TryNormalizeDirectoryPath(pathA, out normA, out ignore) ||
                !TryNormalizeDirectoryPath(pathB, out normB, out ignore))
            {
                return false;
            }

            if (string.Equals(normA, normB, StringComparison.OrdinalIgnoreCase))
                return true;

            string prefixA = normA.EndsWith("\\", StringComparison.Ordinal) ? normA : normA + "\\";
            string prefixB = normB.EndsWith("\\", StringComparison.Ordinal) ? normB : normB + "\\";

            return normB.StartsWith(prefixA, StringComparison.OrdinalIgnoreCase) ||
                   normA.StartsWith(prefixB, StringComparison.OrdinalIgnoreCase);
        }

        public static bool LooksLikeSgeInstall(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
                return false;

            return File.Exists(Path.Combine(directory, MainExeFileName)) ||
                   File.Exists(Path.Combine(directory, SettingsIniFileName)) ||
                   Directory.Exists(Path.Combine(directory, GamesDirName)) ||
                   Directory.Exists(Path.Combine(directory, GoldbergDirName));
        }

        public static string DetectExistingSgeInstallation()
        {
            // 1. Check sge:// URI protocol command in HKCU (works dynamically on any user's PC).
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(UriProtocolCommandSubKey))
                {
                    string cmd = key != null ? key.GetValue(string.Empty) as string : null;
                    string fromReg = ExtractInstallDirFromCommand(cmd);
                    if (!string.IsNullOrEmpty(fromReg) && LooksLikeSgeInstall(fromReg))
                        return fromReg;
                }
            }
            catch
            {
            }

            // 2. Fallback: check existing Desktop / Start Menu shortcuts dynamically.
            try
            {
                string[] shortcutRoots = new[]
                {
                    Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                    Environment.GetFolderPath(Environment.SpecialFolder.Programs)
                };

                foreach (string root in shortcutRoots)
                {
                    if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                        continue;

                    string[] links;
                    try
                    {
                        links = Directory.GetFiles(root, "*SmartGoldberg*.lnk", SearchOption.AllDirectories);
                    }
                    catch
                    {
                        continue;
                    }

                    foreach (string lnk in links)
                    {
                        string target = ShortcutHelper.TryResolveShortcutTarget(lnk);
                        if (string.IsNullOrWhiteSpace(target) || !File.Exists(target))
                            continue;

                        if (!string.Equals(Path.GetFileName(target), MainExeFileName, StringComparison.OrdinalIgnoreCase))
                            continue;

                        string dir = Path.GetDirectoryName(target);
                        string norm;
                        string ignore;
                        if (TryNormalizeDirectoryPath(dir, out norm, out ignore) && LooksLikeSgeInstall(norm))
                            return norm;
                    }
                }
            }
            catch
            {
            }

            return string.Empty;
        }

        private static string ExtractInstallDirFromCommand(string command)
        {
            if (string.IsNullOrWhiteSpace(command))
                return null;

            string exePath = null;
            Match match = QuotedExeRegex.Match(command);
            if (match.Success)
            {
                exePath = match.Groups[1].Value;
            }
            else
            {
                match = UnquotedExeRegex.Match(command);
                if (match.Success)
                    exePath = match.Groups[1].Value;
            }

            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                return null;

            string dir = Path.GetDirectoryName(exePath);
            string norm;
            string ignore;
            return TryNormalizeDirectoryPath(dir, out norm, out ignore) ? norm : null;
        }

        public static string GetDefaultTargetDirectory(InstallMode mode, string sourceDirectory)
        {
            string localPrograms = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs",
                DefaultForkFolderName);

            if (mode == InstallMode.Fresh)
                return localPrograms;

            if (mode == InstallMode.Update)
            {
                string normSource;
                string ignore;
                if (TryNormalizeDirectoryPath(sourceDirectory, out normSource, out ignore) &&
                    Directory.Exists(normSource))
                {
                    return normSource;
                }

                return localPrograms;
            }

            // Migrate mode: suggest <ParentOfSource>\SmartGoldbergEmu-Fork (guaranteed separate from source).
            string normalizedSource;
            string err;
            if (TryNormalizeDirectoryPath(sourceDirectory, out normalizedSource, out err))
            {
                string parent = Path.GetDirectoryName(normalizedSource);
                if (!string.IsNullOrWhiteSpace(parent))
                {
                    string candidate = Path.Combine(parent, DefaultForkFolderName);
                    if (IsSameOrNestedPath(normalizedSource, candidate))
                    {
                        candidate = Path.Combine(parent, DefaultForkFolderName + "-New");
                    }

                    if (!IsSameOrNestedPath(normalizedSource, candidate))
                        return candidate;
                }
            }

            return localPrograms;
        }

        public static ValidationOutcome ValidateSourceStep(InstallMode mode, string sourceDirectory)
        {
            if (mode != InstallMode.Migrate)
                return ValidationOutcome.Ok();

            string normSource;
            string err;
            if (!TryNormalizeDirectoryPath(sourceDirectory, out normSource, out err))
                return ValidationOutcome.Fail("Please select your existing SmartGoldbergEmu folder. " + err);

            if (!Directory.Exists(normSource))
                return ValidationOutcome.Fail("The selected existing SmartGoldbergEmu folder does not exist.");

            if (!LooksLikeSgeInstall(normSource))
            {
                return ValidationOutcome.Ok(
                    "Note: No SmartGoldbergEmu.exe, settings.ini, games\\, or goldberg\\ was found in this folder.");
            }

            return ValidationOutcome.Ok();
        }

        public static ValidationOutcome ValidateOptions(InstallOptions options)
        {
            if (options == null)
                return ValidationOutcome.Fail("Installer options are missing.");

            string normTarget;
            string targetErr;
            if (!TryNormalizeDirectoryPath(options.TargetDirectory, out normTarget, out targetErr))
                return ValidationOutcome.Fail("Install folder is invalid: " + targetErr);

            if (options.Mode == InstallMode.Migrate)
            {
                ValidationOutcome srcCheck = ValidateSourceStep(options.Mode, options.SourceDirectory);
                if (!srcCheck.IsValid)
                    return srcCheck;

                string normSource;
                string srcErr;
                TryNormalizeDirectoryPath(options.SourceDirectory, out normSource, out srcErr);

                if (IsSameOrNestedPath(normSource, normTarget))
                {
                    return ValidationOutcome.Fail(
                        "Cannot install into the same folder as (or nested inside/around) your existing SmartGoldbergEmu folder. " +
                        "Please choose a separate target folder so your original installation is never modified.");
                }

                string warning = srcCheck.WarningMessage;
                if (Directory.Exists(normTarget) && File.Exists(Path.Combine(normTarget, MainExeFileName)))
                {
                    string overwriteWarn = "Target folder already contains SmartGoldbergEmu.exe; files in the target folder will be updated.";
                    warning = string.IsNullOrEmpty(warning) ? overwriteWarn : warning + " " + overwriteWarn;
                }

                return ValidationOutcome.Ok(warning);
            }

            if (options.Mode == InstallMode.Update)
            {
                if (!Directory.Exists(normTarget))
                {
                    return ValidationOutcome.Fail(
                        "The selected fork installation folder does not exist. Choose an existing installation folder or switch to Fresh Install.");
                }

                if (!LooksLikeSgeInstall(normTarget))
                {
                    return ValidationOutcome.Ok(
                        "Warning: This folder does not appear to contain an existing SmartGoldbergEmu installation. SmartGoldbergEmu.exe will be installed here without removing existing files.");
                }

                return ValidationOutcome.Ok();
            }

            // Fresh mode
            if (Directory.Exists(normTarget) && File.Exists(Path.Combine(normTarget, MainExeFileName)))
            {
                return ValidationOutcome.Ok(
                    "Note: Target folder already contains SmartGoldbergEmu.exe. Existing configs in this folder will not be deleted.");
            }

            return ValidationOutcome.Ok();
        }

        public static bool IsTargetExecutableRunning(string targetDirectory)
        {
            string normTarget;
            string ignore;
            if (!TryNormalizeDirectoryPath(targetDirectory, out normTarget, out ignore))
                return false;

            string targetExe = Path.Combine(normTarget, MainExeFileName);
            Process[] procs = null;
            try
            {
                procs = Process.GetProcessesByName("SmartGoldbergEmu");
                foreach (Process proc in procs)
                {
                    try
                    {
                        string procPath = proc.MainModule != null ? proc.MainModule.FileName : null;
                        if (!string.IsNullOrEmpty(procPath) &&
                            string.Equals(Path.GetFullPath(procPath), targetExe, StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                    }
                    catch
                    {
                        // Ignore processes whose MainModule cannot be queried.
                    }
                }
            }
            catch
            {
            }
            finally
            {
                if (procs != null)
                {
                    foreach (Process proc in procs)
                    {
                        try { proc.Dispose(); } catch { }
                    }
                }
            }

            return false;
        }

        public Task<InstallResult> InstallAsync(
            InstallOptions options,
            IProgress<InstallProgressUpdate> progress,
            CancellationToken cancellationToken)
        {
            return Task.Run(() => ExecuteInstall(options, progress, cancellationToken), cancellationToken);
        }

        public InstallResult ExecuteInstall(
            InstallOptions options,
            IProgress<InstallProgressUpdate> progress,
            CancellationToken cancellationToken)
        {
            var result = new InstallResult
            {
                Mode = options != null ? options.Mode : InstallMode.Fresh
            };

            ValidationOutcome validation = ValidateOptions(options);
            if (!validation.IsValid)
            {
                result.Success = false;
                result.ErrorMessage = validation.ErrorMessage;
                return result;
            }

            string targetDir;
            string ignore;
            TryNormalizeDirectoryPath(options.TargetDirectory, out targetDir, out ignore);
            result.TargetDirectory = targetDir;

            string sourceDir = null;
            if (options.Mode == InstallMode.Migrate)
            {
                TryNormalizeDirectoryPath(options.SourceDirectory, out sourceDir, out ignore);
                result.SourceDirectory = sourceDir;

                // Defense-in-depth re-check immediately before touching filesystem.
                if (IsSameOrNestedPath(sourceDir, targetDir))
                {
                    result.Success = false;
                    result.ErrorMessage = "Refused: Target folder overlaps with source folder. Original installation was not touched.";
                    return result;
                }
            }

            try
            {
                Report(progress, 5, "Validating installation environment...");
                cancellationToken.ThrowIfCancellationRequested();

                if (IsTargetExecutableRunning(targetDir))
                {
                    result.Success = false;
                    result.ErrorMessage =
                        "SmartGoldbergEmu.exe is currently running in '" + targetDir +
                        "'. Please close SmartGoldbergEmu and try again.";
                    Report(progress, 5, result.ErrorMessage, isWarning: true);
                    return result;
                }

                if (!Directory.Exists(targetDir))
                {
                    Report(progress, 10, "Creating target directory: " + targetDir);
                    Directory.CreateDirectory(targetDir);
                }
                else
                {
                    Report(progress, 10, "Using target directory: " + targetDir);
                }

                cancellationToken.ThrowIfCancellationRequested();

                // Extract embedded SmartGoldbergEmu.exe, README.md, LICENSE
                Report(progress, 20, "Extracting SmartGoldbergEmu.exe...");
                string installedExe = Path.Combine(targetDir, MainExeFileName);
                ExtractEmbeddedResourceSafe(PayloadExeResource, installedExe);
                result.InstalledExePath = installedExe;
                result.ExtractedFiles.Add(MainExeFileName);
                Report(progress, 40, "Extracted " + MainExeFileName);

                cancellationToken.ThrowIfCancellationRequested();

                Report(progress, 45, "Extracting README.md and LICENSE...");
                ExtractEmbeddedResourceSafe(PayloadReadmeResource, Path.Combine(targetDir, ReadmeFileName));
                result.ExtractedFiles.Add(ReadmeFileName);
                ExtractEmbeddedResourceSafe(PayloadLicenseResource, Path.Combine(targetDir, LicenseFileName));
                result.ExtractedFiles.Add(LicenseFileName);
                Report(progress, 52, "Extracted documentation and license files.");

                cancellationToken.ThrowIfCancellationRequested();

                if (options.Mode == InstallMode.Migrate)
                {
                    Report(progress, 55, "Migrating configs from existing installation (read-only on source)...");
                    MigrateConfigsReadOnly(sourceDir, targetDir, result, progress, cancellationToken);
                }
                else if (options.Mode == InstallMode.Update)
                {
                    Report(progress, 70, "Verifying preserved user data in existing fork folder...");
                    RecordPreservedUpdateItems(targetDir, result, progress);
                }
                else
                {
                    Report(progress, 75, "Fresh installation files ready.");
                }

                cancellationToken.ThrowIfCancellationRequested();

                // Create shortcuts if requested
                CreateRequestedShortcuts(options, targetDir, installedExe, result, progress);

                Report(progress, 100, "Installation completed successfully.");
                result.Success = true;
                return result;
            }
            catch (OperationCanceledException)
            {
                result.Success = false;
                result.ErrorMessage = "Installation was cancelled.";
                return result;
            }
            catch (IOException ex)
            {
                result.Success = false;
                result.ErrorMessage = "File operation failed (check if SmartGoldbergEmu or a file in the target folder is in use): " + ex.Message;
                Report(progress, 100, result.ErrorMessage, isWarning: true);
                return result;
            }
            catch (UnauthorizedAccessException ex)
            {
                result.Success = false;
                result.ErrorMessage = "Access denied while writing to '" + targetDir + "'. Choose a user-writable folder or run with appropriate permissions. Details: " + ex.Message;
                Report(progress, 100, result.ErrorMessage, isWarning: true);
                return result;
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.ErrorMessage = "Unexpected installation error: " + ex.Message;
                Report(progress, 100, result.ErrorMessage, isWarning: true);
                return result;
            }
        }

        private static void ExtractEmbeddedResourceSafe(string resourceName, string destinationPath)
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            using (Stream resourceStream = asm.GetManifestResourceStream(resourceName))
            {
                if (resourceStream == null)
                {
                    throw new InvalidOperationException(
                        "Embedded installer payload '" + resourceName + "' is missing from this setup executable.");
                }

                string tempPath = destinationPath + ".installing.tmp";
                try
                {
                    using (var fileStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        resourceStream.CopyTo(fileStream);
                        fileStream.Flush(true);
                    }

                    File.Copy(tempPath, destinationPath, overwrite: true);
                }
                finally
                {
                    try
                    {
                        if (File.Exists(tempPath))
                            File.Delete(tempPath);
                    }
                    catch
                    {
                    }
                }
            }
        }

        private static void MigrateConfigsReadOnly(
            string sourceDir,
            string targetDir,
            InstallResult result,
            IProgress<InstallProgressUpdate> progress,
            CancellationToken cancellationToken)
        {
            string srcSettings = Path.Combine(sourceDir, SettingsIniFileName);
            string dstSettings = Path.Combine(targetDir, SettingsIniFileName);
            string srcGames = Path.Combine(sourceDir, GamesDirName);
            string dstGames = Path.Combine(targetDir, GamesDirName);
            string srcGoldberg = Path.Combine(sourceDir, GoldbergDirName);
            string dstGoldberg = Path.Combine(targetDir, GoldbergDirName);

            bool hasSettings = File.Exists(srcSettings);
            bool hasGames = Directory.Exists(srcGames);
            bool hasGoldberg = Directory.Exists(srcGoldberg);

            int totalFiles = (hasSettings ? 1 : 0) +
                             (hasGames ? CountFilesSafe(srcGames) : 0) +
                             (hasGoldberg ? CountFilesSafe(srcGoldberg) : 0);

            int copiedSoFar = 0;

            if (hasSettings)
            {
                cancellationToken.ThrowIfCancellationRequested();
                File.Copy(srcSettings, dstSettings, overwrite: true);
                copiedSoFar++;
                result.MigratedItems.Add(SettingsIniFileName);
                Report(progress, ComputeMigrationPercent(copiedSoFar, totalFiles), "Copied " + SettingsIniFileName);
            }
            else
            {
                Report(progress, 58, "No settings.ini found in source folder (skipped).");
            }

            if (hasGames)
            {
                int count = CopyDirectoryReadOnly(
                    srcGames,
                    dstGames,
                    cancellationToken,
                    () =>
                    {
                        copiedSoFar++;
                        if (copiedSoFar == totalFiles || copiedSoFar % 10 == 0)
                        {
                            Report(
                                progress,
                                ComputeMigrationPercent(copiedSoFar, totalFiles),
                                "Copying games\\ (" + copiedSoFar + "/" + Math.Max(totalFiles, 1) + ")...");
                        }
                    });

                string label = GamesDirName + "\\ (" + count + " file" + (count == 1 ? "" : "s") + ")";
                result.MigratedItems.Add(label);
                Report(progress, ComputeMigrationPercent(copiedSoFar, totalFiles), "Copied " + label);
            }
            else
            {
                Report(progress, 68, "No games\\ folder found in source folder (skipped).");
            }

            if (hasGoldberg)
            {
                int count = CopyDirectoryReadOnly(
                    srcGoldberg,
                    dstGoldberg,
                    cancellationToken,
                    () =>
                    {
                        copiedSoFar++;
                        if (copiedSoFar == totalFiles || copiedSoFar % 10 == 0)
                        {
                            Report(
                                progress,
                                ComputeMigrationPercent(copiedSoFar, totalFiles),
                                "Copying goldberg\\ (" + copiedSoFar + "/" + Math.Max(totalFiles, 1) + ")...");
                        }
                    });

                string label = GoldbergDirName + "\\ (" + count + " file" + (count == 1 ? "" : "s") + ")";
                result.MigratedItems.Add(label);
                Report(progress, ComputeMigrationPercent(copiedSoFar, totalFiles), "Copied " + label);
            }
            else
            {
                Report(progress, 84, "No goldberg\\ folder found in source folder (skipped).");
            }

            Report(progress, 86, "Original source folder was left completely untouched.");
        }

        private static void RecordPreservedUpdateItems(
            string targetDir,
            InstallResult result,
            IProgress<InstallProgressUpdate> progress)
        {
            if (File.Exists(Path.Combine(targetDir, SettingsIniFileName)))
                result.PreservedItems.Add(SettingsIniFileName);
            if (Directory.Exists(Path.Combine(targetDir, GamesDirName)))
                result.PreservedItems.Add(GamesDirName + "\\");
            if (Directory.Exists(Path.Combine(targetDir, GoldbergDirName)))
                result.PreservedItems.Add(GoldbergDirName + "\\");
            if (Directory.Exists(Path.Combine(targetDir, WorkshopDirName)))
                result.PreservedItems.Add(WorkshopDirName + "\\");

            if (result.PreservedItems.Count > 0)
            {
                Report(progress, 84, "Preserved existing data: " + string.Join(", ", result.PreservedItems));
            }
            else
            {
                Report(progress, 84, "Updated SmartGoldbergEmu.exe (no prior config folders present yet).");
            }
        }

        private static void CreateRequestedShortcuts(
            InstallOptions options,
            string targetDir,
            string installedExe,
            InstallResult result,
            IProgress<InstallProgressUpdate> progress)
        {
            string iconLocation = installedExe + ",0";

            if (options.CreateDesktopShortcut)
            {
                Report(progress, 90, "Creating Desktop shortcut...");
                try
                {
                    string desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                    if (!string.IsNullOrWhiteSpace(desktopDir) && Directory.Exists(desktopDir))
                    {
                        string shortcutPath = Path.Combine(desktopDir, ShortcutDisplayName + ".lnk");
                        ShortcutHelper.CreateShortcut(
                            shortcutPath,
                            installedExe,
                            targetDir,
                            ShortcutDisplayName,
                            iconLocation);
                        result.CreatedShortcuts.Add(shortcutPath);
                        Report(progress, 93, "Created Desktop shortcut.");
                    }
                }
                catch (Exception ex)
                {
                    Report(progress, 93, "Warning: Could not create Desktop shortcut: " + ex.Message, isWarning: true);
                }
            }

            if (options.CreateStartMenuShortcut)
            {
                Report(progress, 95, "Creating Start Menu shortcut...");
                try
                {
                    string programsDir = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
                    if (!string.IsNullOrWhiteSpace(programsDir))
                    {
                        string shortcutPath = Path.Combine(programsDir, ShortcutDisplayName + ".lnk");
                        ShortcutHelper.CreateShortcut(
                            shortcutPath,
                            installedExe,
                            targetDir,
                            ShortcutDisplayName,
                            iconLocation);
                        result.CreatedShortcuts.Add(shortcutPath);
                        Report(progress, 98, "Created Start Menu shortcut.");
                    }
                }
                catch (Exception ex)
                {
                    Report(progress, 98, "Warning: Could not create Start Menu shortcut: " + ex.Message, isWarning: true);
                }
            }
        }

        private static int CountFilesSafe(string directory)
        {
            try
            {
                return Directory.GetFiles(directory, "*", SearchOption.AllDirectories).Length;
            }
            catch
            {
                return 0;
            }
        }

        private static int CopyDirectoryReadOnly(
            string sourceDir,
            string destinationDir,
            CancellationToken cancellationToken,
            Action onFileCopied)
        {
            Directory.CreateDirectory(destinationDir);
            int copied = 0;

            string normSrc = sourceDir.EndsWith("\\", StringComparison.Ordinal) ? sourceDir : sourceDir + "\\";

            foreach (string subDir in Directory.GetDirectories(sourceDir, "*", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string relative = subDir.Substring(normSrc.Length);
                Directory.CreateDirectory(Path.Combine(destinationDir, relative));
            }

            foreach (string file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string relative = file.Substring(normSrc.Length);
                string destFile = Path.Combine(destinationDir, relative);
                string destParent = Path.GetDirectoryName(destFile);
                if (!string.IsNullOrEmpty(destParent) && !Directory.Exists(destParent))
                    Directory.CreateDirectory(destParent);

                File.Copy(file, destFile, overwrite: true);
                copied++;
                if (onFileCopied != null)
                    onFileCopied();
            }

            return copied;
        }

        private static int ComputeMigrationPercent(int copiedSoFar, int totalFiles)
        {
            if (totalFiles <= 0)
                return 85;

            int scaled = 55 + (int)Math.Round(30.0 * Math.Min(copiedSoFar, totalFiles) / totalFiles);
            return Math.Max(55, Math.Min(85, scaled));
        }

        private static void Report(IProgress<InstallProgressUpdate> progress, int percent, string message, bool isWarning = false)
        {
            if (progress == null)
                return;

            progress.Report(new InstallProgressUpdate
            {
                Percent = Math.Max(0, Math.Min(100, percent)),
                Message = message,
                IsWarning = isWarning
            });
        }
    }
}
