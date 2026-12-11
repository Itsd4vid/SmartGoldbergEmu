using System;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using SmartGoldbergEmu.Constants;
using SmartGoldbergEmu.Helpers;
using SmartGoldbergEmu.Models;
using SmartGoldbergEmu.Services;

namespace SmartGoldbergEmu.Forms
{
    partial class SettingsForm
    {
        private TabPage tabWorkshop;
        private GroupBox grpWorkshopManager;
        private CheckBox chkWorkshopModManagerEnabled;
        private CheckBox chkParadoxModAutoSyncEnabled;
        private GroupBox grpSteamCmdStatus;
        private Label lblSteamCmdStatus;
        private Button btnSetupUpdateSteamCmd;
        private ProgressBar pbarSteamCmdSetup;

        private bool _initialWorkshopModManagerEnabled;
        private bool _initialParadoxModAutoSyncEnabled;
        private CancellationTokenSource _steamCmdSetupCts;
        private bool _steamCmdSetupRunning;

        private void EnsureWorkshopTab()
        {
            if (DesignTimeHelper.IsDesignTime || tabControl == null || tabWorkshop != null)
                return;

            tabWorkshop = new TabPage
            {
                Name = "tabWorkshop",
                Text = "Workshop",
                Padding = new Padding(12),
                UseVisualStyleBackColor = true
            };

            grpWorkshopManager = new GroupBox
            {
                Name = "grpWorkshopManager",
                Text = "Workshop && Mod Manager",
                Location = new Point(12, 12),
                Size = new Size(568, 92),
                Padding = new Padding(12),
                TabIndex = 0,
                TabStop = false
            };

            chkWorkshopModManagerEnabled = new CheckBox
            {
                Name = "chkWorkshopModManagerEnabled",
                Text = "Enable Workshop && Mod Manager (downloads SteamCMD on next restart)",
                AutoSize = true,
                Location = new Point(16, 26),
                TabIndex = 0,
                UseVisualStyleBackColor = true
            };

            chkParadoxModAutoSyncEnabled = new CheckBox
            {
                Name = "chkParadoxModAutoSyncEnabled",
                Text = "Auto-sync Paradox / Stellaris mods (dlc_load.json && .mod) before launch",
                AutoSize = true,
                Location = new Point(16, 54),
                TabIndex = 1,
                UseVisualStyleBackColor = true
            };

            grpWorkshopManager.Controls.Add(chkWorkshopModManagerEnabled);
            grpWorkshopManager.Controls.Add(chkParadoxModAutoSyncEnabled);

            grpSteamCmdStatus = new GroupBox
            {
                Name = "grpSteamCmdStatus",
                Text = "SteamCMD Engine",
                Location = new Point(12, 116),
                Size = new Size(568, 126),
                Padding = new Padding(12),
                TabIndex = 1,
                TabStop = false
            };

            lblSteamCmdStatus = new Label
            {
                Name = "lblSteamCmdStatus",
                Text = "Checking SteamCMD status...",
                Location = new Point(16, 26),
                Size = new Size(534, 34),
                TabIndex = 0
            };

            btnSetupUpdateSteamCmd = new Button
            {
                Name = "btnSetupUpdateSteamCmd",
                Text = "Setup / Update SteamCMD Now",
                Location = new Point(16, 68),
                Size = new Size(210, 26),
                TabIndex = 1,
                UseVisualStyleBackColor = true
            };
            btnSetupUpdateSteamCmd.Click += OnSetupUpdateSteamCmd_Click;

            pbarSteamCmdSetup = new ProgressBar
            {
                Name = "pbarSteamCmdSetup",
                Location = new Point(238, 70),
                Size = new Size(312, 22),
                Style = ProgressBarStyle.Marquee,
                Visible = false,
                TabStop = false
            };

            grpSteamCmdStatus.Controls.Add(lblSteamCmdStatus);
            grpSteamCmdStatus.Controls.Add(btnSetupUpdateSteamCmd);
            grpSteamCmdStatus.Controls.Add(pbarSteamCmdSetup);

            tabWorkshop.Controls.Add(grpWorkshopManager);
            tabWorkshop.Controls.Add(grpSteamCmdStatus);
            tabControl.TabPages.Add(tabWorkshop);

            chkWorkshopModManagerEnabled.CheckedChanged += OnWorkshopSettingChanged;
            chkParadoxModAutoSyncEnabled.CheckedChanged += OnWorkshopSettingChanged;
        }

