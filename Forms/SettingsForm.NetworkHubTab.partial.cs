using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using SmartGoldbergEmu.Helpers;
using SmartGoldbergEmu.Models;
using SmartGoldbergEmu.Services;

namespace SmartGoldbergEmu.Forms
{
    partial class SettingsForm
    {
        private TabPage tabNetworkHub;
        private GroupBox grpLanNetworks;
        private Label lblLanNetworksHint;
        private CheckedListBox clbLanNetworks;
        private Button btnRefreshLanNetworks;
        private Label lblExtraBroadcastIps;
        private TextBox txtExtraBroadcastIps;

        private GroupBox grpFriendHub;
        private Label lblFriendHubUrl;
        private TextBox txtFriendHubUrl;
        private Label lblFriendHubAdminToken;
        private TextBox txtFriendHubAdminToken;
        private Button btnTestFriendHub;
        private Button btnCheckLauncherUpdates;
        private CheckBox chkAutoUpdate;
        private Label lblFriendHubTestStatus;

        private readonly List<string> _offlineSavedNetworkKeys = new List<string>();
        private List<string> _initialLanSelectedNetworks = new List<string>();
        private List<string> _initialLanExtraBroadcastIps = new List<string>();
        private string _initialFriendHubUrl = string.Empty;
        private string _initialFriendHubAdminToken = string.Empty;
        private bool _initialAutoUpdate = true;

        private CancellationTokenSource _hubHealthCts;
        private bool? _hubTestStatusSuccess;

        private sealed class LanNetworkAdapterListItem
        {
            public LanNetworkAdapterListItem(LocalNetworkAdapterInfo adapter)
            {
                Adapter = adapter ?? throw new ArgumentNullException(nameof(adapter));
            }

            public LocalNetworkAdapterInfo Adapter { get; }

            public string PreferredKey
            {
                get
                {
                    if (!string.IsNullOrWhiteSpace(Adapter.Id))
                        return Adapter.Id.Trim();
                    return Adapter.Name != null ? Adapter.Name.Trim() : string.Empty;
                }
            }

            public override string ToString()
            {
                return !string.IsNullOrWhiteSpace(Adapter.DisplayLabel)
                    ? Adapter.DisplayLabel
                    : Adapter.Name;
            }
        }

