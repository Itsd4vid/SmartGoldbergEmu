using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SmartGoldbergEmu.Installer
{
    internal sealed class InstallerForm : Form
    {
        private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;
        private const int DwmwaUseImmersiveDarkMode = 20;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        // Dark palette
        private static readonly Color BgWindow = Color.FromArgb(24, 26, 31);
        private static readonly Color BgHeader = Color.FromArgb(30, 33, 40);
        private static readonly Color BgCard = Color.FromArgb(34, 38, 46);
        private static readonly Color BgCardSelected = Color.FromArgb(37, 47, 65);
        private static readonly Color BgCardHover = Color.FromArgb(40, 45, 55);
        private static readonly Color BgInput = Color.FromArgb(20, 22, 27);
        private static readonly Color BgLog = Color.FromArgb(16, 18, 22);
        private static readonly Color BorderSubtle = Color.FromArgb(52, 58, 70);
        private static readonly Color BorderSelected = Color.FromArgb(74, 144, 245);
        private static readonly Color AccentGold = Color.FromArgb(228, 178, 56);
        private static readonly Color AccentPrimary = Color.FromArgb(37, 99, 235);
        private static readonly Color AccentPrimaryHover = Color.FromArgb(59, 130, 246);
        private static readonly Color AccentPrimaryDisabled = Color.FromArgb(48, 58, 76);
        private static readonly Color ButtonSecondaryBg = Color.FromArgb(44, 49, 60);
        private static readonly Color ButtonSecondaryHover = Color.FromArgb(56, 62, 76);
        private static readonly Color TextPrimary = Color.FromArgb(243, 244, 246);
        private static readonly Color TextSecondary = Color.FromArgb(156, 163, 175);
        private static readonly Color TextMuted = Color.FromArgb(115, 123, 138);
        private static readonly Color BannerErrorBg = Color.FromArgb(59, 26, 31);
        private static readonly Color BannerErrorBorder = Color.FromArgb(220, 76, 85);
        private static readonly Color BannerErrorText = Color.FromArgb(254, 202, 202);
        private static readonly Color BannerWarnBg = Color.FromArgb(58, 46, 22);
        private static readonly Color BannerWarnBorder = Color.FromArgb(217, 158, 38);
        private static readonly Color BannerWarnText = Color.FromArgb(253, 230, 138);
        private static readonly Color BannerSuccessBg = Color.FromArgb(22, 51, 41);
        private static readonly Color BannerSuccessBorder = Color.FromArgb(45, 180, 125);
        private static readonly Color BannerSuccessText = Color.FromArgb(167, 243, 208);

        // Disposable resources
        private readonly List<Font> _ownedFonts = new List<Font>();
        private Icon _appIcon;
        private Bitmap _headerIconBitmap;
        private CancellationTokenSource _installCts;

        // Fonts
        private Font _titleFont;
        private Font _subtitleFont;
        private Font _stepBadgeFont;
        private Font _sectionFont;
        private Font _cardTitleFont;
        private Font _bodyFont;
        private Font _smallFont;
        private Font _buttonFont;
        private Font _monoFont;
        private Font _finishHeadingFont;

        // Wizard state
        private readonly InstallerEngine _engine = new InstallerEngine();
        private readonly string _detectedExistingSge;
        private int _currentStep = 1;
        private InstallMode _selectedMode;
        private InstallMode? _lastTargetSeededMode;
        private string _lastTargetSeededSource;
        private bool _targetEditedByUser;
        private bool _suppressTargetTextChanged;
        private bool _isInstalling;
        private InstallResult _lastInstallResult;

        // Header controls
        private Label _lblHeaderSubtitle;
        private Label[] _stepPills;

        // Step panels
        private Panel _contentHost;
        private Panel _step1Panel;
        private Panel _step2Panel;
        private Panel _step3Panel;
        private Panel _step4Panel;

        // Step 1 controls
        private ModeCardPanel _cardMigrate;
        private ModeCardPanel _cardFresh;
        private ModeCardPanel _cardUpdate;
        private RadioButton _rbMigrate;
        private RadioButton _rbFresh;
        private RadioButton _rbUpdate;
        private Panel _sourcePickerRow;
        private TextBox _txtSourceDir;
        private Button _btnBrowseSource;
        private Label _lblSourceStatus;

        // Step 2 controls
        private Label _lblTargetHeading;
        private TextBox _txtTargetDir;
        private Button _btnBrowseTarget;
        private Panel _bannerStep2;
        private Label _lblStep2BannerText;
        private CheckBox _chkDesktopShortcut;
        private CheckBox _chkStartMenuShortcut;
        private Label _lblStep2Summary;

        // Step 3 controls
        private Label _lblInstallStatus;
        private Label _lblInstallPercent;
        private DarkProgressBar _progressBar;
        private TextBox _txtInstallLog;
        private Panel _bannerStep3Error;
        private Label _lblStep3ErrorText;

        // Step 4 controls
        private Label _lblFinishHeading;
        private Label _lblFinishSafety;
        private TextBox _txtFinishLocation;
        private Button _btnOpenFolder;
        private Label _lblFinishDetails;
        private CheckBox _chkLaunchNow;

        // Footer controls
        private Button _btnCancel;
        private Button _btnBack;
        private Button _btnNext;

        public InstallerForm()
        {
            _detectedExistingSge = InstallerEngine.DetectExistingSgeInstallation();
            _selectedMode = !string.IsNullOrEmpty(_detectedExistingSge)
                ? InstallMode.Migrate
                : InstallMode.Fresh;

            InitializeFontsAndIcons();
            InitializeLayout();
            ApplyInitialState();
            ShowStep(1);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            TryEnableDarkTitleBar();
        }

        private void TryEnableDarkTitleBar()
        {
            if (!IsHandleCreated)
                return;

            int useDark = 1;
            try
            {
                DwmSetWindowAttribute(Handle, DwmwaUseImmersiveDarkMode, ref useDark, sizeof(int));
                DwmSetWindowAttribute(Handle, DwmwaUseImmersiveDarkModeBefore20H1, ref useDark, sizeof(int));
            }
            catch
            {
            }
        }

        private Font TrackFont(Font font)
        {
            _ownedFonts.Add(font);
            return font;
        }

        private void InitializeFontsAndIcons()
        {
            _titleFont = TrackFont(new Font("Segoe UI Semibold", 13.5f, FontStyle.Bold));
            _subtitleFont = TrackFont(new Font("Segoe UI", 9.25f, FontStyle.Regular));
            _stepBadgeFont = TrackFont(new Font("Segoe UI Semibold", 8.25f, FontStyle.Bold));
            _sectionFont = TrackFont(new Font("Segoe UI Semibold", 10.5f, FontStyle.Bold));
            _cardTitleFont = TrackFont(new Font("Segoe UI Semibold", 9.75f, FontStyle.Bold));
            _bodyFont = TrackFont(new Font("Segoe UI", 9f, FontStyle.Regular));
            _smallFont = TrackFont(new Font("Segoe UI", 8.25f, FontStyle.Regular));
            _buttonFont = TrackFont(new Font("Segoe UI Semibold", 9.25f, FontStyle.Bold));
            _monoFont = TrackFont(new Font("Consolas", 8.75f, FontStyle.Regular));
            _finishHeadingFont = TrackFont(new Font("Segoe UI Semibold", 13f, FontStyle.Bold));

            try
            {
                _appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (_appIcon != null)
                {
                    _headerIconBitmap = _appIcon.ToBitmap();
                }
            }
            catch
            {
                _appIcon = null;
                _headerIconBitmap = null;
            }
        }

        private void InitializeLayout()
        {
            Text = "SmartGoldbergEmu Setup (" + InstallerEngine.GetDisplayVersion() + ")";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = true;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(690, 520);
            BackColor = BgWindow;
            ForeColor = TextPrimary;
            Font = _bodyFont;
            DoubleBuffered = true;

            if (_appIcon != null)
                Icon = _appIcon;

            FormClosing += InstallerForm_FormClosing;

            // 1. Header panel
            var headerPanel = new Panel
            {
                Dock = DockStyle.Top,
                Height = 98,
                BackColor = BgHeader
            };
            headerPanel.Paint += (s, e) =>
            {
                using (var pen = new Pen(BorderSubtle))
                    e.Graphics.DrawLine(pen, 0, headerPanel.Height - 1, headerPanel.Width, headerPanel.Height - 1);
            };

            if (_headerIconBitmap != null)
            {
                var picIcon = new PictureBox
                {
                    Location = new Point(22, 16),
                    Size = new Size(38, 38),
                    SizeMode = PictureBoxSizeMode.Zoom,
                    Image = _headerIconBitmap,
                    BackColor = Color.Transparent
                };
                headerPanel.Controls.Add(picIcon);
            }

            int titleX = _headerIconBitmap != null ? 72 : 22;

            var lblTitle = new Label
            {
                Text = "SmartGoldbergEmu Fork Setup",
                Font = _titleFont,
                ForeColor = TextPrimary,
                AutoSize = true,
                Location = new Point(titleX, 13)
            };
            headerPanel.Controls.Add(lblTitle);

            var lblVersion = new Label
            {
                Text = InstallerEngine.GetDisplayVersion(),
                Font = _stepBadgeFont,
                ForeColor = AccentGold,
                AutoSize = true,
                Location = new Point(titleX + 275, 19)
            };
            headerPanel.Controls.Add(lblVersion);

            _lblHeaderSubtitle = new Label
            {
                Text = "Choose how you want to install SmartGoldbergEmu.",
                Font = _subtitleFont,
                ForeColor = TextSecondary,
                AutoSize = true,
                Location = new Point(titleX, 39)
            };
            headerPanel.Controls.Add(_lblHeaderSubtitle);

            // Step breadcrumb bar
            string[] stepNames = { "1. Setup Mode", "2. Location & Shortcuts", "3. Installing", "4. Finish" };
            _stepPills = new Label[stepNames.Length];
            int pillX = 22;
            for (int i = 0; i < stepNames.Length; i++)
            {
                var pill = new Label
                {
                    Text = stepNames[i],
                    Font = _stepBadgeFont,
                    AutoSize = true,
                    Location = new Point(pillX, 69),
                    ForeColor = TextMuted
                };
                headerPanel.Controls.Add(pill);
                _stepPills[i] = pill;
                pillX += i == 1 ? 180 : 145;
            }

            // 2. Footer panel
            var footerPanel = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 62,
                BackColor = BgHeader
            };
            footerPanel.Paint += (s, e) =>
            {
                using (var pen = new Pen(BorderSubtle))
                    e.Graphics.DrawLine(pen, 0, 0, footerPanel.Width, 0);
            };

            _btnCancel = CreateSecondaryButton("Cancel", new Point(22, 14), new Size(92, 34));
            _btnCancel.Click += BtnCancel_Click;
            footerPanel.Controls.Add(_btnCancel);

            _btnBack = CreateSecondaryButton("< Back", new Point(458, 14), new Size(96, 34));
            _btnBack.Click += BtnBack_Click;
            footerPanel.Controls.Add(_btnBack);

            _btnNext = CreatePrimaryButton("Next >", new Point(564, 14), new Size(104, 34));
            _btnNext.Click += BtnNext_Click;
            footerPanel.Controls.Add(_btnNext);

            // 3. Content host
            _contentHost = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = BgWindow,
                Padding = new Padding(22, 18, 22, 14)
            };

            _step1Panel = BuildStep1Panel();
            _step2Panel = BuildStep2Panel();
            _step3Panel = BuildStep3Panel();
            _step4Panel = BuildStep4Panel();

            _contentHost.Controls.Add(_step1Panel);
            _contentHost.Controls.Add(_step2Panel);
            _contentHost.Controls.Add(_step3Panel);
            _contentHost.Controls.Add(_step4Panel);

            Controls.Add(_contentHost);
            Controls.Add(footerPanel);
            Controls.Add(headerPanel);
        }

        private Panel BuildStep1Panel()
        {
            var panel = new Panel { Dock = DockStyle.Fill, BackColor = BgWindow };

            // Option A: Migrate (taller card with embedded source path picker)
            _cardMigrate = new ModeCardPanel
            {
                Location = new Point(0, 0),
                Size = new Size(646, 152)
            };
            _rbMigrate = new RadioButton
            {
                Text = "Install Fork && Migrate Existing Configs",
                Font = _cardTitleFont,
                ForeColor = TextPrimary,
                BackColor = Color.Transparent,
                AutoSize = true,
                Location = new Point(14, 12),
                Cursor = Cursors.Hand
            };
            _rbMigrate.CheckedChanged += ModeRadio_CheckedChanged;

            var lblMigrateDesc = new Label
            {
                Text = "First time installing this fork — installs to a new folder and copies your existing SmartGoldbergEmu configs without touching the original.",
                Font = _smallFont,
                ForeColor = TextSecondary,
                Location = new Point(34, 36),
                Size = new Size(596, 30),
                BackColor = Color.Transparent
            };

            _sourcePickerRow = new Panel
            {
                Location = new Point(34, 70),
                Size = new Size(596, 72),
                BackColor = Color.Transparent
            };

            var lblSrcCaption = new Label
            {
                Text = "Existing SmartGoldbergEmu folder:",
                Font = _smallFont,
                ForeColor = TextSecondary,
                AutoSize = true,
                Location = new Point(0, 0)
            };

            _txtSourceDir = CreateDarkTextBox(new Point(0, 20), new Size(494, 26));
            _txtSourceDir.TextChanged += (s, e) => UpdateStep1Validation();

            _btnBrowseSource = CreateSecondaryButton("Browse...", new Point(504, 18), new Size(92, 29));
            _btnBrowseSource.Click += BtnBrowseSource_Click;

            _lblSourceStatus = new Label
            {
                Text = string.Empty,
                Font = _smallFont,
                ForeColor = TextMuted,
                Location = new Point(0, 50),
                Size = new Size(596, 18),
                AutoEllipsis = true
            };

            _sourcePickerRow.Controls.Add(lblSrcCaption);
            _sourcePickerRow.Controls.Add(_txtSourceDir);
            _sourcePickerRow.Controls.Add(_btnBrowseSource);
            _sourcePickerRow.Controls.Add(_lblSourceStatus);

            _cardMigrate.Controls.Add(_rbMigrate);
            _cardMigrate.Controls.Add(lblMigrateDesc);
            _cardMigrate.Controls.Add(_sourcePickerRow);
            WireCardClick(_cardMigrate, () => SelectMode(InstallMode.Migrate));
            lblMigrateDesc.Click += (s, e) => SelectMode(InstallMode.Migrate);

            // Option B: Fresh Install
            _cardFresh = new ModeCardPanel
            {
                Location = new Point(0, 164),
                Size = new Size(646, 72)
            };
            _rbFresh = new RadioButton
            {
                Text = "Fresh Install",
                Font = _cardTitleFont,
                ForeColor = TextPrimary,
                BackColor = Color.Transparent,
                AutoSize = true,
                Location = new Point(14, 12),
                Cursor = Cursors.Hand
            };
            _rbFresh.CheckedChanged += ModeRadio_CheckedChanged;

            var lblFreshDesc = new Label
            {
                Text = "Clean install into a new folder with no prior configs.",
                Font = _smallFont,
                ForeColor = TextSecondary,
                Location = new Point(34, 38),
                Size = new Size(596, 20),
                BackColor = Color.Transparent
            };
            _cardFresh.Controls.Add(_rbFresh);
            _cardFresh.Controls.Add(lblFreshDesc);
            WireCardClick(_cardFresh, () => SelectMode(InstallMode.Fresh));
            lblFreshDesc.Click += (s, e) => SelectMode(InstallMode.Fresh);

            // Option C: Update Existing Fork
            _cardUpdate = new ModeCardPanel
            {
                Location = new Point(0, 248),
                Size = new Size(646, 78)
            };
            _rbUpdate = new RadioButton
            {
                Text = "Update Existing Fork Installation",
                Font = _cardTitleFont,
                ForeColor = TextPrimary,
                BackColor = Color.Transparent,
                AutoSize = true,
                Location = new Point(14, 12),
                Cursor = Cursors.Hand
            };
            _rbUpdate.CheckedChanged += ModeRadio_CheckedChanged;

            var lblUpdateDesc = new Label
            {
                Text = "Updates SmartGoldbergEmu.exe in an existing fork folder while preserving settings.ini, games\\, goldberg\\, and workshop\\.",
                Font = _smallFont,
                ForeColor = TextSecondary,
                Location = new Point(34, 38),
                Size = new Size(596, 30),
                BackColor = Color.Transparent
            };
            _cardUpdate.Controls.Add(_rbUpdate);
            _cardUpdate.Controls.Add(lblUpdateDesc);
            WireCardClick(_cardUpdate, () => SelectMode(InstallMode.Update));
            lblUpdateDesc.Click += (s, e) => SelectMode(InstallMode.Update);

            panel.Controls.Add(_cardMigrate);
            panel.Controls.Add(_cardFresh);
            panel.Controls.Add(_cardUpdate);
            return panel;
        }

        private Panel BuildStep2Panel()
        {
            var panel = new Panel { Dock = DockStyle.Fill, BackColor = BgWindow };

            _lblTargetHeading = new Label
            {
                Text = "Target installation folder:",
                Font = _sectionFont,
                ForeColor = TextPrimary,
                AutoSize = true,
                Location = new Point(0, 0)
            };

            _txtTargetDir = CreateDarkTextBox(new Point(0, 28), new Size(542, 28));
            _txtTargetDir.TextChanged += TxtTargetDir_TextChanged;

            _btnBrowseTarget = CreateSecondaryButton("Browse...", new Point(552, 26), new Size(94, 30));
            _btnBrowseTarget.Click += BtnBrowseTarget_Click;

            // Live inline validation / safety banner
            _bannerStep2 = new Panel
            {
                Location = new Point(0, 68),
                Size = new Size(646, 52),
                BackColor = BannerSuccessBg,
                Padding = new Padding(12, 8, 12, 8)
            };
            _bannerStep2.Paint += (s, e) =>
            {
                Color borderColor = _bannerStep2.Tag is Color ? (Color)_bannerStep2.Tag : BannerSuccessBorder;
                using (var pen = new Pen(borderColor))
                    e.Graphics.DrawRectangle(pen, 0, 0, _bannerStep2.Width - 1, _bannerStep2.Height - 1);
            };

            _lblStep2BannerText = new Label
            {
                Dock = DockStyle.Fill,
                Font = _smallFont,
                ForeColor = BannerSuccessText,
                TextAlign = ContentAlignment.MiddleLeft
            };
            _bannerStep2.Controls.Add(_lblStep2BannerText);

            // Shortcuts card
            var shortcutsCard = CreateStaticCard(new Point(0, 134), new Size(646, 88));
            var lblShortcutsHeader = new Label
            {
                Text = "Shortcuts",
                Font = _cardTitleFont,
                ForeColor = TextPrimary,
                AutoSize = true,
                Location = new Point(14, 10)
            };

            _chkDesktopShortcut = new CheckBox
            {
                Text = "Create Desktop shortcut",
                Font = _bodyFont,
                ForeColor = TextPrimary,
                AutoSize = true,
                Checked = true,
                Location = new Point(16, 36),
                Cursor = Cursors.Hand
            };

            _chkStartMenuShortcut = new CheckBox
            {
                Text = "Create Start Menu shortcut",
                Font = _bodyFont,
                ForeColor = TextPrimary,
                AutoSize = true,
                Checked = true,
                Location = new Point(16, 60),
                Cursor = Cursors.Hand
            };

            shortcutsCard.Controls.Add(lblShortcutsHeader);
            shortcutsCard.Controls.Add(_chkDesktopShortcut);
            shortcutsCard.Controls.Add(_chkStartMenuShortcut);

            // Summary card
            var summaryCard = CreateStaticCard(new Point(0, 234), new Size(646, 94));
            var lblSummaryHeader = new Label
            {
                Text = "Ready to Install",
                Font = _cardTitleFont,
                ForeColor = AccentGold,
                AutoSize = true,
                Location = new Point(14, 10)
            };

            _lblStep2Summary = new Label
            {
                Font = _smallFont,
                ForeColor = TextSecondary,
                Location = new Point(14, 34),
                Size = new Size(618, 52)
            };
            summaryCard.Controls.Add(lblSummaryHeader);
            summaryCard.Controls.Add(_lblStep2Summary);

            panel.Controls.Add(_lblTargetHeading);
            panel.Controls.Add(_txtTargetDir);
            panel.Controls.Add(_btnBrowseTarget);
            panel.Controls.Add(_bannerStep2);
            panel.Controls.Add(shortcutsCard);
            panel.Controls.Add(summaryCard);
            return panel;
        }

        private Panel BuildStep3Panel()
        {
            var panel = new Panel { Dock = DockStyle.Fill, BackColor = BgWindow };

            _lblInstallStatus = new Label
            {
                Text = "Preparing installation...",
                Font = _sectionFont,
                ForeColor = TextPrimary,
                Location = new Point(0, 0),
                Size = new Size(560, 24),
                AutoEllipsis = true
            };

            _lblInstallPercent = new Label
            {
                Text = "0%",
                Font = _sectionFont,
                ForeColor = AccentGold,
                Location = new Point(570, 0),
                Size = new Size(76, 24),
                TextAlign = ContentAlignment.MiddleRight
            };

            _progressBar = new DarkProgressBar
            {
                Location = new Point(0, 32),
                Size = new Size(646, 18),
                Value = 0
            };

            _txtInstallLog = new TextBox
            {
                Location = new Point(0, 62),
                Size = new Size(646, 206),
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = BgLog,
                ForeColor = Color.FromArgb(209, 213, 219),
                Font = _monoFont,
                BorderStyle = BorderStyle.FixedSingle
            };

            _bannerStep3Error = new Panel
            {
                Location = new Point(0, 276),
                Size = new Size(646, 52),
                BackColor = BannerErrorBg,
                Padding = new Padding(12, 6, 12, 6),
                Visible = false
            };
            _bannerStep3Error.Paint += (s, e) =>
            {
                using (var pen = new Pen(BannerErrorBorder))
                    e.Graphics.DrawRectangle(pen, 0, 0, _bannerStep3Error.Width - 1, _bannerStep3Error.Height - 1);
            };

            _lblStep3ErrorText = new Label
            {
                Dock = DockStyle.Fill,
                Font = _smallFont,
                ForeColor = BannerErrorText,
                TextAlign = ContentAlignment.MiddleLeft
            };
            _bannerStep3Error.Controls.Add(_lblStep3ErrorText);

            panel.Controls.Add(_lblInstallStatus);
            panel.Controls.Add(_lblInstallPercent);
            panel.Controls.Add(_progressBar);
            panel.Controls.Add(_txtInstallLog);
            panel.Controls.Add(_bannerStep3Error);
            return panel;
        }

        private Panel BuildStep4Panel()
        {
            var panel = new Panel { Dock = DockStyle.Fill, BackColor = BgWindow };

            var successCard = CreateStaticCard(new Point(0, 0), new Size(646, 94));
            successCard.BackColor = BannerSuccessBg;
            successCard.Tag = BannerSuccessBorder;

            _lblFinishHeading = new Label
            {
                Text = "Installation Complete!",
                Font = _finishHeadingFont,
                ForeColor = BannerSuccessText,
                AutoSize = true,
                Location = new Point(16, 14)
            };

            _lblFinishSafety = new Label
            {
                Text = "SmartGoldbergEmu Fork has been installed and is ready to use.",
                Font = _bodyFont,
                ForeColor = TextPrimary,
                Location = new Point(16, 46),
                Size = new Size(614, 38)
            };

            successCard.Controls.Add(_lblFinishHeading);
            successCard.Controls.Add(_lblFinishSafety);

            var lblLocCaption = new Label
            {
                Text = "Installed location:",
                Font = _smallFont,
                ForeColor = TextSecondary,
                AutoSize = true,
                Location = new Point(0, 110)
            };

            _txtFinishLocation = CreateDarkTextBox(new Point(0, 130), new Size(528, 26));
            _txtFinishLocation.ReadOnly = true;

            _btnOpenFolder = CreateSecondaryButton("Open Folder", new Point(538, 128), new Size(108, 29));
            _btnOpenFolder.Click += BtnOpenFolder_Click;

            var detailsCard = CreateStaticCard(new Point(0, 170), new Size(646, 108));
            var lblDetailsTitle = new Label
            {
                Text = "Installation Summary",
                Font = _cardTitleFont,
                ForeColor = TextPrimary,
                AutoSize = true,
                Location = new Point(14, 10)
            };

            _lblFinishDetails = new Label
            {
                Font = _smallFont,
                ForeColor = TextSecondary,
                Location = new Point(14, 34),
                Size = new Size(618, 66)
            };

            detailsCard.Controls.Add(lblDetailsTitle);
            detailsCard.Controls.Add(_lblFinishDetails);

            _chkLaunchNow = new CheckBox
            {
                Text = "Launch SmartGoldbergEmu now",
                Font = _cardTitleFont,
                ForeColor = TextPrimary,
                AutoSize = true,
                Checked = true,
                Location = new Point(2, 294),
                Cursor = Cursors.Hand
            };

            panel.Controls.Add(successCard);
            panel.Controls.Add(lblLocCaption);
            panel.Controls.Add(_txtFinishLocation);
            panel.Controls.Add(_btnOpenFolder);
            panel.Controls.Add(detailsCard);
            panel.Controls.Add(_chkLaunchNow);
            return panel;
        }

        private void ApplyInitialState()
        {
            if (!string.IsNullOrEmpty(_detectedExistingSge))
            {
                _txtSourceDir.Text = _detectedExistingSge;
            }

            SelectMode(_selectedMode);
        }

        private void SelectMode(InstallMode mode)
        {
            _selectedMode = mode;

            _rbMigrate.Checked = mode == InstallMode.Migrate;
            _rbFresh.Checked = mode == InstallMode.Fresh;
            _rbUpdate.Checked = mode == InstallMode.Update;

            _cardMigrate.IsSelected = mode == InstallMode.Migrate;
            _cardFresh.IsSelected = mode == InstallMode.Fresh;
            _cardUpdate.IsSelected = mode == InstallMode.Update;

            bool migrateEnabled = mode == InstallMode.Migrate;
            _txtSourceDir.Enabled = migrateEnabled;
            _btnBrowseSource.Enabled = migrateEnabled;

            UpdateStep1Validation();
        }

        private void ModeRadio_CheckedChanged(object sender, EventArgs e)
        {
            RadioButton rb = sender as RadioButton;
            if (rb == null || !rb.Checked)
                return;

            if (rb == _rbMigrate)
                SelectMode(InstallMode.Migrate);
            else if (rb == _rbFresh)
                SelectMode(InstallMode.Fresh);
            else if (rb == _rbUpdate)
                SelectMode(InstallMode.Update);
        }

        private void UpdateStep1Validation()
        {
            if (_selectedMode != InstallMode.Migrate)
            {
                _lblSourceStatus.Text = string.IsNullOrEmpty(_detectedExistingSge)
                    ? "Select the option above if you want to copy configs from an existing SmartGoldbergEmu folder."
                    : "Detected existing SmartGoldbergEmu at: " + _detectedExistingSge;
                _lblSourceStatus.ForeColor = TextMuted;

                if (_currentStep == 1)
                    SetPrimaryButtonEnabled(true);
                return;
            }

            ValidationOutcome check = InstallerEngine.ValidateSourceStep(InstallMode.Migrate, _txtSourceDir.Text);
            if (!check.IsValid)
            {
                _lblSourceStatus.Text = check.ErrorMessage;
                _lblSourceStatus.ForeColor = BannerErrorBorder;
                if (_currentStep == 1)
                    SetPrimaryButtonEnabled(false);
            }
            else if (!string.IsNullOrEmpty(check.WarningMessage))
            {
                _lblSourceStatus.Text = check.WarningMessage;
                _lblSourceStatus.ForeColor = BannerWarnBorder;
                if (_currentStep == 1)
                    SetPrimaryButtonEnabled(true);
            }
            else
            {
                bool isDetected = !string.IsNullOrEmpty(_detectedExistingSge) &&
                    string.Equals(_txtSourceDir.Text.Trim(), _detectedExistingSge, StringComparison.OrdinalIgnoreCase);

                _lblSourceStatus.Text = isDetected
                    ? "Detected automatically — original folder will be read-only and never modified."
                    : "Valid SmartGoldbergEmu folder — original folder will never be modified.";
                _lblSourceStatus.ForeColor = BannerSuccessBorder;
                if (_currentStep == 1)
                    SetPrimaryButtonEnabled(true);
            }
        }

        private void PrepareStep2()
        {
            switch (_selectedMode)
            {
                case InstallMode.Migrate:
                    _lblTargetHeading.Text = "Choose a separate folder for the new SmartGoldbergEmu Fork installation:";
                    break;
                case InstallMode.Fresh:
                    _lblTargetHeading.Text = "Choose where to install SmartGoldbergEmu Fork:";
                    break;
                case InstallMode.Update:
                    _lblTargetHeading.Text = "Select your existing SmartGoldbergEmu Fork folder to update:";
                    break;
            }

            string currentSource = _selectedMode == InstallMode.Migrate
                ? _txtSourceDir.Text.Trim()
                : _detectedExistingSge;

            bool modeOrSourceChanged = _lastTargetSeededMode != _selectedMode ||
                !string.Equals(_lastTargetSeededSource, currentSource, StringComparison.OrdinalIgnoreCase);

            if (!_targetEditedByUser || modeOrSourceChanged || string.IsNullOrWhiteSpace(_txtTargetDir.Text))
            {
                string defaultTarget = InstallerEngine.GetDefaultTargetDirectory(_selectedMode, currentSource);
                _suppressTargetTextChanged = true;
                try
                {
                    _txtTargetDir.Text = defaultTarget;
                }
                finally
                {
                    _suppressTargetTextChanged = false;
                }

                _targetEditedByUser = false;
                _lastTargetSeededMode = _selectedMode;
                _lastTargetSeededSource = currentSource;
            }

            UpdateStep2Validation();
        }

        private void TxtTargetDir_TextChanged(object sender, EventArgs e)
        {
            if (!_suppressTargetTextChanged)
                _targetEditedByUser = true;

            if (_currentStep == 2)
                UpdateStep2Validation();
        }

        private void UpdateStep2Validation()
        {
            InstallOptions options = BuildCurrentOptions();
            ValidationOutcome validation = InstallerEngine.ValidateOptions(options);

            if (!validation.IsValid)
            {
                SetBanner(_bannerStep2, _lblStep2BannerText, BannerErrorBg, BannerErrorBorder, BannerErrorText, validation.ErrorMessage);
                SetPrimaryButtonEnabled(false);
            }
            else if (!string.IsNullOrEmpty(validation.WarningMessage))
            {
                SetBanner(_bannerStep2, _lblStep2BannerText, BannerWarnBg, BannerWarnBorder, BannerWarnText, validation.WarningMessage);
                SetPrimaryButtonEnabled(true);
            }
            else
            {
                string okText;
                if (_selectedMode == InstallMode.Migrate)
                {
                    okText = "Safe separate folder: your original SmartGoldbergEmu installation will remain completely untouched.";
                }
                else if (_selectedMode == InstallMode.Update)
                {
                    okText = "Existing settings.ini, games\\, goldberg\\, and workshop\\ in this folder will be preserved.";
                }
                else
                {
                    okText = "Ready for a clean standalone installation in the selected folder.";
                }

                SetBanner(_bannerStep2, _lblStep2BannerText, BannerSuccessBg, BannerSuccessBorder, BannerSuccessText, okText);
                SetPrimaryButtonEnabled(true);
            }

            UpdateStep2Summary();
        }

        private void UpdateStep2Summary()
        {
            var sb = new StringBuilder();
            sb.AppendLine("• Extracts SmartGoldbergEmu.exe, README.md, and LICENSE into the target folder.");

            if (_selectedMode == InstallMode.Migrate)
            {
                sb.AppendLine("• Copies settings.ini, games\\, and goldberg\\ from your existing folder (read-only on source).");
            }
            else if (_selectedMode == InstallMode.Update)
            {
                sb.AppendLine("• Replaces SmartGoldbergEmu.exe while keeping settings.ini, games\\, goldberg\\, and workshop\\ intact.");
            }
            else
            {
                sb.AppendLine("• Creates a fresh portable installation with no existing configs copied.");
            }

            _lblStep2Summary.Text = sb.ToString().TrimEnd();
        }

        private InstallOptions BuildCurrentOptions()
        {
            return new InstallOptions
            {
                Mode = _selectedMode,
                SourceDirectory = _selectedMode == InstallMode.Migrate ? _txtSourceDir.Text.Trim() : null,
                TargetDirectory = _txtTargetDir.Text.Trim(),
                CreateDesktopShortcut = _chkDesktopShortcut.Checked,
                CreateStartMenuShortcut = _chkStartMenuShortcut.Checked
            };
        }

        private void ShowStep(int step)
        {
            _currentStep = step;

            _step1Panel.Visible = step == 1;
            _step2Panel.Visible = step == 2;
            _step3Panel.Visible = step == 3;
            _step4Panel.Visible = step == 4;

            for (int i = 0; i < _stepPills.Length; i++)
            {
                int idx = i + 1;
                if (idx == step)
                    _stepPills[i].ForeColor = AccentGold;
                else if (idx < step)
                    _stepPills[i].ForeColor = BannerSuccessBorder;
                else
                    _stepPills[i].ForeColor = TextMuted;
            }

            switch (step)
            {
                case 1:
                    _lblHeaderSubtitle.Text = "Choose how you want to install SmartGoldbergEmu Fork.";
                    _btnBack.Visible = false;
                    _btnCancel.Visible = true;
                    _btnCancel.Enabled = true;
                    _btnNext.Text = "Next >";
                    UpdateStep1Validation();
                    break;

                case 2:
                    _lblHeaderSubtitle.Text = "Select the target folder and shortcuts.";
                    _btnBack.Visible = true;
                    _btnBack.Enabled = true;
                    _btnCancel.Visible = true;
                    _btnCancel.Enabled = true;
                    _btnNext.Text = "Install";
                    PrepareStep2();
                    break;

                case 3:
                    _lblHeaderSubtitle.Text = "Installing SmartGoldbergEmu Fork...";
                    _btnBack.Visible = true;
                    _btnBack.Enabled = false;
                    _btnCancel.Visible = true;
                    _btnCancel.Enabled = false;
                    _btnNext.Text = "Installing...";
                    SetPrimaryButtonEnabled(false);
                    break;

                case 4:
                    _lblHeaderSubtitle.Text = "SmartGoldbergEmu Fork is ready to launch.";
                    _btnBack.Visible = false;
                    _btnCancel.Visible = false;
                    _btnNext.Text = "Finish";
                    SetPrimaryButtonEnabled(true);
                    PopulateFinishStep();
                    break;
            }
        }

        private async void BtnNext_Click(object sender, EventArgs e)
        {
            if (_currentStep == 1)
            {
                ValidationOutcome srcCheck = InstallerEngine.ValidateSourceStep(_selectedMode, _txtSourceDir.Text);
                if (!srcCheck.IsValid)
                {
                    UpdateStep1Validation();
                    return;
                }

                ShowStep(2);
                return;
            }

            if (_currentStep == 2)
            {
                InstallOptions opts = BuildCurrentOptions();
                ValidationOutcome validation = InstallerEngine.ValidateOptions(opts);
                if (!validation.IsValid)
                {
                    UpdateStep2Validation();
                    return;
                }

                ShowStep(3);
                await RunInstallStepAsync(opts);
                return;
            }

            if (_currentStep == 3)
            {
                // Retry after failure
                InstallOptions opts = BuildCurrentOptions();
                await RunInstallStepAsync(opts);
                return;
            }

            if (_currentStep == 4)
            {
                if (_chkLaunchNow.Checked && _lastInstallResult != null &&
                    !string.IsNullOrEmpty(_lastInstallResult.InstalledExePath) &&
                    File.Exists(_lastInstallResult.InstalledExePath))
                {
                    try
                    {
                        var startInfo = new ProcessStartInfo
                        {
                            FileName = _lastInstallResult.InstalledExePath,
                            WorkingDirectory = _lastInstallResult.TargetDirectory,
                            UseShellExecute = true
                        };
                        Process.Start(startInfo);
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(
                            this,
                            "SmartGoldbergEmu was installed, but could not be launched automatically:\n" + ex.Message,
                            "Launch SmartGoldbergEmu",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Warning);
                    }
                }

                Close();
            }
        }

        private async Task RunInstallStepAsync(InstallOptions options)
        {
            if (_isInstalling)
                return;

            _isInstalling = true;
            _bannerStep3Error.Visible = false;
            _txtInstallLog.Clear();
            _progressBar.Value = 0;
            _lblInstallPercent.Text = "0%";
            _lblInstallStatus.Text = "Starting installation...";
            _btnBack.Enabled = false;
            _btnCancel.Enabled = false;
            _btnNext.Text = "Installing...";
            SetPrimaryButtonEnabled(false);

            if (_installCts != null)
            {
                _installCts.Dispose();
            }
            _installCts = new CancellationTokenSource();

            var progress = new Progress<InstallProgressUpdate>(update =>
            {
                if (IsDisposed || Disposing || update == null)
                    return;

                _progressBar.Value = update.Percent;
                _lblInstallPercent.Text = update.Percent + "%";

                if (!string.IsNullOrWhiteSpace(update.Message))
                {
                    _lblInstallStatus.Text = update.Message;
                    string prefix = update.IsWarning ? "[WARN] " : "[INFO] ";
                    _txtInstallLog.AppendText(prefix + update.Message + Environment.NewLine);
                }
            });

            InstallResult result;
            try
            {
                result = await _engine.InstallAsync(options, progress, _installCts.Token);
            }
            catch (Exception ex)
            {
                result = new InstallResult
                {
                    Success = false,
                    ErrorMessage = "Unexpected error: " + ex.Message,
                    Mode = options.Mode,
                    TargetDirectory = options.TargetDirectory
                };
            }
            finally
            {
                _isInstalling = false;
            }

            if (IsDisposed || Disposing)
                return;

            _lastInstallResult = result;

            if (result.Success)
            {
                _progressBar.Value = 100;
                _lblInstallPercent.Text = "100%";
                _lblInstallStatus.Text = "Installation complete!";
                await Task.Delay(250);

                if (!IsDisposed && !Disposing)
                {
                    ShowStep(4);
                }
            }
            else
            {
                _lblInstallStatus.Text = "Installation failed.";
                _lblStep3ErrorText.Text = result.ErrorMessage ?? "An unknown error occurred during installation.";
                _bannerStep3Error.Visible = true;
                _btnBack.Enabled = true;
                _btnCancel.Enabled = true;
                _btnNext.Text = "Retry";
                SetPrimaryButtonEnabled(true);
            }
        }

        private void PopulateFinishStep()
        {
            if (_lastInstallResult == null)
                return;

            _txtFinishLocation.Text = _lastInstallResult.TargetDirectory ?? string.Empty;

            if (_lastInstallResult.Mode == InstallMode.Migrate)
            {
                _lblFinishSafety.Text =
                    "Your configs have been copied to the new fork folder. Your original SmartGoldbergEmu installation (" +
                    _lastInstallResult.SourceDirectory + ") was NOT modified.";
            }
            else if (_lastInstallResult.Mode == InstallMode.Update)
            {
                _lblFinishSafety.Text =
                    "SmartGoldbergEmu.exe has been updated while preserving your existing settings.ini, games\\, goldberg\\, and workshop\\ data.";
            }
            else
            {
                _lblFinishSafety.Text =
                    "SmartGoldbergEmu Fork has been cleanly installed and is ready to launch.";
            }

            var sb = new StringBuilder();
            sb.AppendLine("• Installed files: " + string.Join(", ", _lastInstallResult.ExtractedFiles));

            if (_lastInstallResult.Mode == InstallMode.Migrate)
            {
                string migrated = _lastInstallResult.MigratedItems.Count > 0
                    ? string.Join(", ", _lastInstallResult.MigratedItems)
                    : "(none found in source folder)";
                sb.AppendLine("• Migrated configs: " + migrated);
            }
            else if (_lastInstallResult.Mode == InstallMode.Update && _lastInstallResult.PreservedItems.Count > 0)
            {
                sb.AppendLine("• Preserved data: " + string.Join(", ", _lastInstallResult.PreservedItems));
            }

            if (_lastInstallResult.CreatedShortcuts.Count > 0)
            {
                sb.AppendLine("• Shortcuts created: " + _lastInstallResult.CreatedShortcuts.Count);
            }

            _lblFinishDetails.Text = sb.ToString().TrimEnd();
        }

        private void BtnBack_Click(object sender, EventArgs e)
        {
            if (_isInstalling)
                return;

            if (_currentStep == 2)
                ShowStep(1);
            else if (_currentStep == 3)
                ShowStep(2);
        }

        private void BtnCancel_Click(object sender, EventArgs e)
        {
            if (_isInstalling)
                return;

            Close();
        }

        private void BtnBrowseSource_Click(object sender, EventArgs e)
        {
            string picked = BrowseForFolder(
                "Select your existing SmartGoldbergEmu folder (read-only — will NOT be modified)",
                _txtSourceDir.Text,
                showNewFolderButton: false);

            if (!string.IsNullOrEmpty(picked))
            {
                _txtSourceDir.Text = picked;
                SelectMode(InstallMode.Migrate);
            }
        }

        private void BtnBrowseTarget_Click(object sender, EventArgs e)
        {
            string description = _selectedMode == InstallMode.Update
                ? "Select your existing SmartGoldbergEmu Fork folder to update"
                : "Select the folder where SmartGoldbergEmu Fork will be installed";

            string picked = BrowseForFolder(
                description,
                _txtTargetDir.Text,
                showNewFolderButton: _selectedMode != InstallMode.Update);

            if (!string.IsNullOrEmpty(picked))
            {
                _txtTargetDir.Text = picked;
            }
        }

        private void BtnOpenFolder_Click(object sender, EventArgs e)
        {
            string dir = _txtFinishLocation.Text;
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                return;

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = "\"" + dir + "\"",
                    UseShellExecute = true
                });
            }
            catch
            {
            }
        }

        private string BrowseForFolder(string description, string initialPath, bool showNewFolderButton)
        {
            using (var dialog = new FolderBrowserDialog())
            {
                dialog.Description = description;
                dialog.ShowNewFolderButton = showNewFolderButton;

                if (!string.IsNullOrWhiteSpace(initialPath))
                {
                    string candidate = initialPath.Trim().Trim('"');
                    if (Directory.Exists(candidate))
                    {
                        dialog.SelectedPath = candidate;
                    }
                    else
                    {
                        try
                        {
                            string parent = Path.GetDirectoryName(candidate);
                            if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent))
                                dialog.SelectedPath = parent;
                        }
                        catch
                        {
                        }
                    }
                }

                return dialog.ShowDialog(this) == DialogResult.OK ? dialog.SelectedPath : null;
            }
        }

        private void InstallerForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (_isInstalling)
            {
                e.Cancel = true;
            }
        }

        private void SetPrimaryButtonEnabled(bool enabled)
        {
            _btnNext.Enabled = enabled;
            _btnNext.BackColor = enabled ? AccentPrimary : AccentPrimaryDisabled;
            _btnNext.ForeColor = enabled ? Color.White : TextMuted;
            _btnNext.FlatAppearance.BorderColor = enabled ? AccentPrimary : BorderSubtle;
        }

        private static void SetBanner(Panel banner, Label label, Color bg, Color border, Color fg, string message)
        {
            banner.BackColor = bg;
            banner.Tag = border;
            label.ForeColor = fg;
            label.Text = message;
            banner.Invalidate();
        }

        private TextBox CreateDarkTextBox(Point location, Size size)
        {
            return new TextBox
            {
                Location = location,
                Size = size,
                BackColor = BgInput,
                ForeColor = TextPrimary,
                BorderStyle = BorderStyle.FixedSingle,
                Font = _bodyFont
            };
        }

        private Button CreatePrimaryButton(string text, Point location, Size size)
        {
            var btn = new Button
            {
                Text = text,
                Location = location,
                Size = size,
                FlatStyle = FlatStyle.Flat,
                BackColor = AccentPrimary,
                ForeColor = Color.White,
                Font = _buttonFont,
                Cursor = Cursors.Hand,
                UseVisualStyleBackColor = false
            };
            btn.FlatAppearance.BorderSize = 1;
            btn.FlatAppearance.BorderColor = AccentPrimary;
            btn.FlatAppearance.MouseOverBackColor = AccentPrimaryHover;
            btn.FlatAppearance.MouseDownBackColor = AccentPrimary;
            return btn;
        }

        private Button CreateSecondaryButton(string text, Point location, Size size)
        {
            var btn = new Button
            {
                Text = text,
                Location = location,
                Size = size,
                FlatStyle = FlatStyle.Flat,
                BackColor = ButtonSecondaryBg,
                ForeColor = TextPrimary,
                Font = _buttonFont,
                Cursor = Cursors.Hand,
                UseVisualStyleBackColor = false
            };
            btn.FlatAppearance.BorderSize = 1;
            btn.FlatAppearance.BorderColor = BorderSubtle;
            btn.FlatAppearance.MouseOverBackColor = ButtonSecondaryHover;
            btn.FlatAppearance.MouseDownBackColor = BgCard;
            return btn;
        }

        private static Panel CreateStaticCard(Point location, Size size)
        {
            var card = new Panel
            {
                Location = location,
                Size = size,
                BackColor = BgCard,
                Tag = BorderSubtle
            };
            card.Paint += (s, e) =>
            {
                Color border = card.Tag is Color ? (Color)card.Tag : BorderSubtle;
                using (var pen = new Pen(border))
                    e.Graphics.DrawRectangle(pen, 0, 0, card.Width - 1, card.Height - 1);
            };
            return card;
        }

        private static void WireCardClick(ModeCardPanel card, Action onSelect)
        {
            card.Click += (s, e) => onSelect();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_installCts != null)
                {
                    _installCts.Dispose();
                    _installCts = null;
                }

                if (_headerIconBitmap != null)
                {
                    _headerIconBitmap.Dispose();
                    _headerIconBitmap = null;
                }

                if (_appIcon != null)
                {
                    _appIcon.Dispose();
                    _appIcon = null;
                }

                foreach (Font f in _ownedFonts)
                {
                    f.Dispose();
                }
                _ownedFonts.Clear();
            }

            base.Dispose(disposing);
        }

        private sealed class ModeCardPanel : Panel
        {
            private bool _isSelected;
            private bool _isHovered;

            public ModeCardPanel()
            {
                DoubleBuffered = true;
                BackColor = BgCard;
                Cursor = Cursors.Hand;
                MouseEnter += (s, e) => { _isHovered = true; UpdateSurface(); };
                MouseLeave += (s, e) => { _isHovered = false; UpdateSurface(); };
            }

            public bool IsSelected
            {
                get { return _isSelected; }
                set
                {
                    _isSelected = value;
                    UpdateSurface();
                }
            }

            private void UpdateSurface()
            {
                BackColor = _isSelected ? BgCardSelected : (_isHovered ? BgCardHover : BgCard);
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                Color border = _isSelected ? BorderSelected : BorderSubtle;
                int thickness = _isSelected ? 2 : 1;
                using (var pen = new Pen(border, thickness))
                {
                    int inset = thickness == 2 ? 1 : 0;
                    e.Graphics.DrawRectangle(
                        pen,
                        inset,
                        inset,
                        Width - 1 - inset * 2,
                        Height - 1 - inset * 2);
                }
            }
        }

        private sealed class DarkProgressBar : Control
        {
            private int _value;

            public DarkProgressBar()
            {
                SetStyle(
                    ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.UserPaint |
                    ControlStyles.ResizeRedraw,
                    true);
            }

            public int Value
            {
                get { return _value; }
                set
                {
                    int clamped = Math.Max(0, Math.Min(100, value));
                    if (_value != clamped)
                    {
                        _value = clamped;
                        Invalidate();
                    }
                }
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Rectangle rect = ClientRectangle;
                if (rect.Width <= 0 || rect.Height <= 0)
                    return;

                e.Graphics.SmoothingMode = SmoothingMode.None;

                using (var bgBrush = new SolidBrush(BgInput))
                    e.Graphics.FillRectangle(bgBrush, rect);

                int innerWidth = rect.Width - 2;
                int fillWidth = (int)Math.Round(innerWidth * (_value / 100.0));
                if (fillWidth > 0)
                {
                    var fillRect = new Rectangle(1, 1, fillWidth, rect.Height - 2);
                    using (var fillBrush = new LinearGradientBrush(
                        fillRect,
                        AccentPrimary,
                        AccentGold,
                        LinearGradientMode.Horizontal))
                    {
                        e.Graphics.FillRectangle(fillBrush, fillRect);
                    }
                }

                using (var pen = new Pen(BorderSubtle))
                    e.Graphics.DrawRectangle(pen, 0, 0, rect.Width - 1, rect.Height - 1);
            }
        }
    }
}
