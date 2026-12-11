using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using SmartGoldbergEmu.Constants;
using SmartGoldbergEmu.Extensions;
using SmartGoldbergEmu.Helpers;
using SmartGoldbergEmu.Models;
using SmartGoldbergEmu.Services;

namespace SmartGoldbergEmu.Forms
{
    partial class GameSettingsForm
    {
        private Panel pnlWorkshopModsToolbar;
        private Button btnModMoveUp;
        private Button btnModMoveDown;
        private Button btnBrowseWorkshop;
        private Button btnUpdateWorkshopMods;
        private Button btnSyncParadoxMods;
        private Panel pnlModpackSyncToolbar;
        private Button btnSyncFromHub;
        private Button btnPushToHub;
        private Button btnCopyShareCode;
        private Button btnImportShareCode;
        private Label lblParadoxSyncStatus;

        private bool _workshopModsControlsCreated;
        private bool _workshopModsLayoutApplied;
        private bool _suppressWorkshopModItemChecked;
        private GameModsManifest _workshopModsManifest;
        private int _originalModsListTop;
        private int _originalModsListHeight;
        private CancellationTokenSource _modpackSyncCts;
        private bool _modpackSyncRunning;
        private string _pendingModpackStatusMessage;
        private bool? _pendingModpackStatusSuccess;

        private bool IsWorkshopModManagerEnabledForUi()
        {
            if (DesignTimeHelper.IsDesignTime)
                return false;
            try
            {
                return ServiceLocator.AppDataService != null
                    && ServiceLocator.AppDataService.GetWorkshopModManagerEnabled();
            }
            catch
            {
                return false;
            }
        }

        private void EnsureWorkshopModsTabControls()
        {
            if (DesignTimeHelper.IsDesignTime || grpMods == null || lstModsSummary == null || _workshopModsControlsCreated)
                return;

            _originalModsListTop = lstModsSummary.Top;
            _originalModsListHeight = lstModsSummary.Height;

            pnlWorkshopModsToolbar = new Panel
            {
                Name = "pnlWorkshopModsToolbar",
                Location = new Point(13, 100),
                Size = new Size(lstModsSummary.Width, 30),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Visible = false
            };

            btnModMoveUp = new Button
            {
                Name = "btnModMoveUp",
                Text = "Move Up",
                Location = new Point(0, 3),
                Size = new Size(72, 23),
                Enabled = false,
                UseVisualStyleBackColor = true
            };
            btnModMoveUp.Click += OnModMoveUp_Click;

            btnModMoveDown = new Button
            {
                Name = "btnModMoveDown",
                Text = "Move Down",
                Location = new Point(78, 3),
                Size = new Size(84, 23),
                Enabled = false,
                UseVisualStyleBackColor = true
            };
            btnModMoveDown.Click += OnModMoveDown_Click;

            btnBrowseWorkshop = new Button
            {
                Name = "btnBrowseWorkshop",
                Text = "Browse Workshop...",
                Location = new Point(174, 3),
                Size = new Size(134, 23),
                UseVisualStyleBackColor = true
            };
            btnBrowseWorkshop.Click += OnBrowseWorkshop_Click;

            btnUpdateWorkshopMods = new Button
            {
                Name = "btnUpdateWorkshopMods",
                Text = "Update Mods",
                Location = new Point(314, 3),
                Size = new Size(98, 23),
                UseVisualStyleBackColor = true
            };
            btnUpdateWorkshopMods.Click += OnUpdateWorkshopMods_Click;

            btnSyncParadoxMods = new Button
            {
                Name = "btnSyncParadoxMods",
                Text = "Sync Paradox Mods",
                Location = new Point(418, 3),
                Size = new Size(132, 23),
                Visible = false,
                UseVisualStyleBackColor = true
            };
            btnSyncParadoxMods.Click += OnSyncParadoxMods_Click;

            pnlWorkshopModsToolbar.Controls.Add(btnModMoveUp);
            pnlWorkshopModsToolbar.Controls.Add(btnModMoveDown);
            pnlWorkshopModsToolbar.Controls.Add(btnBrowseWorkshop);
            pnlWorkshopModsToolbar.Controls.Add(btnUpdateWorkshopMods);
            pnlWorkshopModsToolbar.Controls.Add(btnSyncParadoxMods);

            pnlModpackSyncToolbar = new Panel
            {
                Name = "pnlModpackSyncToolbar",
                Location = new Point(13, 132),
                Size = new Size(lstModsSummary.Width, 30),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Visible = false
            };

            btnSyncFromHub = new Button
            {
                Name = "btnSyncFromHub",
                Text = "Sync from Hub",
                Location = new Point(0, 3),
                Size = new Size(108, 23),
                UseVisualStyleBackColor = true
            };
            btnSyncFromHub.Click += OnSyncFromHub_Click;

            btnPushToHub = new Button
            {
                Name = "btnPushToHub",
                Text = "Push to Hub",
                Location = new Point(114, 3),
                Size = new Size(96, 23),
                UseVisualStyleBackColor = true
            };
            btnPushToHub.Click += OnPushToHub_Click;

            btnCopyShareCode = new Button
            {
                Name = "btnCopyShareCode",
                Text = "Copy Code",
                Location = new Point(216, 3),
                Size = new Size(92, 23),
                UseVisualStyleBackColor = true
            };
            btnCopyShareCode.Click += OnCopyShareCode_Click;

            btnImportShareCode = new Button
            {
                Name = "btnImportShareCode",
                Text = "Import Code...",
                Location = new Point(314, 3),
                Size = new Size(106, 23),
                UseVisualStyleBackColor = true
            };
            btnImportShareCode.Click += OnImportShareCode_Click;

            pnlModpackSyncToolbar.Controls.Add(btnSyncFromHub);
            pnlModpackSyncToolbar.Controls.Add(btnPushToHub);
            pnlModpackSyncToolbar.Controls.Add(btnCopyShareCode);
            pnlModpackSyncToolbar.Controls.Add(btnImportShareCode);

            lblParadoxSyncStatus = new Label
            {
                Name = "lblParadoxSyncStatus",
                Text = string.Empty,
                Location = new Point(13, grpMods.ClientSize.Height - 28),
                Size = new Size(lstModsSummary.Width, 20),
                Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                Visible = false
            };

            grpMods.Controls.Add(pnlWorkshopModsToolbar);
            grpMods.Controls.Add(pnlModpackSyncToolbar);
            grpMods.Controls.Add(lblParadoxSyncStatus);

            ToolTipHelper.SetIfPresent(
                toolTip,
                btnSyncFromHub,
                "Download missing mods and apply the load order published on your configured Friend Hub.");
            ToolTipHelper.SetIfPresent(
                toolTip,
                btnPushToHub,
                "Publish your current enabled mods and load order to the configured Friend Hub (requires Admin permission).");
            ToolTipHelper.SetIfPresent(
                toolTip,
                btnCopyShareCode,
                "Copy an offline SGE1:... Share Code containing this game's modpack to the clipboard.");
            ToolTipHelper.SetIfPresent(
                toolTip,
                btnImportShareCode,
                "Paste an SGE1:... Share Code from a friend to download and apply their modpack.");

            lstModsSummary.ItemChecked += LstModsSummary_ItemChecked;
            lstModsSummary.SelectedIndexChanged += LstModsSummary_SelectedIndexChanged;

            _workshopModsControlsCreated = true;
            ApplyWorkshopModsLayoutForCurrentState();
        }