        private void EnsureNetworkHubTab()
        {
            if (DesignTimeHelper.IsDesignTime || tabControl == null || tabNetworkHub != null)
                return;

            tabNetworkHub = new TabPage
            {
                Name = "tabNetworkHub",
                Text = "Network && Hub",
                Padding = new Padding(12),
                UseVisualStyleBackColor = true
            };

            grpLanNetworks = new GroupBox
            {
                Name = "grpLanNetworks",
                Text = "LAN && ZeroTier Networks (Active LAN Players, Chat, Invites && Games)",
                Location = new Point(12, 12),
                Size = new Size(568, 228),
                Padding = new Padding(12),
                TabIndex = 0,
                TabStop = false
            };

            lblLanNetworksHint = new Label
            {
                Name = "lblLanNetworksHint",
                Text = "Select adapters for directed UDP broadcast (255.255.255.255 is always included):",
                Location = new Point(16, 22),
                Size = new Size(536, 18),
                TabStop = false
            };

            clbLanNetworks = new CheckedListBox
            {
                Name = "clbLanNetworks",
                Location = new Point(16, 44),
                Size = new Size(536, 96),
                CheckOnClick = true,
                IntegralHeight = false,
                TabIndex = 0
            };
            clbLanNetworks.ItemCheck += OnLanNetworks_ItemCheck;

            btnRefreshLanNetworks = new Button
            {
                Name = "btnRefreshLanNetworks",
                Text = "Refresh",
                Location = new Point(16, 146),
                Size = new Size(92, 24),
                TabIndex = 1,
                UseVisualStyleBackColor = true
            };
            btnRefreshLanNetworks.Click += OnRefreshLanNetworks_Click;

            lblExtraBroadcastIps = new Label
            {
                Name = "lblExtraBroadcastIps",
                Text = "Extra broadcast IPs (comma-separated, optional):",
                AutoSize = true,
                Location = new Point(16, 178),
                TabStop = false
            };

            txtExtraBroadcastIps = new TextBox
            {
                Name = "txtExtraBroadcastIps",
                Location = new Point(16, 196),
                Size = new Size(536, 20),
                TabIndex = 2
            };
            txtExtraBroadcastIps.TextChanged += OnNetworkHubFieldChanged;

            grpLanNetworks.Controls.Add(lblLanNetworksHint);
            grpLanNetworks.Controls.Add(clbLanNetworks);
            grpLanNetworks.Controls.Add(btnRefreshLanNetworks);
            grpLanNetworks.Controls.Add(lblExtraBroadcastIps);
            grpLanNetworks.Controls.Add(txtExtraBroadcastIps);

            grpFriendHub = new GroupBox
            {
                Name = "grpFriendHub",
                Text = "Friend Hub (1-Click Modpack Sync && Updates)",
                Location = new Point(12, 248),
                Size = new Size(568, 168),
                Padding = new Padding(12),
                TabIndex = 1,
                TabStop = false
            };

            lblFriendHubUrl = new Label
            {
                Name = "lblFriendHubUrl",
                Text = "Friend Hub URL:",
                AutoSize = true,
                Location = new Point(16, 28),
                TabStop = false
            };

            txtFriendHubUrl = new TextBox
            {
                Name = "txtFriendHubUrl",
                Location = new Point(156, 25),
                Size = new Size(396, 20),
                TabIndex = 0
            };
            txtFriendHubUrl.TextChanged += OnNetworkHubFieldChanged;

            lblFriendHubAdminToken = new Label
            {
                Name = "lblFriendHubAdminToken",
                Text = "Admin Token (optional):",
                AutoSize = true,
                Location = new Point(16, 58),
                TabStop = false
            };

            txtFriendHubAdminToken = new TextBox
            {
                Name = "txtFriendHubAdminToken",
                Location = new Point(156, 55),
                Size = new Size(396, 20),
                UseSystemPasswordChar = true,
                TabIndex = 1
            };
            txtFriendHubAdminToken.TextChanged += OnNetworkHubFieldChanged;

            btnTestFriendHub = new Button
            {
                Name = "btnTestFriendHub",
                Text = "Test Connection",
                Location = new Point(16, 88),
                Size = new Size(128, 26),
                TabIndex = 2,
                UseVisualStyleBackColor = true
            };
            btnTestFriendHub.Click += OnTestFriendHub_Click;

            btnCheckLauncherUpdates = new Button
            {
                Name = "btnCheckLauncherUpdates",
                Text = "Check for Updates Now",
                Location = new Point(152, 88),
                Size = new Size(164, 26),
                TabIndex = 3,
                UseVisualStyleBackColor = true
            };
            btnCheckLauncherUpdates.Click += OnCheckLauncherUpdates_Click;

            chkAutoUpdate = new CheckBox
            {
                Name = "chkAutoUpdate",
                Text = "Auto-update launcher",
                AutoSize = true,
                Location = new Point(328, 92),
                TabIndex = 4,
                UseVisualStyleBackColor = true
            };
            chkAutoUpdate.CheckedChanged += OnNetworkHubFieldChanged;

            lblFriendHubTestStatus = new Label
            {
                Name = "lblFriendHubTestStatus",
                Text = string.Empty,
                Location = new Point(16, 122),
                Size = new Size(536, 36),
                TabStop = false
            };

            grpFriendHub.Controls.Add(lblFriendHubUrl);
            grpFriendHub.Controls.Add(txtFriendHubUrl);
            grpFriendHub.Controls.Add(lblFriendHubAdminToken);
            grpFriendHub.Controls.Add(txtFriendHubAdminToken);
            grpFriendHub.Controls.Add(btnTestFriendHub);
            grpFriendHub.Controls.Add(btnCheckLauncherUpdates);
            grpFriendHub.Controls.Add(chkAutoUpdate);
            grpFriendHub.Controls.Add(lblFriendHubTestStatus);

            tabNetworkHub.Controls.Add(grpLanNetworks);
            tabNetworkHub.Controls.Add(grpFriendHub);
            tabControl.TabPages.Add(tabNetworkHub);
        }

