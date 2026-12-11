using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace SmartGoldbergEmu.Installer
{
    internal static class Program
    {
        private const int AttachParentProcess = -1;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AttachConsole(int dwProcessId);

        [STAThread]
        private static int Main(string[] args)
        {
            if (args != null && args.Length > 0 && HasCliFlag(args))
            {
                return RunSilentCli(args);
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            using (var form = new InstallerForm())
            {
                Application.Run(form);
            }

            return 0;
        }

        private static bool HasCliFlag(string[] args)
        {
            foreach (string arg in args)
            {
                if (string.IsNullOrWhiteSpace(arg))
                    continue;

                string lower = arg.Trim().ToLowerInvariant();
                if (lower == "--silent" || lower == "/silent" ||
                    lower == "--help" || lower == "-h" || lower == "/?" ||
                    lower == "--mode" || lower.StartsWith("--mode=", StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private static void EnsureConsoleAttachedForCli()
        {
            // When stdout/stderr are already redirected (e.g. CI or PowerShell capture),
            // Console.Out/Error already write to those pipes directly.
            if (!Console.IsOutputRedirected && !Console.IsErrorRedirected)
            {
                try
                {
                    AttachConsole(AttachParentProcess);
                }
                catch
                {
                }
            }
        }

        private static int RunSilentCli(string[] args)
        {
            EnsureConsoleAttachedForCli();

            bool silent = false;
            bool showHelp = false;
            bool noShortcuts = false;
            string modeArg = null;
            string sourceDir = null;
            string targetDir = null;

            for (int i = 0; i < args.Length; i++)
            {
                string raw = args[i];
                if (string.IsNullOrWhiteSpace(raw))
                    continue;

                string key = raw;
                string inlineValue = null;
                int eqIdx = raw.IndexOf('=');
                if (eqIdx > 0 && raw.StartsWith("--", StringComparison.Ordinal))
                {
                    key = raw.Substring(0, eqIdx);
                    inlineValue = raw.Substring(eqIdx + 1);
                }

                string lower = key.Trim().ToLowerInvariant();
                switch (lower)
                {
                    case "--help":
                    case "-h":
                    case "/?":
                        showHelp = true;
                        break;

                    case "--silent":
                    case "/silent":
                        silent = true;
                        break;

                    case "--no-shortcuts":
                        noShortcuts = true;
                        break;

                    case "--mode":
                        if (!TryReadArgValue(args, ref i, inlineValue, "--mode", out modeArg))
                            return 2;
                        break;

                    case "--source":
                        if (!TryReadArgValue(args, ref i, inlineValue, "--source", out sourceDir))
                            return 2;
                        break;

                    case "--target":
                        if (!TryReadArgValue(args, ref i, inlineValue, "--target", out targetDir))
                            return 2;
                        break;

                    default:
                        Console.Error.WriteLine("Unknown argument: " + raw);
                        PrintUsage();
                        return 2;
                }
            }

            if (showHelp)
            {
                PrintUsage();
                return 0;
            }

            if (!silent)
            {
                Console.Error.WriteLine("CLI installation requires --silent.");
                PrintUsage();
                return 2;
            }

            InstallMode mode;
            if (!TryParseMode(modeArg, out mode))
            {
                Console.Error.WriteLine("Invalid or missing --mode. Expected one of: migrate, fresh, update.");
                return 2;
            }

            if (string.IsNullOrWhiteSpace(targetDir))
            {
                Console.Error.WriteLine("Missing required argument: --target \"<dir>\"");
                return 2;
            }

            if (mode == InstallMode.Migrate && string.IsNullOrWhiteSpace(sourceDir))
            {
                Console.Error.WriteLine("Migrate mode requires --source \"<dir>\".");
                return 2;
            }

            var options = new InstallOptions
            {
                Mode = mode,
                SourceDirectory = sourceDir,
                TargetDirectory = targetDir,
                CreateDesktopShortcut = !noShortcuts,
                CreateStartMenuShortcut = !noShortcuts
            };

            ValidationOutcome validation = InstallerEngine.ValidateOptions(options);
            if (!validation.IsValid)
            {
                Console.Error.WriteLine("Validation failed: " + validation.ErrorMessage);
                return 2;
            }

            if (!string.IsNullOrEmpty(validation.WarningMessage))
            {
                Console.WriteLine("Warning: " + validation.WarningMessage);
            }

            var engine = new InstallerEngine();
            var progress = new SyncConsoleProgress();
            InstallResult result = engine.ExecuteInstall(options, progress, CancellationToken.None);

            if (!result.Success)
            {
                Console.Error.WriteLine("Installation failed: " + result.ErrorMessage);
                return 1;
            }

            Console.WriteLine("Installed to: " + result.TargetDirectory);
            if (result.MigratedItems.Count > 0)
            {
                Console.WriteLine("Migrated: " + string.Join(", ", result.MigratedItems));
            }
            if (result.PreservedItems.Count > 0)
            {
                Console.WriteLine("Preserved: " + string.Join(", ", result.PreservedItems));
            }
            if (result.CreatedShortcuts.Count > 0)
            {
                Console.WriteLine("Shortcuts: " + string.Join(", ", result.CreatedShortcuts));
            }

            return 0;
        }

        private static bool TryReadArgValue(string[] args, ref int index, string inlineValue, string flagName, out string value)
        {
            if (inlineValue != null)
            {
                value = inlineValue;
                return true;
            }

            if (index + 1 >= args.Length)
            {
                Console.Error.WriteLine("Missing value for " + flagName);
                value = null;
                return false;
            }

            index++;
            value = args[index];
            return true;
        }

        private static bool TryParseMode(string raw, out InstallMode mode)
        {
            mode = InstallMode.Fresh;
            if (string.IsNullOrWhiteSpace(raw))
                return false;

            switch (raw.Trim().ToLowerInvariant())
            {
                case "migrate":
                    mode = InstallMode.Migrate;
                    return true;
                case "fresh":
                    mode = InstallMode.Fresh;
                    return true;
                case "update":
                    mode = InstallMode.Update;
                    return true;
                default:
                    return false;
            }
        }

        private static void PrintUsage()
        {
            Console.WriteLine("SmartGoldbergEmu Setup (" + InstallerEngine.GetDisplayVersion() + ")");
            Console.WriteLine("Usage:");
            Console.WriteLine("  SmartGoldbergEmu-Setup.exe");
            Console.WriteLine("      Launches the graphical installation wizard.");
            Console.WriteLine();
            Console.WriteLine("  SmartGoldbergEmu-Setup.exe --silent --mode <migrate|fresh|update> [--source \"<dir>\"] --target \"<dir>\" [--no-shortcuts]");
            Console.WriteLine("      Runs a non-interactive installation.");
        }

        private sealed class SyncConsoleProgress : IProgress<InstallProgressUpdate>
        {
            public void Report(InstallProgressUpdate value)
            {
                if (value == null || string.IsNullOrWhiteSpace(value.Message))
                    return;

                TextWriter writer = value.IsWarning ? Console.Error : Console.Out;
                writer.WriteLine("[" + value.Percent.ToString().PadLeft(3) + "%] " + value.Message);
            }
        }
    }
}