        private void ApplyWorkshopTooltips()
        {
            if (toolTip == null)
                return;

            ToolTipHelper.SetIfPresent(
                toolTip,
                chkWorkshopModManagerEnabled,
                "Enables per-game Workshop browser, mod load-order toggles, and SteamCMD downloads. SteamCMD is downloaded automatically on next restart if not already installed.");
            ToolTipHelper.SetIfPresent(
                toolTip,
                chkParadoxModAutoSyncEnabled,
                "Automatically writes Paradox .mod descriptors and dlc_load.json for supported games (Stellaris, HOI4, EU4, CK3, Victoria 3) before launching.");
            ToolTipHelper.SetIfPresent(
                toolTip,
                btnSetupUpdateSteamCmd,
                "Downloads or self-updates SteamCMD into the launcher's workshop folder immediately.");
        }

        private void LoadWorkshopSettings()
        {
            EnsureWorkshopTab();
            if (chkWorkshopModManagerEnabled == null)
                return;

            try
            {
                ApplicationSettings settings = _appDataService.LoadApplicationSettings();
                chkWorkshopModManagerEnabled.Checked = settings.WorkshopModManagerEnabled;
                chkParadoxModAutoSyncEnabled.Checked = settings.ParadoxModAutoSyncEnabled;
            }
            catch (Exception ex)
            {
                LogRedactionHelper.WriteDebug("Failed to load Workshop settings: " + ex.Message);
                chkWorkshopModManagerEnabled.Checked = false;
                chkParadoxModAutoSyncEnabled.Checked = true;
            }

            UpdateWorkshopSubControlsState();
            RefreshSteamCmdStatusLabel();
        }

        private void StoreInitialWorkshopState()
        {
            _initialWorkshopModManagerEnabled = chkWorkshopModManagerEnabled != null && chkWorkshopModManagerEnabled.Checked;
            _initialParadoxModAutoSyncEnabled = chkParadoxModAutoSyncEnabled == null || chkParadoxModAutoSyncEnabled.Checked;
        }

        private bool HasWorkshopChanges()
        {
            if (chkWorkshopModManagerEnabled == null)
                return false;

            if (chkWorkshopModManagerEnabled.Checked != _initialWorkshopModManagerEnabled)
                return true;
            if (chkParadoxModAutoSyncEnabled != null && chkParadoxModAutoSyncEnabled.Checked != _initialParadoxModAutoSyncEnabled)
                return true;

            return false;
        }

        private ValidationResult SaveWorkshopSettings()
        {
            if (chkWorkshopModManagerEnabled == null)
                return ValidationResult.Success();

            try
            {
                ApplicationSettings settings = _appDataService.LoadApplicationSettings();
                settings.WorkshopModManagerEnabled = chkWorkshopModManagerEnabled.Checked;
                settings.ParadoxModAutoSyncEnabled = chkParadoxModAutoSyncEnabled == null || chkParadoxModAutoSyncEnabled.Checked;
                return _appDataService.SaveApplicationSettings(settings);
            }
            catch (Exception ex)
            {
                return ValidationResult.Failure(ex.Message);
            }
        }

        private void OnWorkshopSettingChanged(object sender, EventArgs e)
        {
            UpdateWorkshopSubControlsState();
            if (!_isLoading)
                CheckForChanges();
        }

        private void UpdateWorkshopSubControlsState()
        {
            if (chkWorkshopModManagerEnabled == null)
                return;

            bool enabled = chkWorkshopModManagerEnabled.Checked;
            if (chkParadoxModAutoSyncEnabled != null)
                chkParadoxModAutoSyncEnabled.Enabled = enabled;
        }