        private void ApplyNetworkHubTooltips()
        {
            if (toolTip == null)
                return;

            ToolTipHelper.SetIfPresent(
                toolTip,
                clbLanNetworks,
                "Check the network adapters (such as ZeroTier) whose directed broadcast addresses should receive LAN presence, chat, invites, and game announcements.");
            ToolTipHelper.SetIfPresent(
                toolTip,
                btnRefreshLanNetworks,
                "Re-scan currently active IPv4 network adapters.");
            ToolTipHelper.SetIfPresent(
                toolTip,
                txtExtraBroadcastIps,
                "Optional comma-separated IPv4 broadcast or peer addresses to include alongside selected adapters.");
            ToolTipHelper.SetIfPresent(
                toolTip,
                txtFriendHubUrl,
                "Base URL of your Friend Hub server (for example http://10.x.x.x:8080).");
            ToolTipHelper.SetIfPresent(
                toolTip,
                txtFriendHubAdminToken,
                "Optional X-Admin-Token for pushing modpacks to the Friend Hub. Clients whose ZeroTier IP is listed in ADMIN_IPS do not need a token.");
            ToolTipHelper.SetIfPresent(
                toolTip,
                btnTestFriendHub,
                "Check connectivity and Admin/Friend permissions against the configured Friend Hub.");
            ToolTipHelper.SetIfPresent(
                toolTip,
                btnCheckLauncherUpdates,
                "Check for SmartGoldbergEmu launcher updates now (uses Friend Hub first when configured, then falls back to GitHub).");
            ToolTipHelper.SetIfPresent(
                toolTip,
                chkAutoUpdate,
                "Automatically install launcher updates on startup and check for updates in the background while running.");
        }

        private void LoadNetworkHubSettings()
        {
            EnsureNetworkHubTab();
            if (clbLanNetworks == null)
                return;

            try
            {
                ApplicationSettings settings = _appDataService.LoadApplicationSettings();
                PopulateLanNetworkAdapters(settings != null ? settings.LanSelectedNetworks : null);

                List<string> extraIps = settings != null && settings.LanExtraBroadcastIps != null
                    ? settings.LanExtraBroadcastIps
                    : new List<string>();
                txtExtraBroadcastIps.Text = string.Join(", ", extraIps);

                txtFriendHubUrl.Text = settings != null && settings.FriendHubUrl != null
                    ? settings.FriendHubUrl
                    : string.Empty;
                txtFriendHubAdminToken.Text = settings != null && settings.FriendHubAdminToken != null
                    ? settings.FriendHubAdminToken
                    : string.Empty;
                if (chkAutoUpdate != null)
                    chkAutoUpdate.Checked = settings == null || settings.AutoUpdate;
            }
            catch (Exception ex)
            {
                LogRedactionHelper.WriteDebug("Failed to load Network & Hub settings: " + ex.Message);
                PopulateLanNetworkAdapters(null);
                txtExtraBroadcastIps.Text = string.Empty;
                txtFriendHubUrl.Text = string.Empty;
                txtFriendHubAdminToken.Text = string.Empty;
                if (chkAutoUpdate != null)
                    chkAutoUpdate.Checked = true;
            }

            SetHubTestStatusMessage(string.Empty, null);
        }

        private void StoreInitialNetworkHubState()
        {
            _initialLanSelectedNetworks = GetSelectedLanNetworkKeysFromUi();
            _initialLanExtraBroadcastIps = ParseExtraBroadcastIpsFromUi();
            _initialFriendHubUrl = txtFriendHubUrl != null ? txtFriendHubUrl.Text.Trim() : string.Empty;
            _initialFriendHubAdminToken = txtFriendHubAdminToken != null ? txtFriendHubAdminToken.Text.Trim() : string.Empty;
            _initialAutoUpdate = chkAutoUpdate == null || chkAutoUpdate.Checked;
        }

