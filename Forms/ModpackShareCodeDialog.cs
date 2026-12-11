using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using SmartGoldbergEmu.Helpers;
using SmartGoldbergEmu.Models;
using SmartGoldbergEmu.Services;

namespace SmartGoldbergEmu.Forms
{
    public sealed class ModpackShareCodeDialog : ThemedForm
    {
        private readonly ulong _expectedAppId;
        private readonly string _expectedGameName;

        private Label lblInstructions;
        private TextBox txtShareCode;
        private Label lblPreview;
        private Button btnPasteClipboard;
        private Button btnImport;
        private Button btnCancel;

        private RemoteModpackResult _validatedPack;
        private bool? _previewValidState;

        public RemoteModpackResult DecodedPack { get; private set; }

        public ModpackShareCodeDialog()
            : this(0, "Game", null)
        {
        }

        public ModpackShareCodeDialog(
            ulong expectedAppId,
            string expectedGameName,
            ThemeService themeService = null)
            : base(ResolveThemeService(themeService))
        {
            _expectedAppId = expectedAppId;
            _expectedGameName = string.IsNullOrWhiteSpace(expectedGameName)
                ? (expectedAppId > 0 ? "App " + expectedAppId.ToString(CultureInfo.InvariantCulture) : "Game")
                : expectedGameName.Trim();

            InitializeLayout();
            ValidateCurrentInput();
        }

        private void InitializeLayout()
        {
            Text = _expectedAppId > 0
                ? string.Format(CultureInfo.InvariantCulture, "Import Modpack Share Code - {0}", _expectedGameName)
                : "Import Modpack Share Code";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(520, 240);

            lblInstructions = new Label
            {
                Name = "lblInstructions",
                Text = "Paste a modpack Share Code (SGE1:...) shared by a friend:",
                Location = new Point(14, 14),
                Size = new Size(492, 18),
                TabStop = false
            };

            txtShareCode = new TextBox
            {
                Name = "txtShareCode",
                Multiline = true,
                ScrollBars = ScrollBars.Vertical,
                Location = new Point(14, 38),
                Size = new Size(492, 108),
                TabIndex = 0
            };
            txtShareCode.TextChanged += TxtShareCode_TextChanged;

            lblPreview = new Label
            {
                Name = "lblPreview",
                Location = new Point(14, 154),
                Size = new Size(492, 36),
                TabStop = false
            };

            btnPasteClipboard = new Button
            {
                Name = "btnPasteClipboard",
                Text = "Paste from Clipboard",
                Location = new Point(14, 198),
                Size = new Size(142, 26),
                TabIndex = 1,
                UseVisualStyleBackColor = true
            };
            btnPasteClipboard.Click += BtnPasteClipboard_Click;

            btnImport = new Button
            {
                Name = "btnImport",
                Text = "Import && Apply",
                Location = new Point(304, 198),
                Size = new Size(112, 26),
                TabIndex = 2,
                Enabled = false,
                UseVisualStyleBackColor = true
            };
            btnImport.Click += BtnImport_Click;

            btnCancel = new Button
            {
                Name = "btnCancel",
                Text = "Cancel",
                Location = new Point(422, 198),
                Size = new Size(84, 26),
                TabIndex = 3,
                DialogResult = DialogResult.Cancel,
                UseVisualStyleBackColor = true
            };

            Controls.Add(lblInstructions);
            Controls.Add(txtShareCode);
            Controls.Add(lblPreview);
            Controls.Add(btnPasteClipboard);
            Controls.Add(btnImport);
            Controls.Add(btnCancel);

            AcceptButton = btnImport;
            CancelButton = btnCancel;
        }

        protected override void OnThemeApplied()
        {
            base.OnThemeApplied();
            ApplyPreviewColor();
        }

        private void TxtShareCode_TextChanged(object sender, EventArgs e)
        {
            ValidateCurrentInput();
        }

        private void BtnPasteClipboard_Click(object sender, EventArgs e)
        {
            try
            {
                if (Clipboard.ContainsText())
                {
                    txtShareCode.Text = Clipboard.GetText().Trim();
                    txtShareCode.SelectionStart = txtShareCode.TextLength;
                }
            }
            catch (Exception ex)
            {
                FormMessageBoxHelper.ShowIfAlive(
                    this,
                    "Could not read text from the clipboard: " + ex.Message,
                    "Paste Share Code",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
        }

        private void BtnImport_Click(object sender, EventArgs e)
        {
            ValidateCurrentInput();
            if (_validatedPack == null)
                return;

            DecodedPack = _validatedPack;
            DialogResult = DialogResult.OK;
            Close();
        }

        private void ValidateCurrentInput()
        {
            _validatedPack = null;
            string raw = txtShareCode != null ? txtShareCode.Text : string.Empty;
            if (string.IsNullOrWhiteSpace(raw))
            {
                _previewValidState = null;
                lblPreview.Text = "Waiting for an SGE1:... share code.";
                btnImport.Enabled = false;
                ApplyPreviewColor();
                return;
            }

            RemoteModpackResult decoded = ModpackSyncService.DecodeShareCode(raw);
            if (decoded == null || !decoded.Succeeded)
            {
                _previewValidState = false;
                lblPreview.Text = decoded != null && !string.IsNullOrWhiteSpace(decoded.ErrorMessage)
                    ? decoded.ErrorMessage
                    : "Invalid modpack share code.";
                btnImport.Enabled = false;
                ApplyPreviewColor();
                return;
            }

            if (_expectedAppId != 0 && decoded.AppId != 0 && decoded.AppId != _expectedAppId)
            {
                _previewValidState = false;
                lblPreview.Text = string.Format(
                    CultureInfo.InvariantCulture,
                    "AppID mismatch: share code is for {0} (AppID {1}), expected AppID {2}.",
                    string.IsNullOrWhiteSpace(decoded.GameName) ? "another game" : decoded.GameName,
                    decoded.AppId,
                    _expectedAppId);
                btnImport.Enabled = false;
                ApplyPreviewColor();
                return;
            }

            int enabledCount = decoded.Mods != null ? decoded.Mods.Count(m => m != null && m.Enabled) : 0;
            string hashPart = !string.IsNullOrWhiteSpace(decoded.Hash) ? " (#" + decoded.Hash + ")" : string.Empty;
            string gameLabel = string.IsNullOrWhiteSpace(decoded.GameName) ? _expectedGameName : decoded.GameName;

            _validatedPack = decoded;
            _previewValidState = true;
            lblPreview.Text = string.Format(
                CultureInfo.InvariantCulture,
                "Ready: {0} (AppID {1}) - {2} enabled mod(s){3}.",
                gameLabel,
                decoded.AppId != 0 ? decoded.AppId : _expectedAppId,
                enabledCount,
                hashPart);
            btnImport.Enabled = true;
            ApplyPreviewColor();
        }

        private void ApplyPreviewColor()
        {
            if (lblPreview == null)
                return;

            ThemeColors colors = ThemeService != null
                ? ThemeService.GetThemeColors(ThemeService.EffectiveTheme)
                : null;

            if (_previewValidState == true)
                lblPreview.ForeColor = colors != null ? colors.SuccessColor : Color.Green;
            else if (_previewValidState == false)
                lblPreview.ForeColor = colors != null ? colors.ErrorColor : Color.Red;
            else
                lblPreview.ForeColor = colors != null ? colors.Foreground : SystemColors.ControlText;
        }
    }
}