        private void ApplyWorkshopModsLayoutForCurrentState()
        {
            if (!_workshopModsControlsCreated || lstModsSummary == null || grpMods == null)
                return;

            bool workshopEnabled = IsWorkshopModManagerEnabledForUi() && HasCurrentGameWithValidAppId();
            bool isParadox = workshopEnabled
                && _gameConfig != null
                && WorkshopConstants.IsSupportedParadoxGame(_gameConfig.AppId);

            pnlWorkshopModsToolbar.Visible = workshopEnabled;
            if (pnlModpackSyncToolbar != null)
                pnlModpackSyncToolbar.Visible = workshopEnabled;
            btnSyncParadoxMods.Visible = isParadox;
            lblParadoxSyncStatus.Visible = workshopEnabled;
            if (lstModsSummary.CheckBoxes != workshopEnabled)
                lstModsSummary.CheckBoxes = workshopEnabled;

            const int toolbarExtraHeight = 66;
            const int statusExtraHeight = 26;

            int desiredTop = workshopEnabled ? (_originalModsListTop + toolbarExtraHeight) : _originalModsListTop;
            int bottomMargin = workshopEnabled ? (13 + statusExtraHeight) : 13;
            int desiredHeight = Math.Max(120, grpMods.ClientSize.Height - desiredTop - bottomMargin);

            if (lstModsSummary.Top != desiredTop || lstModsSummary.Height != desiredHeight || _workshopModsLayoutApplied != workshopEnabled)
            {
                lstModsSummary.Top = desiredTop;
                lstModsSummary.Height = desiredHeight;
                _workshopModsLayoutApplied = workshopEnabled;
            }

            if (workshopEnabled)
            {
                lblParadoxSyncStatus.Top = grpMods.ClientSize.Height - 28;
                lblParadoxSyncStatus.Width = lstModsSummary.Width;
            }
        }