        private bool HasNetworkHubChanges()
        {
            if (clbLanNetworks == null)
                return false;

            if (!AreStringSetsEqual(GetSelectedLanNetworkKeysFromUi(), _initialLanSelectedNetworks))
                return true;

            if (!AreStringListsEqual(ParseExtraBroadcastIpsFromUi(), _initialLanExtraBroadcastIps))
                return true;

            string currentUrl = txtFriendHubUrl != null ? txtFriendHubUrl.Text.Trim() : string.Empty;
            if (!string.Equals(currentUrl, _initialFriendHubUrl ?? string.Empty, StringComparison.Ordinal))
                return true;

            string currentToken = txtFriendHubAdminToken != null ? txtFriendHubAdminToken.Text.Trim() : string.Empty;
            if (!string.Equals(currentToken, _initialFriendHubAdminToken ?? string.Empty, StringComparison.Ordinal))
                return true;

            bool currentAutoUpdate = chkAutoUpdate == null || chkAutoUpdate.Checked;
            if (currentAutoUpdate != _initialAutoUpdate)
                return true;

            return false;
        }

        private ValidationResult SaveNetworkHubSettings()
        {
            if (clbLanNetworks == null)
                return ValidationResult.Success();

            try
            {
                ApplicationSettings settings = _appDataService.LoadApplicationSettings();
                settings.LanSelectedNetworks = GetSelectedLanNetworkKeysFromUi();
                settings.LanExtraBroadcastIps = ParseExtraBroadcastIpsFromUi();
                settings.FriendHubUrl = txtFriendHubUrl != null ? txtFriendHubUrl.Text.Trim() : string.Empty;
                settings.FriendHubAdminToken = txtFriendHubAdminToken != null ? txtFriendHubAdminToken.Text.Trim() : string.Empty;
                if (chkAutoUpdate != null)
                    settings.AutoUpdate = chkAutoUpdate.Checked;

                ValidationResult result = _appDataService.SaveApplicationSettings(settings);
                if (result.IsValid)
                {
                    try
                    {
                        ServiceLocator.LanPresenceService?.RefreshBroadcastTargets();
                    }
                    catch (Exception ex)
                    {
                        Program.LogService?.LogDebug("LAN broadcast targets refresh after settings save failed: " + ex.Message);
                    }
                }

                return result;
            }
            catch (Exception ex)
            {
                return ValidationResult.Failure(ex.Message);
            }
        }

        private void PopulateLanNetworkAdapters(IEnumerable<string> savedKeys)
        {
            if (clbLanNetworks == null)
                return;

            var desiredKeys = new List<string>();
            var desiredLookup = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (savedKeys != null)
            {
                foreach (string rawKey in savedKeys)
                {
                    if (string.IsNullOrWhiteSpace(rawKey))
                        continue;
                    string trimmed = rawKey.Trim();
                    if (desiredLookup.Add(trimmed))
                        desiredKeys.Add(trimmed);
                }
            }

            IReadOnlyList<LocalNetworkAdapterInfo> adapters;
            try
            {
                adapters = ServiceLocator.NetworkAdapterService.GetAvailableIpv4Adapters();
            }
            catch (Exception ex)
            {
                LogRedactionHelper.WriteDebug("Failed to enumerate LAN adapters: " + ex.Message);
                adapters = Array.Empty<LocalNetworkAdapterInfo>();
            }

            var matchedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            bool previousLoading = _isLoading;
            _isLoading = true;
            clbLanNetworks.BeginUpdate();
            try
            {
                clbLanNetworks.Items.Clear();

                for (int i = 0; i < adapters.Count; i++)
                {
                    LocalNetworkAdapterInfo adapter = adapters[i];
                    if (adapter == null)
                        continue;

                    string id = adapter.Id != null ? adapter.Id.Trim() : string.Empty;
                    string name = adapter.Name != null ? adapter.Name.Trim() : string.Empty;

                    bool matched = false;
                    if (!string.IsNullOrEmpty(id) && desiredLookup.Contains(id))
                    {
                        matched = true;
                        matchedKeys.Add(id);
                    }
                    if (!string.IsNullOrEmpty(name) && desiredLookup.Contains(name))
                    {
                        matched = true;
                        matchedKeys.Add(name);
                    }

                    clbLanNetworks.Items.Add(new LanNetworkAdapterListItem(adapter), matched);
                }
            }
            finally
            {
                clbLanNetworks.EndUpdate();
                _isLoading = previousLoading;
            }

            _offlineSavedNetworkKeys.Clear();
            for (int i = 0; i < desiredKeys.Count; i++)
            {
                string key = desiredKeys[i];
                if (!matchedKeys.Contains(key))
                    _offlineSavedNetworkKeys.Add(key);
            }
        }

