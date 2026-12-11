using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using SmartGoldbergEmu.Helpers;
using SmartGoldbergEmu.Models;
using SmartGoldbergEmu.Services;

namespace SmartGoldbergEmu.Forms
{
    partial class GameSettingsForm
    {
        private ComboBox cmbLanNetworkPicker;
        private Button btnAddNetworkBroadcastIp;
        private bool _customBroadcastNetworkHelperCreated;

        private sealed class LanNetworkPickerItem
        {
            public LanNetworkPickerItem(LocalNetworkAdapterInfo adapter, string label)
            {
                Adapter = adapter;
                Label = label ?? string.Empty;
            }

            public LocalNetworkAdapterInfo Adapter { get; }
            public string Label { get; }

            public override string ToString()
            {
                return Label;
            }
        }

        private void EnsureCustomBroadcastNetworkHelper()
        {
            if (DesignTimeHelper.IsDesignTime
                || grpCustomBroadcasts == null
                || txtCustomBroadcasts == null
                || _customBroadcastNetworkHelperCreated)
            {
                return;
            }

            const int stripTop = 54;
            const int buttonWidth = 132;
            const int gap = 8;
            int rightMargin = Math.Max(16, grpCustomBroadcasts.ClientSize.Width - txtCustomBroadcasts.Right);
            int pickerWidth = Math.Max(140, grpCustomBroadcasts.ClientSize.Width - txtCustomBroadcasts.Left - rightMargin - buttonWidth - gap);

            cmbLanNetworkPicker = new ComboBox
            {
                Name = "cmbLanNetworkPicker",
                DropDownStyle = ComboBoxStyle.DropDownList,
                Location = new Point(txtCustomBroadcasts.Left, stripTop + 1),
                Size = new Size(pickerWidth, 21),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                TabIndex = 1
            };

            btnAddNetworkBroadcastIp = new Button
            {
                Name = "btnAddNetworkBroadcastIp",
                Text = "Add Network IP",
                Location = new Point(cmbLanNetworkPicker.Right + gap, stripTop),
                Size = new Size(buttonWidth, 23),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                TabIndex = 2,
                UseVisualStyleBackColor = true
            };
            btnAddNetworkBroadcastIp.Click += OnAddNetworkBroadcastIp_Click;

            int newTextTop = stripTop + 29;
            int textBottom = txtCustomBroadcasts.Bottom;
            txtCustomBroadcasts.Top = newTextTop;
            txtCustomBroadcasts.Height = Math.Max(60, textBottom - newTextTop);
            txtCustomBroadcasts.TabIndex = 3;

            grpCustomBroadcasts.Controls.Add(cmbLanNetworkPicker);
            grpCustomBroadcasts.Controls.Add(btnAddNetworkBroadcastIp);

            ToolTipHelper.SetIfPresent(
                toolTip,
                cmbLanNetworkPicker,
                "Choose global selected networks or a specific local/VPN adapter whose directed broadcast IP you want to add.");
            ToolTipHelper.SetIfPresent(
                toolTip,
                btnAddNetworkBroadcastIp,
                "Appends the directed broadcast IP(s) for the selected network without removing any existing entries.");

            _customBroadcastNetworkHelperCreated = true;
            PopulateCustomBroadcastNetworkPicker();
        }

        private void PopulateCustomBroadcastNetworkPicker()
        {
            if (cmbLanNetworkPicker == null)
                return;

            cmbLanNetworkPicker.BeginUpdate();
            try
            {
                cmbLanNetworkPicker.Items.Clear();
                cmbLanNetworkPicker.Items.Add(
                    new LanNetworkPickerItem(null, "All Global Selected Networks (ZeroTier)"));

                IReadOnlyList<LocalNetworkAdapterInfo> adapters = null;
                try
                {
                    adapters = ServiceLocator.NetworkAdapterService.GetAvailableIpv4Adapters();
                }
                catch (Exception ex)
                {
                    LogRedactionHelper.WriteDebug("Failed to enumerate network adapters for GameSettingsForm: " + ex.Message);
                }

                if (adapters != null)
                {
                    for (int i = 0; i < adapters.Count; i++)
                    {
                        LocalNetworkAdapterInfo adapter = adapters[i];
                        if (adapter == null)
                            continue;

                        string label = !string.IsNullOrWhiteSpace(adapter.DisplayLabel)
                            ? adapter.DisplayLabel
                            : adapter.Name;
                        cmbLanNetworkPicker.Items.Add(new LanNetworkPickerItem(adapter, label));
                    }
                }

                if (cmbLanNetworkPicker.Items.Count > 0)
                    cmbLanNetworkPicker.SelectedIndex = 0;
            }
            finally
            {
                cmbLanNetworkPicker.EndUpdate();
            }
        }

        private void OnAddNetworkBroadcastIp_Click(object sender, EventArgs e)
        {
            if (cmbLanNetworkPicker == null || txtCustomBroadcasts == null)
                return;

            var selected = cmbLanNetworkPicker.SelectedItem as LanNetworkPickerItem;
            if (selected == null)
                return;

            var candidateIps = new List<string>();
            if (selected.Adapter == null)
            {
                try
                {
                    ApplicationSettings settings = ServiceLocator.AppDataService.LoadApplicationSettings();
                    IReadOnlyList<string> configured = ServiceLocator.NetworkAdapterService.GetConfiguredBroadcastIpStrings(settings);
                    if (configured != null)
                        candidateIps.AddRange(configured);
                }
                catch (Exception ex)
                {
                    FormMessageBoxHelper.ShowIfAlive(
                        this,
                        "Could not resolve global selected network broadcast IPs: " + ex.Message,
                        "Add Network IP",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                    return;
                }

                if (candidateIps.Count == 0)
                {
                    FormMessageBoxHelper.ShowIfAlive(
                        this,
                        "No global LAN / ZeroTier networks or extra broadcast IPs are currently configured or online.\n\nSelect adapters in Settings -> Network & Hub, or pick a specific adapter from the dropdown.",
                        "Add Network IP",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                    return;
                }
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(selected.Adapter.BroadcastAddress))
                    candidateIps.Add(selected.Adapter.BroadcastAddress.Trim());
            }

            AppendUniqueBroadcastIps(candidateIps);
        }

        private void AppendUniqueBroadcastIps(IEnumerable<string> ipsToAppend)
        {
            if (txtCustomBroadcasts == null || ipsToAppend == null)
                return;

            string currentText = txtCustomBroadcasts.Text ?? string.Empty;
            List<string> lines = currentText
                .Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None)
                .Select(line => line.Trim())
                .Where(line => line.Length > 0)
                .ToList();

            var existing = new HashSet<string>(lines, StringComparer.OrdinalIgnoreCase);
            bool addedAny = false;
            foreach (string rawIp in ipsToAppend)
            {
                if (string.IsNullOrWhiteSpace(rawIp))
                    continue;

                string trimmed = rawIp.Trim();
                if (existing.Add(trimmed))
                {
                    lines.Add(trimmed);
                    addedAny = true;
                }
            }

            if (addedAny)
            {
                txtCustomBroadcasts.Text = string.Join(Environment.NewLine, lines);
            }
        }
    }
}