        private void RefreshSteamCmdStatusLabel(string overrideMessage = null, bool? isSuccessOverride = null)
        {
            if (lblSteamCmdStatus == null)
                return;

            ThemeColors colors = _themeService != null
                ? _themeService.GetThemeColors(_themeService.EffectiveTheme)
                : null;
            Color fg = colors?.Foreground ?? SystemColors.ControlText;
            Color ok = colors?.SuccessColor ?? Color.Green;
            Color warn = colors?.WarningColor ?? Color.DarkOrange;

            if (!string.IsNullOrWhiteSpace(overrideMessage))
            {
                lblSteamCmdStatus.Text = overrideMessage;
                if (isSuccessOverride.HasValue)
                    lblSteamCmdStatus.ForeColor = isSuccessOverride.Value ? ok : warn;
                else
                    lblSteamCmdStatus.ForeColor = fg;
                return;
            }

            bool installed = false;
            try
            {
                installed = ServiceLocator.SteamCmdService.IsSteamCmdInstalled();
            }
            catch
            {
            }

            if (installed)
            {
                lblSteamCmdStatus.Text = "Status: SteamCMD is installed and ready (" + WorkshopConstants.SteamCmdDirectory + ")";
                lblSteamCmdStatus.ForeColor = ok;
            }
            else
            {
                lblSteamCmdStatus.Text = "Status: SteamCMD is not installed yet. Enable above and restart, or click Setup Now.";
                lblSteamCmdStatus.ForeColor = warn;
            }
        }

        private async void OnSetupUpdateSteamCmd_Click(object sender, EventArgs e)
        {
            if (_steamCmdSetupRunning)
            {
                CancelSteamCmdSetup();
                return;
            }

            _steamCmdSetupRunning = true;
            CancelSteamCmdSetup();
            _steamCmdSetupCts = CancellationTokenSource.CreateLinkedTokenSource(ServiceLocator.ApplicationLifetimeToken);
            CancellationToken token = _steamCmdSetupCts.Token;

            btnSetupUpdateSteamCmd.Text = "Cancel Setup";
            pbarSteamCmdSetup.Visible = true;
            RefreshSteamCmdStatusLabel("Starting SteamCMD setup / update...", null);

            var progress = new Progress<string>(status =>
            {
                if (IsDisposed || Disposing || string.IsNullOrWhiteSpace(status))
                    return;
                RefreshSteamCmdStatusLabel(status, null);
            });

            try
            {
                var steamCmdService = ServiceLocator.SteamCmdService;
                bool alreadyInstalled = steamCmdService.IsSteamCmdInstalled();
                bool ok = alreadyInstalled
                    ? await steamCmdService.UpdateSteamCmdAsync(progress, token).ConfigureAwait(true)
                    : await steamCmdService.EnsureSteamCmdInstalledAsync(progress, token).ConfigureAwait(true);

                if (IsDisposed || Disposing)
                    return;

                if (ok)
                {
                    RefreshSteamCmdStatusLabel("SteamCMD is installed and up to date.", true);
                }
                else
                {
                    RefreshSteamCmdStatusLabel("SteamCMD setup did not complete. Check console.log for details.", false);
                }
            }
            catch (OperationCanceledException)
            {
                if (!IsDisposed && !Disposing)
                    RefreshSteamCmdStatusLabel("SteamCMD setup cancelled.", false);
            }
            catch (Exception ex)
            {
                Program.LogService?.LogError("Manual SteamCMD setup failed", ex);
                if (!IsDisposed && !Disposing)
                {
                    RefreshSteamCmdStatusLabel("SteamCMD setup failed: " + ex.Message, false);
                    FormMessageBoxHelper.ShowIfAlive(
                        this,
                        "SteamCMD setup failed:\n\n" + ex.Message,
                        "SteamCMD Setup",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error);
                }
            }
            finally
            {
                _steamCmdSetupRunning = false;
                if (!IsDisposed && !Disposing)
                {
                    pbarSteamCmdSetup.Visible = false;
                    btnSetupUpdateSteamCmd.Text = "Setup / Update SteamCMD Now";
                }
            }
        }

        private void CancelSteamCmdSetup()
        {
            if (_steamCmdSetupCts == null)
                return;

            try
            {
                _steamCmdSetupCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            _steamCmdSetupCts.Dispose();
            _steamCmdSetupCts = null;
        }
    }
}