        private List<string> GetSelectedLanNetworkKeysFromUi()
        {
            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (clbLanNetworks != null)
            {
                for (int i = 0; i < clbLanNetworks.Items.Count; i++)
                {
                    if (!clbLanNetworks.GetItemChecked(i))
                        continue;

                    var item = clbLanNetworks.Items[i] as LanNetworkAdapterListItem;
                    if (item == null || string.IsNullOrWhiteSpace(item.PreferredKey))
                        continue;

                    if (seen.Add(item.PreferredKey))
                        result.Add(item.PreferredKey);
                }
            }

            for (int i = 0; i < _offlineSavedNetworkKeys.Count; i++)
            {
                string offlineKey = _offlineSavedNetworkKeys[i];
                if (!string.IsNullOrWhiteSpace(offlineKey) && seen.Add(offlineKey))
                    result.Add(offlineKey);
            }

            return result;
        }

        private List<string> ParseExtraBroadcastIpsFromUi()
        {
            var result = new List<string>();
            if (txtExtraBroadcastIps == null || string.IsNullOrWhiteSpace(txtExtraBroadcastIps.Text))
                return result;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string[] parts = txtExtraBroadcastIps.Text.Split(new[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                string trimmed = parts[i].Trim();
                if (trimmed.Length > 0 && seen.Add(trimmed))
                    result.Add(trimmed);
            }

            return result;
        }

        private static bool AreStringSetsEqual(IList<string> a, IList<string> b)
        {
            var setA = new HashSet<string>(a ?? Array.Empty<string>() as IEnumerable<string>, StringComparer.OrdinalIgnoreCase);
            var setB = new HashSet<string>(b ?? Array.Empty<string>() as IEnumerable<string>, StringComparer.OrdinalIgnoreCase);
            return setA.SetEquals(setB);
        }

        private static bool AreStringListsEqual(IList<string> a, IList<string> b)
        {
            int countA = a != null ? a.Count : 0;
            int countB = b != null ? b.Count : 0;
            if (countA != countB)
                return false;

            for (int i = 0; i < countA; i++)
            {
                if (!string.Equals(a[i], b[i], StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            return true;
        }

        private void OnLanNetworks_ItemCheck(object sender, ItemCheckEventArgs e)
        {
            if (_isLoading || IsDisposed || Disposing || !IsHandleCreated)
                return;

            try
            {
                BeginInvoke((Action)(() =>
                {
                    if (!IsDisposed && !Disposing && !_isLoading)
                        CheckForChanges();
                }));
            }
            catch (ObjectDisposedException)
            {
            }
            catch (InvalidOperationException)
            {
            }
        }

        private void OnRefreshLanNetworks_Click(object sender, EventArgs e)
        {
            List<string> currentSelection = GetSelectedLanNetworkKeysFromUi();
            PopulateLanNetworkAdapters(currentSelection);
            if (!_isLoading)
                CheckForChanges();
        }

        private void OnNetworkHubFieldChanged(object sender, EventArgs e)
        {
            if (!_isLoading)
                CheckForChanges();
        }

        private async void OnTestFriendHub_Click(object sender, EventArgs e)
        {
            if (btnTestFriendHub == null)
                return;

            CancelHubHealthCheck();
            _hubHealthCts = CancellationTokenSource.CreateLinkedTokenSource(ServiceLocator.ApplicationLifetimeToken);
            CancellationToken token = _hubHealthCts.Token;

            string hubUrl = txtFriendHubUrl != null ? txtFriendHubUrl.Text.Trim() : string.Empty;
            string adminToken = txtFriendHubAdminToken != null ? txtFriendHubAdminToken.Text.Trim() : string.Empty;

            btnTestFriendHub.Enabled = false;
            SetHubTestStatusMessage("Testing connection to Friend Hub...", null);

            try
            {
                FriendHubHealthResult result = await ServiceLocator.ModpackSyncService
                    .CheckHubHealthAsync(hubUrl, adminToken, token)
                    .ConfigureAwait(true);

                if (token.IsCancellationRequested || IsDisposed || Disposing)
                    return;

                if (result != null && result.Reachable)
                {
                    string hubName = string.IsNullOrWhiteSpace(result.HubName) ? "Friend Hub" : result.HubName.Trim();
                    string role = result.IsAdmin ? "Admin" : "Friend";
                    string ipPart = !string.IsNullOrWhiteSpace(result.ClientIp)
                        ? " (" + result.ClientIp.Trim() + ")"
                        : string.Empty;

                    SetHubTestStatusMessage(
                        string.Format(CultureInfo.InvariantCulture, "Connected to {0} as {1}{2}", hubName, role, ipPart),
                        true);
                }
                else
                {
                    string err = result != null && !string.IsNullOrWhiteSpace(result.ErrorMessage)
                        ? result.ErrorMessage
                        : "Unable to connect to Friend Hub.";
                    SetHubTestStatusMessage(err, false);
                }
            }
            catch (OperationCanceledException)
            {
                if (!IsDisposed && !Disposing)
                    SetHubTestStatusMessage("Connection test cancelled.", false);
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing)
                    SetHubTestStatusMessage("Connection failed: " + ex.Message, false);
            }
            finally
            {
                CancelHubHealthCheck();
                if (!IsDisposed && !Disposing && btnTestFriendHub != null)
                    btnTestFriendHub.Enabled = true;
            }
        }

        private async void OnCheckLauncherUpdates_Click(object sender, EventArgs e)
        {
            if (btnCheckLauncherUpdates == null)
                return;

            btnCheckLauncherUpdates.Enabled = false;
            try
            {
                await LauncherUpdateService.CheckForUpdatesWithUIAsync(Program.LogService, this, isStartup: false)
                    .ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                Program.LogService?.LogError("Launcher update check from Settings failed", ex);
            }
            finally
            {
                if (!IsDisposed && !Disposing && btnCheckLauncherUpdates != null)
                    btnCheckLauncherUpdates.Enabled = true;
            }
        }

        private void SetHubTestStatusMessage(string message, bool? isSuccess)
        {
            if (lblFriendHubTestStatus == null)
                return;

            _hubTestStatusSuccess = isSuccess;
            lblFriendHubTestStatus.Text = message ?? string.Empty;
            ApplyHubTestStatusColor();
        }

        private void ApplyHubTestStatusColor()
        {
            if (lblFriendHubTestStatus == null)
                return;

            ThemeColors colors = _themeService != null
                ? _themeService.GetThemeColors(_themeService.EffectiveTheme)
                : null;

            if (_hubTestStatusSuccess == true)
                lblFriendHubTestStatus.ForeColor = colors != null ? colors.SuccessColor : Color.Green;
            else if (_hubTestStatusSuccess == false)
                lblFriendHubTestStatus.ForeColor = colors != null ? colors.ErrorColor : Color.Red;
            else
                lblFriendHubTestStatus.ForeColor = colors != null ? colors.Foreground : SystemColors.ControlText;
        }

        private void CancelHubHealthCheck()
        {
            if (_hubHealthCts == null)
                return;

            try
            {
                _hubHealthCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            _hubHealthCts.Dispose();
            _hubHealthCts = null;
        }
    }
}