        private bool TryRefreshWorkshopManagedModsList()
        {
            EnsureWorkshopModsTabControls();
            ApplyWorkshopModsLayoutForCurrentState();

            if (!IsWorkshopModManagerEnabledForUi() || !HasCurrentGameWithValidAppId())
                return false;

            ulong appId = _gameConfig.AppId;
            GameModStateService modStateService = ServiceLocator.GameModStateService;
            if (modStateService == null)
                return false;

            string selectedFolderName = null;
            if (lstModsSummary != null && lstModsSummary.SelectedItems.Count == 1)
            {
                var selectedEntry = lstModsSummary.SelectedItems[0].Tag as GameModEntry;
                if (selectedEntry != null)
                    selectedFolderName = selectedEntry.FolderName;
            }

            CancelModsListResolve();
            _modsListResolveCts = CancellationTokenSource.CreateLinkedTokenSource(
                ServiceLocator.ApplicationLifetimeToken);
            CancellationToken token = _modsListResolveCts.Token;

            if (lblParadoxSyncStatus != null && lblParadoxSyncStatus.Visible)
                SetParadoxSyncStatusMessage("Loading mods...", isSuccess: null);

            if (_workshopModsManifest == null && lstModsSummary != null && lstModsSummary.Items.Count == 0)
            {
                _suppressWorkshopModItemChecked = true;
                try
                {
                    lstModsSummary.Items.Add(new ListViewItem(new[] { string.Empty, "Loading mods...", string.Empty }));
                }
                finally
                {
                    _suppressWorkshopModItemChecked = false;
                }
            }
            UpdateModOrderButtonsState();

            _ = Task.Run(() => ReconcileWorkshopModsInBackground(modStateService, appId, selectedFolderName, token), token)
                .ForgetFaults(Program.LogService, nameof(TryRefreshWorkshopManagedModsList));

            return true;
        }

        private void ReconcileWorkshopModsInBackground(
            GameModStateService modStateService,
            ulong appId,
            string selectedFolderName,
            CancellationToken token)
        {
            if (token.IsCancellationRequested)
                return;

            GameModsManifest manifest;
            try
            {
                manifest = modStateService.ReconcileWithDisk(appId, persistIfChanged: true);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                LogWarningWithExceptionMessage("Failed to load Workshop mods manifest", ex);
                if (token.IsCancellationRequested || IsDisposed || Disposing || !IsHandleCreated)
                    return;

                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        if (token.IsCancellationRequested || IsDisposed || Disposing)
                            return;
                        if (_workshopModsManifest == null)
                            RebuildWorkshopManagedModsListView(selectedFolderName: null);
                        if (lblParadoxSyncStatus != null && lblParadoxSyncStatus.Visible)
                            SetParadoxSyncStatusMessage("Failed to load mods list.", isSuccess: false);
                    }));
                }
                catch (ObjectDisposedException)
                {
                }
                catch (InvalidOperationException)
                {
                }
                return;
            }

            if (token.IsCancellationRequested || IsDisposed || Disposing || !IsHandleCreated)
                return;

            try
            {
                BeginInvoke(new Action(() =>
                {
                    if (token.IsCancellationRequested || IsDisposed || Disposing)
                        return;
                    if (_gameConfig == null || _gameConfig.AppId != appId)
                        return;

                    _workshopModsManifest = manifest;
                    RebuildWorkshopManagedModsListView(selectedFolderName);
                    if (!string.IsNullOrEmpty(_pendingModpackStatusMessage))
                    {
                        string msg = _pendingModpackStatusMessage;
                        bool? ok = _pendingModpackStatusSuccess;
                        _pendingModpackStatusMessage = null;
                        _pendingModpackStatusSuccess = null;
                        SetParadoxSyncStatusMessage(msg, ok);
                    }
                    else
                    {
                        UpdateParadoxSyncStatusHint();
                    }
                }));
            }
            catch (ObjectDisposedException)
            {
            }
            catch (InvalidOperationException)
            {
            }
        }

        private void RebuildWorkshopManagedModsListView(string selectedFolderName)
        {
            if (lstModsSummary == null)
                return;

            _suppressWorkshopModItemChecked = true;
            lstModsSummary.BeginUpdate();
            try
            {
                lstModsSummary.Items.Clear();

                List<GameModEntry> mods = _workshopModsManifest != null && _workshopModsManifest.Mods != null
                    ? _workshopModsManifest.Mods
                    : new List<GameModEntry>();

                for (int i = 0; i < mods.Count; i++)
                {
                    GameModEntry entry = mods[i];
                    if (entry == null)
                        continue;

                    string idDisplay = !string.IsNullOrWhiteSpace(entry.WorkshopId)
                        ? entry.WorkshopId
                        : (!string.IsNullOrWhiteSpace(entry.ModId) ? entry.ModId : ModsListNoIdDisplay);
                    string nameDisplay = !string.IsNullOrWhiteSpace(entry.Name)
                        ? entry.Name
                        : (entry.FolderName ?? string.Empty);
                    string sourceLabel = string.IsNullOrWhiteSpace(entry.Source) ? "Local" : entry.Source;
                    string orderText = $"#{i + 1} ({sourceLabel})";

                    var item = new ListViewItem(new[] { idDisplay, nameDisplay, orderText })
                    {
                        Checked = entry.Enabled,
                        Tag = entry,
                        ToolTipText = entry.FolderName ?? nameDisplay
                    };

                    if (!string.IsNullOrEmpty(selectedFolderName)
                        && string.Equals(entry.FolderName, selectedFolderName, StringComparison.OrdinalIgnoreCase))
                    {
                        item.Selected = true;
                        item.Focused = true;
                    }

                    lstModsSummary.Items.Add(item);
                }
            }
            finally
            {
                lstModsSummary.EndUpdate();
                _suppressWorkshopModItemChecked = false;
            }

            lstModsSummary_Resize(lstModsSummary, EventArgs.Empty);
            UpdateModOrderButtonsState();
        }

        private void LstModsSummary_ItemChecked(object sender, ItemCheckedEventArgs e)
        {
            if (_suppressWorkshopModItemChecked || !IsWorkshopModManagerEnabledForUi() || !HasCurrentGameWithValidAppId())
                return;

            var entry = e.Item != null ? e.Item.Tag as GameModEntry : null;
            if (entry == null || _workshopModsManifest == null)
                return;

            entry.Enabled = e.Item.Checked;
            PersistWorkshopModsManifest();
            UpdateParadoxSyncStatusHint();
        }

        private void LstModsSummary_SelectedIndexChanged(object sender, EventArgs e)
        {
            UpdateModOrderButtonsState();
        }

        private void UpdateModOrderButtonsState()
        {
            if (btnModMoveUp == null || btnModMoveDown == null || lstModsSummary == null)
                return;

            bool hasSingleSelection = !_modpackSyncRunning
                && IsWorkshopModManagerEnabledForUi()
                && lstModsSummary.SelectedIndices.Count == 1;
            int idx = hasSingleSelection ? lstModsSummary.SelectedIndices[0] : -1;

            btnModMoveUp.Enabled = hasSingleSelection && idx > 0;
            btnModMoveDown.Enabled = hasSingleSelection && idx >= 0 && idx < lstModsSummary.Items.Count - 1;
        }

        private void OnModMoveUp_Click(object sender, EventArgs e)
        {
            MoveSelectedModByOffset(-1);
        }

        private void OnModMoveDown_Click(object sender, EventArgs e)
        {
            MoveSelectedModByOffset(1);
        }

        private void MoveSelectedModByOffset(int delta)
        {
            if (!IsWorkshopModManagerEnabledForUi() || !HasCurrentGameWithValidAppId() || _workshopModsManifest == null)
                return;
            if (lstModsSummary == null || lstModsSummary.SelectedIndices.Count != 1)
                return;

            int index = lstModsSummary.SelectedIndices[0];
            int targetIndex = index + delta;
            if (index < 0 || targetIndex < 0 || targetIndex >= _workshopModsManifest.Mods.Count)
                return;

            GameModEntry moved = _workshopModsManifest.Mods[index];
            _workshopModsManifest.Mods[index] = _workshopModsManifest.Mods[targetIndex];
            _workshopModsManifest.Mods[targetIndex] = moved;

            for (int i = 0; i < _workshopModsManifest.Mods.Count; i++)
            {
                if (_workshopModsManifest.Mods[i] != null)
                    _workshopModsManifest.Mods[i].LoadOrder = i;
            }

            PersistWorkshopModsManifest();
            RebuildWorkshopManagedModsListView(moved != null ? moved.FolderName : null);
            if (targetIndex >= 0 && targetIndex < lstModsSummary.Items.Count)
                lstModsSummary.EnsureVisible(targetIndex);
        }

        private void PersistWorkshopModsManifest()
        {
            if (!HasCurrentGameWithValidAppId() || _workshopModsManifest == null)
                return;

            try
            {
                ServiceLocator.GameModStateService.SaveManifest(_gameConfig.AppId, _workshopModsManifest);
            }
            catch (Exception ex)
            {
                LogAndShowModsWarning("Failed to save mod list state", "Workshop Mods", ex);
            }
        }

        private void OnBrowseWorkshop_Click(object sender, EventArgs e)
        {
            if (!HasCurrentGameWithValidAppId())
                return;

            string gameName = txtGameName != null && !string.IsNullOrWhiteSpace(txtGameName.Text)
                ? txtGameName.Text.Trim()
                : (_gameConfig.AppName ?? ("App " + _gameConfig.AppId));

            using (var browser = new WorkshopBrowserForm(_gameConfig.AppId, gameName, null, _themeService))
            {
                browser.ShowDialog(this);
                if (browser.ModsChanged)
                    RefreshModsSummaryList();
            }
        }

        private void OnUpdateWorkshopMods_Click(object sender, EventArgs e)
        {
            if (!HasCurrentGameWithValidAppId())
                return;

            var workshopIds = new List<string>();
            if (_workshopModsManifest != null && _workshopModsManifest.Mods != null)
            {
                foreach (GameModEntry entry in _workshopModsManifest.Mods)
                {
                    if (entry != null && !string.IsNullOrWhiteSpace(entry.WorkshopId))
                        workshopIds.Add(entry.WorkshopId.Trim());
                }
            }

            workshopIds = workshopIds.Distinct(StringComparer.Ordinal).ToList();
            if (workshopIds.Count == 0)
            {
                FormMessageBoxHelper.ShowIfAlive(
                    this,
                    "No Steam Workshop mods with a Workshop ID were found for this game.\n\nUse 'Browse Workshop...' to download mods first.",
                    "Update Workshop Mods",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }

            string gameName = txtGameName != null && !string.IsNullOrWhiteSpace(txtGameName.Text)
                ? txtGameName.Text.Trim()
                : (_gameConfig.AppName ?? ("App " + _gameConfig.AppId));

            using (var browser = new WorkshopBrowserForm(_gameConfig.AppId, gameName, workshopIds, _themeService))
            {
                browser.ShowDialog(this);
                if (browser.ModsChanged)
                    RefreshModsSummaryList();
            }
        }

        private void OnSyncParadoxMods_Click(object sender, EventArgs e)
        {
            if (!HasCurrentGameWithValidAppId())
                return;

            try
            {
                PersistWorkshopModsManifest();
                ParadoxModSyncResult result = ServiceLocator.ParadoxModSyncService.SyncMods(_gameConfig.AppId);
                if (result == null)
                    return;

                if (result.Succeeded)
                {
                    SetParadoxSyncStatusMessage(
                        $"Synced {result.SyncedModCount} enabled mod(s) for {result.GameDisplayName} to dlc_load.json.",
                        isSuccess: true);
                }
                else
                {
                    SetParadoxSyncStatusMessage(
                        "Paradox sync failed: " + (result.ErrorMessage ?? "unknown error"),
                        isSuccess: false);
                    FormMessageBoxHelper.ShowIfAlive(
                        this,
                        "Paradox mod sync failed:\n\n" + (result.ErrorMessage ?? "Unknown error."),
                        "Sync Paradox Mods",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                }
            }
            catch (Exception ex)
            {
                LogAndShowModsWarning("Paradox mod sync failed", "Sync Paradox Mods", ex);
            }
        }

        private void UpdateParadoxSyncStatusHint()
        {
            if (lblParadoxSyncStatus == null || !lblParadoxSyncStatus.Visible || !HasCurrentGameWithValidAppId())
                return;

            int enabledCount = _workshopModsManifest != null && _workshopModsManifest.Mods != null
                ? _workshopModsManifest.Mods.Count(m => m != null && m.Enabled)
                : 0;

            ParadoxGameSpec spec = WorkshopConstants.FindParadoxGame(_gameConfig.AppId);
            if (spec == null)
            {
                SetParadoxSyncStatusMessage(
                    $"{enabledCount} enabled mod(s) - ready for Friend Hub or Share Code sync.",
                    isSuccess: null);
                return;
            }

            bool autoSync = ServiceLocator.AppDataService != null && ServiceLocator.AppDataService.GetParadoxModAutoSyncEnabled();
            string autoNote = autoSync ? "auto-sync on launch is ON" : "auto-sync on launch is OFF";
            SetParadoxSyncStatusMessage(
                $"{spec.DisplayName}: {enabledCount} enabled mod(s) ({autoNote}).",
                isSuccess: null);
        }

        private async void OnSyncFromHub_Click(object sender, EventArgs e)
        {
            if (!HasCurrentGameWithValidAppId() || _modpackSyncRunning)
                return;

            string hubUrl = GetConfiguredFriendHubUrl();
            if (string.IsNullOrWhiteSpace(hubUrl))
            {
                const int idImportCode = 100;
                AppTaskDialogResult promptResult = AppTaskDialogForm.Show(
                    this,
                    new AppTaskDialogRequest
                    {
                        WindowTitle = "Sync from Friend Hub",
                        Content = "Friend Hub URL is not configured.\n\nSet your Friend Hub URL in Settings -> Network & Hub, or import a Share Code (SGE1:...) instead.",
                        Icon = MessageBoxIcon.Information,
                        Buttons = new List<AppTaskDialogButton>
                        {
                            new AppTaskDialogButton(idImportCode, "Import Code...") { IsDefault = true },
                            new AppTaskDialogButton(TaskDialogHelper.IdCancel, "Close") { IsCancel = true }
                        }
                    });

                if (promptResult.ButtonId == idImportCode && !IsDisposed && !Disposing)
                    OnImportShareCode_Click(sender, e);
                return;
            }

            ulong appId = _gameConfig.AppId;
            CancelModpackSync();
            _modpackSyncCts = CancellationTokenSource.CreateLinkedTokenSource(ServiceLocator.ApplicationLifetimeToken);
            CancellationToken token = _modpackSyncCts.Token;

            SetModpackSyncBusy(true);
            SetParadoxSyncStatusMessage("Fetching modpack from Friend Hub...", isSuccess: null);

            try
            {
                RemoteModpackResult remotePack = await ServiceLocator.ModpackSyncService
                    .FetchModpackFromHubAsync(hubUrl, appId, token)
                    .ConfigureAwait(true);

                if (token.IsCancellationRequested || IsDisposed || Disposing)
                    return;

                if (remotePack == null || !remotePack.Succeeded)
                {
                    string err = remotePack != null && !string.IsNullOrWhiteSpace(remotePack.ErrorMessage)
                        ? remotePack.ErrorMessage
                        : "Failed to fetch modpack from Friend Hub.";
                    SetParadoxSyncStatusMessage(err, isSuccess: false);
                    FormMessageBoxHelper.ShowIfAlive(
                        this,
                        err,
                        "Sync from Hub",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                    return;
                }

                await ApplyRemoteModpackWithUiAsync(appId, remotePack, "Sync from Hub", token).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                if (!IsDisposed && !Disposing)
                    SetParadoxSyncStatusMessage("Modpack sync cancelled.", isSuccess: false);
            }
            catch (Exception ex)
            {
                Program.LogService?.LogError("Sync from Friend Hub failed", ex);
                if (!IsDisposed && !Disposing)
                {
                    SetParadoxSyncStatusMessage("Sync failed: " + ex.Message, isSuccess: false);
                    FormMessageBoxHelper.ShowIfAlive(
                        this,
                        "Sync from Hub failed:\n\n" + ex.Message,
                        "Sync from Hub",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                }
            }
            finally
            {
                CancelModpackSync();
                if (!IsDisposed && !Disposing)
                    SetModpackSyncBusy(false);
            }
        }

        private async void OnPushToHub_Click(object sender, EventArgs e)
        {
            if (!HasCurrentGameWithValidAppId() || _modpackSyncRunning)
                return;

            string hubUrl = GetConfiguredFriendHubUrl();
            if (string.IsNullOrWhiteSpace(hubUrl))
            {
                FormMessageBoxHelper.ShowIfAlive(
                    this,
                    "Friend Hub URL is not configured.\n\nSet it in Settings -> Network & Hub before pushing a modpack.",
                    "Push to Hub",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }

            ulong appId = _gameConfig.AppId;
            if (_workshopModsManifest == null)
            {
                try
                {
                    _workshopModsManifest = ServiceLocator.GameModStateService.ReconcileWithDisk(appId, persistIfChanged: true);
                }
                catch (Exception ex)
                {
                    LogAndShowModsWarning("Failed to prepare mod manifest", "Push to Hub", ex);
                    return;
                }
            }

            PersistWorkshopModsManifest();
            string gameName = GetCurrentGameDisplayName();
            string adminToken = GetConfiguredFriendHubAdminToken();

            CancelModpackSync();
            _modpackSyncCts = CancellationTokenSource.CreateLinkedTokenSource(ServiceLocator.ApplicationLifetimeToken);
            CancellationToken token = _modpackSyncCts.Token;

            SetModpackSyncBusy(true);
            SetParadoxSyncStatusMessage("Pushing modpack to Friend Hub...", isSuccess: null);

            try
            {
                RemoteModpackResult pushResult = await ServiceLocator.ModpackSyncService
                    .PushModpackToHubAsync(hubUrl, adminToken, appId, gameName, _workshopModsManifest, token)
                    .ConfigureAwait(true);

                if (token.IsCancellationRequested || IsDisposed || Disposing)
                    return;

                if (pushResult != null && pushResult.Succeeded)
                {
                    List<GameModEntry> pushedMods = pushResult.Mods != null
                        ? pushResult.Mods
                        : (_workshopModsManifest != null ? _workshopModsManifest.Mods : null);
                    int enabledCount = pushedMods != null ? pushedMods.Count(m => m != null && m.Enabled) : 0;
                    string hashPart = !string.IsNullOrWhiteSpace(pushResult.Hash)
                        ? " (#" + pushResult.Hash + ")"
                        : string.Empty;
                    string msg = string.Format(
                        CultureInfo.InvariantCulture,
                        "Pushed {0} enabled mod(s) to Friend Hub{1}.",
                        enabledCount,
                        hashPart);

                    SetParadoxSyncStatusMessage(msg, isSuccess: true);
                    FormMessageBoxHelper.ShowIfAlive(
                        this,
                        msg,
                        "Push to Hub",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                }
                else
                {
                    string err = pushResult != null && !string.IsNullOrWhiteSpace(pushResult.ErrorMessage)
                        ? pushResult.ErrorMessage
                        : "Failed to push modpack to Friend Hub.";
                    SetParadoxSyncStatusMessage(err, isSuccess: false);
                    FormMessageBoxHelper.ShowIfAlive(
                        this,
                        err,
                        "Push to Hub",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                }
            }
            catch (OperationCanceledException)
            {
                if (!IsDisposed && !Disposing)
                    SetParadoxSyncStatusMessage("Push to Hub cancelled.", isSuccess: false);
            }
            catch (Exception ex)
            {
                Program.LogService?.LogError("Push modpack to Friend Hub failed", ex);
                if (!IsDisposed && !Disposing)
                {
                    SetParadoxSyncStatusMessage("Push failed: " + ex.Message, isSuccess: false);
                    FormMessageBoxHelper.ShowIfAlive(
                        this,
                        "Push to Hub failed:\n\n" + ex.Message,
                        "Push to Hub",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                }
            }
            finally
            {
                CancelModpackSync();
                if (!IsDisposed && !Disposing)
                    SetModpackSyncBusy(false);
            }
        }

        private void OnCopyShareCode_Click(object sender, EventArgs e)
        {
            if (!HasCurrentGameWithValidAppId() || _modpackSyncRunning)
                return;

            ulong appId = _gameConfig.AppId;
            if (_workshopModsManifest == null)
            {
                try
                {
                    _workshopModsManifest = ServiceLocator.GameModStateService.ReconcileWithDisk(appId, persistIfChanged: false);
                }
                catch (Exception ex)
                {
                    LogAndShowModsWarning("Failed to load mods manifest", "Copy Share Code", ex);
                    return;
                }
            }

            PersistWorkshopModsManifest();

            List<GameModEntry> mods = _workshopModsManifest != null && _workshopModsManifest.Mods != null
                ? _workshopModsManifest.Mods
                : new List<GameModEntry>();
            string gameName = GetCurrentGameDisplayName();
            string code = ModpackSyncService.EncodeShareCode(appId, gameName, mods);

            try
            {
                Clipboard.SetText(code, TextDataFormat.UnicodeText);
                int enabledCount = mods.Count(m => m != null && m.Enabled);
                SetParadoxSyncStatusMessage(
                    string.Format(CultureInfo.InvariantCulture, "Copied share code ({0} enabled mod(s)) to clipboard.", enabledCount),
                    isSuccess: true);
            }
            catch (Exception ex)
            {
                LogAndShowModsWarning("Failed to copy share code to clipboard", "Copy Share Code", ex);
            }
        }

        private async void OnImportShareCode_Click(object sender, EventArgs e)
        {
            if (!HasCurrentGameWithValidAppId() || _modpackSyncRunning)
                return;

            ulong appId = _gameConfig.AppId;
            string gameName = GetCurrentGameDisplayName();
            RemoteModpackResult decoded;

            using (var dialog = new ModpackShareCodeDialog(appId, gameName, _themeService))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK || dialog.DecodedPack == null)
                    return;
                decoded = dialog.DecodedPack;
            }

            if (decoded.AppId != 0 && decoded.AppId != appId)
            {
                string mismatchMsg = string.Format(
                    CultureInfo.InvariantCulture,
                    "Share code is for AppID {0}, which does not match this game's AppID {1}.",
                    decoded.AppId,
                    appId);
                SetParadoxSyncStatusMessage(mismatchMsg, isSuccess: false);
                FormMessageBoxHelper.ShowIfAlive(
                    this,
                    mismatchMsg,
                    "Import Share Code",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return;
            }

            CancelModpackSync();
            _modpackSyncCts = CancellationTokenSource.CreateLinkedTokenSource(ServiceLocator.ApplicationLifetimeToken);
            CancellationToken token = _modpackSyncCts.Token;

            SetModpackSyncBusy(true);
            SetParadoxSyncStatusMessage("Applying modpack from Share Code...", isSuccess: null);

            try
            {
                await ApplyRemoteModpackWithUiAsync(appId, decoded, "Import Share Code", token).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                if (!IsDisposed && !Disposing)
                    SetParadoxSyncStatusMessage("Share Code import cancelled.", isSuccess: false);
            }
            catch (Exception ex)
            {
                Program.LogService?.LogError("Share Code import failed", ex);
                if (!IsDisposed && !Disposing)
                {
                    SetParadoxSyncStatusMessage("Import failed: " + ex.Message, isSuccess: false);
                    FormMessageBoxHelper.ShowIfAlive(
                        this,
                        "Failed to apply Share Code:\n\n" + ex.Message,
                        "Import Share Code",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                }
            }
            finally
            {
                CancelModpackSync();
                if (!IsDisposed && !Disposing)
                    SetModpackSyncBusy(false);
            }
        }

        private async Task ApplyRemoteModpackWithUiAsync(
            ulong appId,
            RemoteModpackResult remotePack,
            string dialogTitle,
            CancellationToken token)
        {
            var progress = new Progress<string>(status =>
            {
                if (token.IsCancellationRequested || IsDisposed || Disposing || string.IsNullOrWhiteSpace(status))
                    return;
                SetParadoxSyncStatusMessage(status, isSuccess: null);
            });

            ModpackApplyResult applyResult = await ServiceLocator.ModpackSyncService
                .ApplyModpackAsync(appId, remotePack, progress, token)
                .ConfigureAwait(true);

            if (token.IsCancellationRequested || IsDisposed || Disposing)
                return;

            if (applyResult != null && applyResult.Succeeded)
            {
                string summary = !string.IsNullOrWhiteSpace(applyResult.SummaryMessage)
                    ? applyResult.SummaryMessage
                    : string.Format(
                        CultureInfo.InvariantCulture,
                        "Applied modpack: {0} enabled mod(s).",
                        applyResult.EnabledModsCount);

                _pendingModpackStatusMessage = summary;
                _pendingModpackStatusSuccess = true;
                RefreshModsSummaryList();
                SetParadoxSyncStatusMessage(summary, isSuccess: true);

                FormMessageBoxHelper.ShowIfAlive(
                    this,
                    summary,
                    dialogTitle,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            else
            {
                string err = applyResult != null && !string.IsNullOrWhiteSpace(applyResult.ErrorMessage)
                    ? applyResult.ErrorMessage
                    : "Failed to apply modpack.";
                SetParadoxSyncStatusMessage(err, isSuccess: false);
                FormMessageBoxHelper.ShowIfAlive(
                    this,
                    err,
                    dialogTitle,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
        }

        private void SetModpackSyncBusy(bool busy)
        {
            _modpackSyncRunning = busy;
            bool controlsEnabled = !busy;

            if (btnSyncFromHub != null)
                btnSyncFromHub.Enabled = controlsEnabled;
            if (btnPushToHub != null)
                btnPushToHub.Enabled = controlsEnabled;
            if (btnCopyShareCode != null)
                btnCopyShareCode.Enabled = controlsEnabled;
            if (btnImportShareCode != null)
                btnImportShareCode.Enabled = controlsEnabled;
            if (btnBrowseWorkshop != null)
                btnBrowseWorkshop.Enabled = controlsEnabled;
            if (btnUpdateWorkshopMods != null)
                btnUpdateWorkshopMods.Enabled = controlsEnabled;
            if (btnSyncParadoxMods != null)
                btnSyncParadoxMods.Enabled = controlsEnabled;
            if (lstModsSummary != null)
                lstModsSummary.Enabled = controlsEnabled;

            UpdateModOrderButtonsState();
        }

        private void CancelModpackSync()
        {
            if (_modpackSyncCts == null)
                return;

            try
            {
                _modpackSyncCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            _modpackSyncCts.Dispose();
            _modpackSyncCts = null;
        }

        private string GetCurrentGameDisplayName()
        {
            if (txtGameName != null && !string.IsNullOrWhiteSpace(txtGameName.Text))
                return txtGameName.Text.Trim();
            if (_gameConfig != null && !string.IsNullOrWhiteSpace(_gameConfig.AppName))
                return _gameConfig.AppName.Trim();
            return _gameConfig != null && _gameConfig.AppId != 0
                ? "App " + _gameConfig.AppId.ToString(CultureInfo.InvariantCulture)
                : "Game";
        }

        private static string GetConfiguredFriendHubUrl()
        {
            try
            {
                return ServiceLocator.AppDataService != null
                    ? (ServiceLocator.AppDataService.GetFriendHubUrl() ?? string.Empty).Trim()
                    : string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string GetConfiguredFriendHubAdminToken()
        {
            try
            {
                return ServiceLocator.AppDataService != null
                    ? (ServiceLocator.AppDataService.GetFriendHubAdminToken() ?? string.Empty).Trim()
                    : string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private void SetParadoxSyncStatusMessage(string message, bool? isSuccess)
        {
            if (lblParadoxSyncStatus == null)
                return;

            lblParadoxSyncStatus.Text = message ?? string.Empty;
            ThemeColors colors = _themeService != null
                ? _themeService.GetThemeColors(_themeService.EffectiveTheme)
                : null;
            if (isSuccess == true)
                lblParadoxSyncStatus.ForeColor = colors?.SuccessColor ?? Color.Green;
            else if (isSuccess == false)
                lblParadoxSyncStatus.ForeColor = colors?.ErrorColor ?? Color.Red;
            else
                lblParadoxSyncStatus.ForeColor = colors?.Foreground ?? SystemColors.ControlText;
        }
    }
}
