using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using SmartGoldbergEmu.Constants;
using SmartGoldbergEmu.Helpers;
using SmartGoldbergEmu.Models;
using SmartGoldbergEmu.Services;

namespace SmartGoldbergEmu.Forms
{
    public class WorkshopBrowserForm : ThemedForm
    {
        private readonly ulong _appId;
        private readonly string _gameName;
        private readonly List<string> _preselectedWorkshopIds;
        private readonly WorkshopSearchService _searchService;
        private readonly SteamCmdService _steamCmdService;
        private readonly GameModStateService _modStateService;
        private readonly ParadoxModSyncService _paradoxSyncService;
        private readonly AppDataService _appDataService;

        private TextBox txtSearch;
        private ComboBox cmbSort;
        private Button btnSearch;
        private Button btnPrevPage;
        private Label lblPage;
        private Button btnNextPage;

        private Label lblDirectUrl;
        private TextBox txtDirectUrl;
        private Button btnResolveUrl;

        private ListView lstResults;
        private ColumnHeader colTitle;
        private ColumnHeader colWorkshopId;
        private ColumnHeader colAuthor;
        private ColumnHeader colSize;
        private ColumnHeader colSubs;
        private ColumnHeader colType;

        private Button btnSelectAll;
        private Button btnSelectNone;
        private Label lblSelectionCount;
        private Button btnOpenWorkshopWeb;
        private Button btnDownloadSelected;

        private GroupBox grpDownloadProgress;
        private Label lblDownloadStatus;
        private ProgressBar pbarDownload;
        private Button btnCancelDownload;
        private TextBox txtDownloadLog;
        private Button btnClose;

        private Font _logFont;
        private CancellationTokenSource _searchCts;
        private CancellationTokenSource _downloadCts;
        private bool _isSearching;
        private bool _isDownloading;
        private int _currentPage = 1;
        private bool _hasNextPage;
        private readonly List<WorkshopSearchItem> _displayedItems = new List<WorkshopSearchItem>();
        private readonly HashSet<string> _displayedItemIds = new HashSet<string>(StringComparer.Ordinal);
        private bool _suppressItemChecked;

        public bool ModsChanged { get; private set; }

        public WorkshopBrowserForm()
            : this(0, "Game", null, ResolveThemeService())
        {
        }

        public WorkshopBrowserForm(
            ulong appId,
            string gameName,
            IEnumerable<string> preselectedWorkshopIds = null,
            ThemeService themeService = null)
            : base(ResolveThemeService(themeService))
        {
            _appId = appId;
            _gameName = string.IsNullOrWhiteSpace(gameName) ? ("App " + appId) : gameName.Trim();
            _preselectedWorkshopIds = preselectedWorkshopIds != null
                ? preselectedWorkshopIds.Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim()).Distinct(StringComparer.Ordinal).ToList()
                : new List<string>();

            if (!DesignTimeHelper.IsDesignTime)
            {
                _searchService = ServiceLocator.WorkshopSearchService;
                _steamCmdService = ServiceLocator.SteamCmdService;
                _modStateService = ServiceLocator.GameModStateService;
                _paradoxSyncService = ServiceLocator.ParadoxModSyncService;
                _appDataService = ServiceLocator.AppDataService;
            }

            InitializeLayout();
            Load += WorkshopBrowserForm_Load;
        }

        private void InitializeLayout()
        {
            Text = _appId > 0
                ? $"Steam Workshop Browser - {_gameName} (AppID {_appId})"
                : "Steam Workshop Browser";
            StartPosition = FormStartPosition.CenterParent;
            MinimumSize = new Size(840, 650);
            ClientSize = new Size(920, 690);
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true;
            MinimizeBox = false;

            _logFont = new Font("Consolas", 8.5F, FontStyle.Regular, GraphicsUnit.Point);

            // Row 1: Search bar
            var lblSearch = new Label
            {
                Text = "Search:",
                AutoSize = true,
                Location = new Point(12, 16)
            };

            txtSearch = new TextBox
            {
                Location = new Point(62, 13),
                Size = new Size(340, 21),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            txtSearch.KeyDown += TxtSearch_KeyDown;

            cmbSort = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Location = new Point(410, 12),
                Size = new Size(135, 21),
                Anchor = AnchorStyles.Top | AnchorStyles.Right
            };
            cmbSort.Items.AddRange(new object[] { "Trending", "Most Subscribed", "Most Recent" });
            cmbSort.SelectedIndex = 0;
            cmbSort.SelectedIndexChanged += CmbSort_SelectedIndexChanged;

            btnSearch = new Button
            {
                Text = "Search",
                Location = new Point(553, 11),
                Size = new Size(80, 24),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                UseVisualStyleBackColor = true
            };
            btnSearch.Click += OnSearch_Click;

            btnPrevPage = new Button
            {
                Text = "< Prev",
                Location = new Point(645, 11),
                Size = new Size(68, 24),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Enabled = false,
                UseVisualStyleBackColor = true
            };
            btnPrevPage.Click += OnPrevPage_Click;

            lblPage = new Label
            {
                Text = "Page 1",
                TextAlign = ContentAlignment.MiddleCenter,
                Location = new Point(717, 15),
                Size = new Size(115, 16),
                Anchor = AnchorStyles.Top | AnchorStyles.Right
            };

            btnNextPage = new Button
            {
                Text = "Next >",
                Location = new Point(838, 11),
                Size = new Size(70, 24),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Enabled = false,
                UseVisualStyleBackColor = true
            };
            btnNextPage.Click += OnNextPage_Click;

            // Row 2: Direct Workshop / Collection URL or ID
            lblDirectUrl = new Label
            {
                Text = "Paste Workshop / Collection URL or ID:",
                AutoSize = true,
                Location = new Point(12, 46)
            };

            txtDirectUrl = new TextBox
            {
                Location = new Point(222, 43),
                Size = new Size(550, 21),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            txtDirectUrl.KeyDown += TxtDirectUrl_KeyDown;

            btnResolveUrl = new Button
            {
                Text = "Add / Resolve URL",
                Location = new Point(780, 41),
                Size = new Size(128, 24),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                UseVisualStyleBackColor = true
            };
            btnResolveUrl.Click += OnResolveUrl_Click;

            // Row 3: Results ListView
            colTitle = new ColumnHeader { Text = "Title", Width = 340 };
            colWorkshopId = new ColumnHeader { Text = "Workshop ID", Width = 115 };
            colAuthor = new ColumnHeader { Text = "Author", Width = 130 };
            colSize = new ColumnHeader { Text = "Size", Width = 85 };
            colSubs = new ColumnHeader { Text = "Subscriptions", Width = 95 };
            colType = new ColumnHeader { Text = "Type", Width = 95 };

            lstResults = new ListView
            {
                Location = new Point(12, 74),
                Size = new Size(896, 366),
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                View = View.Details,
                FullRowSelect = true,
                CheckBoxes = true,
                HideSelection = false,
                OwnerDraw = true,
                ShowItemToolTips = true,
                HeaderStyle = ColumnHeaderStyle.Nonclickable
            };
            lstResults.Columns.AddRange(new[] { colTitle, colWorkshopId, colAuthor, colSize, colSubs, colType });
            lstResults.DrawColumnHeader += LstResults_DrawColumnHeader;
            lstResults.DrawItem += LstResults_DrawItem;
            lstResults.DrawSubItem += LstResults_DrawSubItem;
            lstResults.ItemChecked += LstResults_ItemChecked;
            lstResults.Resize += LstResults_Resize;

            // Row 4: Selection & Download actions bar
            btnSelectAll = new Button
            {
                Text = "Select All",
                Location = new Point(12, 448),
                Size = new Size(82, 24),
                Anchor = AnchorStyles.Bottom | AnchorStyles.Left,
                UseVisualStyleBackColor = true
            };
            btnSelectAll.Click += OnSelectAll_Click;

            btnSelectNone = new Button
            {
                Text = "Select None",
                Location = new Point(100, 448),
                Size = new Size(90, 24),
                Anchor = AnchorStyles.Bottom | AnchorStyles.Left,
                UseVisualStyleBackColor = true
            };
            btnSelectNone.Click += OnSelectNone_Click;

            lblSelectionCount = new Label
            {
                Text = "0 selected",
                AutoSize = true,
                Location = new Point(200, 453),
                Anchor = AnchorStyles.Bottom | AnchorStyles.Left
            };

            btnOpenWorkshopWeb = new Button
            {
                Text = "Open Workshop Page",
                Location = new Point(604, 448),
                Size = new Size(140, 24),
                Anchor = AnchorStyles.Bottom | AnchorStyles.Right,
                UseVisualStyleBackColor = true
            };
            btnOpenWorkshopWeb.Click += OnOpenWorkshopWeb_Click;

            btnDownloadSelected = new Button
            {
                Text = "Download Selected",
                Location = new Point(752, 447),
                Size = new Size(156, 26),
                Anchor = AnchorStyles.Bottom | AnchorStyles.Right,
                Enabled = false,
                UseVisualStyleBackColor = true
            };
            btnDownloadSelected.Click += OnDownloadSelected_Click;

            // Row 5: Download progress & live log
            grpDownloadProgress = new GroupBox
            {
                Text = "Download Progress && SteamCMD Output",
                Location = new Point(12, 482),
                Size = new Size(896, 164),
                Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                TabStop = false
            };

            lblDownloadStatus = new Label
            {
                Text = "Ready.",
                Location = new Point(12, 20),
                Size = new Size(510, 18),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };

            pbarDownload = new ProgressBar
            {
                Location = new Point(530, 18),
                Size = new Size(260, 20),
                Minimum = 0,
                Maximum = 100,
                Value = 0,
                Anchor = AnchorStyles.Top | AnchorStyles.Right
            };

            btnCancelDownload = new Button
            {
                Text = "Cancel",
                Location = new Point(798, 16),
                Size = new Size(84, 24),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Enabled = false,
                UseVisualStyleBackColor = true
            };
            btnCancelDownload.Click += OnCancelDownload_Click;

            txtDownloadLog = new TextBox
            {
                Location = new Point(12, 45),
                Size = new Size(870, 108),
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                WordWrap = false,
                Font = _logFont
            };

            grpDownloadProgress.Controls.Add(lblDownloadStatus);
            grpDownloadProgress.Controls.Add(pbarDownload);
            grpDownloadProgress.Controls.Add(btnCancelDownload);
            grpDownloadProgress.Controls.Add(txtDownloadLog);

            // Row 7: Close button
            btnClose = new Button
            {
                Text = "Close",
                Location = new Point(820, 654),
                Size = new Size(88, 26),
                Anchor = AnchorStyles.Bottom | AnchorStyles.Right,
                UseVisualStyleBackColor = true
            };
            btnClose.Click += OnClose_Click;

            Controls.Add(lblSearch);
            Controls.Add(txtSearch);
            Controls.Add(cmbSort);
            Controls.Add(btnSearch);
            Controls.Add(btnPrevPage);
            Controls.Add(lblPage);
            Controls.Add(btnNextPage);
            Controls.Add(lblDirectUrl);
            Controls.Add(txtDirectUrl);
            Controls.Add(btnResolveUrl);
            Controls.Add(lstResults);
            Controls.Add(btnSelectAll);
            Controls.Add(btnSelectNone);
            Controls.Add(lblSelectionCount);
            Controls.Add(btnOpenWorkshopWeb);
            Controls.Add(btnDownloadSelected);
            Controls.Add(grpDownloadProgress);
            Controls.Add(btnClose);

            CancelButton = btnClose;
        }

        private async void WorkshopBrowserForm_Load(object sender, EventArgs e)
        {
            if (DesignTimeHelper.IsDesignTime)
                return;

            if (_preselectedWorkshopIds.Count > 0)
            {
                await LoadPreselectedModsForUpdateAsync().ConfigureAwait(true);
            }
            else if (_appId > 0)
            {
                await ExecuteSearchAsync(1).ConfigureAwait(true);
            }
        }

        protected override void OnThemeApplied()
        {
            if (ThemeService == null)
                return;

            ThemeColors colors = ThemeService.GetThemeColors(ThemeService.EffectiveTheme);
            if (lstResults != null)
            {
                lstResults.BackColor = colors.ListViewBackground;
                lstResults.ForeColor = colors.ListViewForeground;
                lstResults.BorderStyle = BorderStyle.FixedSingle;
                lstResults.Invalidate();
            }

            if (txtDownloadLog != null)
            {
                txtDownloadLog.BackColor = colors.ControlBackground;
                txtDownloadLog.ForeColor = colors.ControlForeground;
            }
        }

        private void LstResults_DrawColumnHeader(object sender, DrawListViewColumnHeaderEventArgs e)
        {
            ListViewColumnHelper.DrawThemedColumnHeader(e, ThemeService, null);
        }

        private void LstResults_DrawItem(object sender, DrawListViewItemEventArgs e)
        {
            e.DrawDefault = true;
        }

        private void LstResults_DrawSubItem(object sender, DrawListViewSubItemEventArgs e)
        {
            e.DrawDefault = true;
        }

        private void LstResults_Resize(object sender, EventArgs e)
        {
            ListViewColumnHelper.UpdateLastColumnWidth(lstResults);
        }

        private void LstResults_ItemChecked(object sender, ItemCheckedEventArgs e)
        {
            if (_suppressItemChecked)
                return;
            UpdateSelectionSummary();
        }

        private void UpdateSelectionSummary()
        {
            int count = lstResults != null ? lstResults.CheckedItems.Count : 0;
            lblSelectionCount.Text = count == 1 ? "1 selected" : (count + " selected");
            btnDownloadSelected.Enabled = !_isDownloading && count > 0 && _appId > 0;
        }

        private void TxtSearch_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                OnSearch_Click(sender, EventArgs.Empty);
            }
        }

        private void TxtDirectUrl_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                OnResolveUrl_Click(sender, EventArgs.Empty);
            }
        }

        private async void CmbSort_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (IsHandleCreated && !_isSearching && _preselectedWorkshopIds.Count == 0 && _appId > 0)
                await ExecuteSearchAsync(1).ConfigureAwait(true);
        }

        private async void OnSearch_Click(object sender, EventArgs e)
        {
            await ExecuteSearchAsync(1).ConfigureAwait(true);
        }

        private async void OnPrevPage_Click(object sender, EventArgs e)
        {
            if (_currentPage > 1)
                await ExecuteSearchAsync(_currentPage - 1).ConfigureAwait(true);
        }

        private async void OnNextPage_Click(object sender, EventArgs e)
        {
            if (_hasNextPage)
                await ExecuteSearchAsync(_currentPage + 1).ConfigureAwait(true);
        }

        private WorkshopSortOrder GetSelectedSortOrder()
        {
            switch (cmbSort != null ? cmbSort.SelectedIndex : 0)
            {
                case 1:
                    return WorkshopSortOrder.MostSubscribed;
                case 2:
                    return WorkshopSortOrder.MostRecent;
                default:
                    return WorkshopSortOrder.Trend;
            }
        }

        private async Task ExecuteSearchAsync(int page)
        {
            if (_appId == 0 || _searchService == null)
                return;

            CancelActiveSearch();
            _searchCts = CancellationTokenSource.CreateLinkedTokenSource(ServiceLocator.ApplicationLifetimeToken);
            CancellationToken token = _searchCts.Token;

            _isSearching = true;
            SetSearchBusy(true);
            lblDownloadStatus.Text = "Searching Steam Workshop...";

            try
            {
                string query = txtSearch.Text != null ? txtSearch.Text.Trim() : string.Empty;
                WorkshopSortOrder sort = GetSelectedSortOrder();

                WorkshopSearchPage result = await _searchService
                    .SearchAsync(_appId, query, sort, page, token)
                    .ConfigureAwait(true);

                if (IsDisposed || Disposing || token.IsCancellationRequested)
                    return;

                _currentPage = result != null ? Math.Max(1, result.Page) : page;
                _hasNextPage = result != null && result.HasNextPage;

                PopulateResults(result?.Items, checkAllByDefault: false, replaceExisting: true);

                int count = result?.Items?.Count ?? 0;
                lblPage.Text = result != null && result.TotalCount > 0
                    ? $"Page {_currentPage} ({result.TotalCount:N0})"
                    : $"Page {_currentPage}";
                if (count > 0)
                {
                    lblDownloadStatus.Text = $"Showing {count} Workshop item(s) for {_gameName}.";
                }
                else
                {
                    string emptyMessage = string.IsNullOrWhiteSpace(query)
                        ? $"No Workshop items were returned for {_gameName}. Check your connection or paste a Workshop / Collection URL above."
                        : $"No Workshop items matched \"{query}\". Try a different search or paste a Workshop / Collection URL above.";
                    lblDownloadStatus.Text = emptyMessage;
                    AppendLogLine(emptyMessage);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Program.LogService?.LogWarning("Workshop search failed: " + ex.Message);
                if (!IsDisposed && !Disposing)
                {
                    PopulateResults(null, checkAllByDefault: false, replaceExisting: true);
                    string errorText = "Search failed: " + ex.Message;
                    lblDownloadStatus.Text = errorText;
                    AppendLogLine(errorText);
                }
            }
            finally
            {
                _isSearching = false;
                if (!IsDisposed && !Disposing)
                    SetSearchBusy(false);
            }
        }

        private async Task LoadPreselectedModsForUpdateAsync()
        {
            if (_appId == 0 || _searchService == null || _preselectedWorkshopIds.Count == 0)
                return;

            CancelActiveSearch();
            _searchCts = CancellationTokenSource.CreateLinkedTokenSource(ServiceLocator.ApplicationLifetimeToken);
            CancellationToken token = _searchCts.Token;

            _isSearching = true;
            SetSearchBusy(true);
            lblDownloadStatus.Text = $"Loading {_preselectedWorkshopIds.Count} installed Workshop mod(s) for update...";

            try
            {
                List<WorkshopSearchItem> details = await _searchService
                    .GetPublishedFileDetailsAsync(_preselectedWorkshopIds, token)
                    .ConfigureAwait(true);

                if (IsDisposed || Disposing || token.IsCancellationRequested)
                    return;

                var byId = new Dictionary<string, WorkshopSearchItem>(StringComparer.Ordinal);
                if (details != null)
                {
                    foreach (var item in details)
                    {
                        if (item != null && !string.IsNullOrWhiteSpace(item.WorkshopId))
                            byId[item.WorkshopId] = item;
                    }
                }

                var itemsToShow = new List<WorkshopSearchItem>();
                foreach (string id in _preselectedWorkshopIds)
                {
                    if (byId.TryGetValue(id, out WorkshopSearchItem resolved))
                    {
                        itemsToShow.Add(resolved);
                    }
                    else
                    {
                        itemsToShow.Add(new WorkshopSearchItem
                        {
                            WorkshopId = id,
                            AppId = _appId,
                            Title = "Workshop Item " + id
                        });
                    }
                }

                PopulateResults(itemsToShow, checkAllByDefault: true, replaceExisting: true);
                lblPage.Text = "Update Queue";
                lblDownloadStatus.Text = $"Loaded {itemsToShow.Count} installed Workshop mod(s). Click 'Download Selected' to update.";
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Program.LogService?.LogWarning("Failed to load Workshop details for update: " + ex.Message);
                if (!IsDisposed && !Disposing)
                {
                    lblDownloadStatus.Text = "Could not fetch full metadata; you can still select and update.";
                    AppendLogLine("Warning: Could not fetch full Workshop metadata: " + ex.Message);
                }
            }
            finally
            {
                _isSearching = false;
                if (!IsDisposed && !Disposing)
                    SetSearchBusy(false);
            }
        }

        private async void OnResolveUrl_Click(object sender, EventArgs e)
        {
            if (_appId == 0 || _searchService == null)
                return;

            string raw = txtDirectUrl.Text != null ? txtDirectUrl.Text.Trim() : string.Empty;
            if (string.IsNullOrWhiteSpace(raw))
            {
                FormMessageBoxHelper.ShowIfAlive(
                    this,
                    "Paste a Steam Workshop item URL, Collection URL, or numeric Workshop ID.",
                    "Resolve Workshop URL",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }

            CancelActiveSearch();
            _searchCts = CancellationTokenSource.CreateLinkedTokenSource(ServiceLocator.ApplicationLifetimeToken);
            CancellationToken token = _searchCts.Token;

            _isSearching = true;
            SetSearchBusy(true);
            lblDownloadStatus.Text = "Resolving Workshop URL / Collection...";

            try
            {
                List<WorkshopSearchItem> resolved = await _searchService
                    .ResolveInputAsync(_appId, raw, token)
                    .ConfigureAwait(true);

                if (IsDisposed || Disposing || token.IsCancellationRequested)
                    return;

                if (resolved == null || resolved.Count == 0)
                {
                    const string notFoundMessage = "No valid Workshop item or collection ID found in that input.";
                    lblDownloadStatus.Text = notFoundMessage;
                    AppendLogLine(notFoundMessage + " (" + raw + ")");
                    FormMessageBoxHelper.ShowIfAlive(
                        this,
                        "Could not resolve a Workshop item or collection from:\n\n" + raw,
                        "Resolve Workshop URL",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                    return;
                }

                PopulateResults(resolved, checkAllByDefault: true, replaceExisting: false);
                txtDirectUrl.Text = string.Empty;
                lblDownloadStatus.Text = $"Added and selected {resolved.Count} Workshop item(s) from URL/ID.";
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Program.LogService?.LogWarning("Workshop URL resolve failed: " + ex.Message);
                if (!IsDisposed && !Disposing)
                {
                    string errorText = "Resolve failed: " + ex.Message;
                    lblDownloadStatus.Text = errorText;
                    AppendLogLine(errorText);
                    FormMessageBoxHelper.ShowIfAlive(
                        this,
                        "Could not resolve Workshop URL:\n\n" + ex.Message,
                        "Resolve Workshop URL",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                }
            }
            finally
            {
                _isSearching = false;
                if (!IsDisposed && !Disposing)
                    SetSearchBusy(false);
            }
        }

        private void PopulateResults(IEnumerable<WorkshopSearchItem> items, bool checkAllByDefault, bool replaceExisting)
        {
            _suppressItemChecked = true;
            lstResults.BeginUpdate();
            try
            {
                if (replaceExisting)
                {
                    lstResults.Items.Clear();
                    _displayedItems.Clear();
                    _displayedItemIds.Clear();
                }

                if (items != null)
                {
                    foreach (WorkshopSearchItem item in items)
                    {
                        if (item == null || string.IsNullOrWhiteSpace(item.WorkshopId))
                            continue;

                        if (_displayedItemIds.Contains(item.WorkshopId))
                        {
                            if (checkAllByDefault)
                            {
                                foreach (ListViewItem existingLvi in lstResults.Items)
                                {
                                    var existingItem = existingLvi.Tag as WorkshopSearchItem;
                                    if (existingItem != null && string.Equals(existingItem.WorkshopId, item.WorkshopId, StringComparison.Ordinal))
                                    {
                                        existingLvi.Checked = true;
                                        break;
                                    }
                                }
                            }
                            continue;
                        }

                        _displayedItems.Add(item);
                        _displayedItemIds.Add(item.WorkshopId);

                        string title = string.IsNullOrWhiteSpace(item.Title) ? ("Workshop Item " + item.WorkshopId) : item.Title.Trim();
                        string author = string.IsNullOrWhiteSpace(item.Author) ? "-" : item.Author.Trim();
                        string sizeText = item.FileSizeBytes > 0 ? FormatFileSize(item.FileSizeBytes) : "-";
                        string subsText = item.Subscriptions > 0 ? item.Subscriptions.ToString("N0", CultureInfo.InvariantCulture) : "-";
                        string typeText = item.IsCollection ? "Collection" : "Mod";

                        var lvi = new ListViewItem(new[] { title, item.WorkshopId, author, sizeText, subsText, typeText })
                        {
                            Tag = item,
                            Checked = checkAllByDefault,
                            ToolTipText = string.IsNullOrWhiteSpace(item.Description) ? title : (title + Environment.NewLine + item.Description)
                        };
                        lstResults.Items.Add(lvi);
                    }
                }
            }
            finally
            {
                lstResults.EndUpdate();
                _suppressItemChecked = false;
            }

            ListViewColumnHelper.UpdateLastColumnWidth(lstResults);
            UpdateSelectionSummary();
        }

        private void OnSelectAll_Click(object sender, EventArgs e)
        {
            _suppressItemChecked = true;
            foreach (ListViewItem item in lstResults.Items)
                item.Checked = true;
            _suppressItemChecked = false;
            UpdateSelectionSummary();
        }

        private void OnSelectNone_Click(object sender, EventArgs e)
        {
            _suppressItemChecked = true;
            foreach (ListViewItem item in lstResults.Items)
                item.Checked = false;
            _suppressItemChecked = false;
            UpdateSelectionSummary();
        }

        private void OnOpenWorkshopWeb_Click(object sender, EventArgs e)
        {
            if (_appId == 0)
                return;

            string url = string.Format(CultureInfo.InvariantCulture, ApplicationConstants.SteamCommunityWorkshopUrlFormat, _appId);
            if (lstResults.SelectedItems.Count > 0 && lstResults.SelectedItems[0].Tag is WorkshopSearchItem selected && !string.IsNullOrWhiteSpace(selected.WorkshopUrl))
                url = selected.WorkshopUrl;

            try
            {
                Process.Start(url);
            }
            catch (Exception ex)
            {
                Program.LogService?.LogWarning("Could not open Workshop page in browser: " + ex.Message);
            }
        }

        private async void OnDownloadSelected_Click(object sender, EventArgs e)
        {
            if (_isDownloading || _appId == 0 || _steamCmdService == null)
                return;

            var selectedItems = new List<WorkshopSearchItem>();
            foreach (ListViewItem lvi in lstResults.CheckedItems)
            {
                if (lvi.Tag is WorkshopSearchItem item && !string.IsNullOrWhiteSpace(item.WorkshopId))
                    selectedItems.Add(item);
            }

            if (selectedItems.Count == 0)
            {
                FormMessageBoxHelper.ShowIfAlive(
                    this,
                    "Check one or more Workshop items to download.",
                    "Download Workshop Mods",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }

            CancelActiveDownload();
            _downloadCts = CancellationTokenSource.CreateLinkedTokenSource(ServiceLocator.ApplicationLifetimeToken);
            CancellationToken token = _downloadCts.Token;

            _isDownloading = true;
            SetDownloadBusy(true);
            pbarDownload.Value = 0;
            txtDownloadLog.Clear();

            try
            {
                if (!_steamCmdService.IsSteamCmdInstalled())
                {
                    AppendLogLine("SteamCMD is not installed yet — downloading and initializing SteamCMD...");
                    lblDownloadStatus.Text = "Setting up SteamCMD...";
                    var setupProgress = new Progress<string>(msg =>
                    {
                        if (IsDisposed || Disposing || string.IsNullOrWhiteSpace(msg))
                            return;
                        lblDownloadStatus.Text = msg;
                        AppendLogLine(msg);
                    });

                    bool installed = await _steamCmdService
                        .EnsureSteamCmdInstalledAsync(setupProgress, token)
                        .ConfigureAwait(true);

                    if (IsDisposed || Disposing)
                        return;

                    if (!installed)
                    {
                        lblDownloadStatus.Text = "SteamCMD setup failed.";
                        FormMessageBoxHelper.ShowIfAlive(
                            this,
                            "SteamCMD could not be installed. Check the output log for details.",
                            "SteamCMD Setup",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Error);
                        return;
                    }
                }

                // Expand any checked collections into their child item IDs
                var workshopIds = new List<string>();
                var knownTitles = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (WorkshopSearchItem item in selectedItems)
                {
                    if (item.IsCollection && _searchService != null)
                    {
                        AppendLogLine($"Expanding collection '{item.Title}' ({item.WorkshopId})...");
                        List<string> children = await _searchService.GetCollectionChildIdsAsync(item.WorkshopId, token).ConfigureAwait(true);
                        if (children != null && children.Count > 0)
                        {
                            foreach (string childId in children)
                            {
                                if (!workshopIds.Contains(childId))
                                    workshopIds.Add(childId);
                            }
                            continue;
                        }
                    }

                    if (!workshopIds.Contains(item.WorkshopId))
                        workshopIds.Add(item.WorkshopId);
                    if (!string.IsNullOrWhiteSpace(item.Title))
                        knownTitles[item.WorkshopId] = item.Title.Trim();
                }

                if (workshopIds.Count == 0)
                {
                    lblDownloadStatus.Text = "No downloadable Workshop item IDs found.";
                    return;
                }

                var request = new WorkshopDownloadRequest
                {
                    AppId = _appId,
                    WorkshopIds = workshopIds,
                    LoginMode = SteamCmdLoginMode.Anonymous,
                    Username = string.Empty,
                    Password = string.Empty,
                    DestinationModsDirectory = WorkshopConstants.GetGameModsDirectory(_appId),
                    KnownTitles = knownTitles
                };

                var downloadProgress = new Progress<WorkshopDownloadProgress>(p =>
                {
                    if (IsDisposed || Disposing || p == null)
                        return;
                    if (!string.IsNullOrWhiteSpace(p.StatusMessage))
                        lblDownloadStatus.Text = p.StatusMessage;
                    if (p.Percent >= 0 && p.Percent <= 100)
                        pbarDownload.Value = p.Percent;
                    if (!string.IsNullOrWhiteSpace(p.LogLine))
                        AppendLogLine(p.LogLine);
                });

                AppendLogLine($"Starting SteamCMD Workshop download for AppID {_appId} ({workshopIds.Count} item(s), anonymous)...");

                WorkshopDownloadResult result = await _steamCmdService
                    .DownloadWorkshopItemsAsync(
                        request,
                        downloadProgress,
                        steamGuardCodeProvider: null,
                        cancellationToken: token)
                    .ConfigureAwait(true);

                if (IsDisposed || Disposing)
                    return;

                if (result != null && result.SucceededWorkshopIds != null && result.SucceededWorkshopIds.Count > 0)
                {
                    _modStateService?.RegisterDownloadedMods(
                        _appId,
                        result.SucceededWorkshopIds,
                        knownTitles,
                        enableNewMods: true);
                    ModsChanged = true;

                    if (_paradoxSyncService != null
                        && _paradoxSyncService.IsSupportedParadoxGame(_appId)
                        && _appDataService != null
                        && _appDataService.GetParadoxModAutoSyncEnabled())
                    {
                        ParadoxModSyncResult syncResult = _paradoxSyncService.SyncMods(_appId);
                        if (syncResult != null && syncResult.Succeeded)
                        {
                            AppendLogLine($"Paradox auto-sync updated {syncResult.SyncedModCount} enabled mod(s) at {syncResult.DlcLoadJsonPath}");
                        }
                    }
                }

                pbarDownload.Value = 100;

                if (result != null && result.Succeeded)
                {
                    int okCount = result.SucceededWorkshopIds != null ? result.SucceededWorkshopIds.Count : 0;
                    lblDownloadStatus.Text = $"Downloaded {okCount} Workshop mod(s) successfully.";
                    AppendLogLine($"Finished: {okCount} mod(s) installed.");
                }
                else
                {
                    int okCount = result?.SucceededWorkshopIds?.Count ?? 0;
                    int failCount = result?.FailedWorkshopIds?.Count ?? 0;
                    string summary = !string.IsNullOrWhiteSpace(result?.ErrorMessage)
                        ? result.ErrorMessage
                        : $"Completed with {okCount} succeeded and {failCount} failed.";
                    lblDownloadStatus.Text = summary;
                    AppendLogLine("Finished with issues: " + summary);
                    FormMessageBoxHelper.ShowIfAlive(
                        this,
                        summary + "\n\nCheck the output log below for details.",
                        "Workshop Download",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                }
            }
            catch (OperationCanceledException)
            {
                if (!IsDisposed && !Disposing)
                {
                    lblDownloadStatus.Text = "Workshop download cancelled.";
                    AppendLogLine("Download cancelled by user.");
                }
            }
            catch (Exception ex)
            {
                Program.LogService?.LogError("Workshop download error", ex);
                if (!IsDisposed && !Disposing)
                {
                    lblDownloadStatus.Text = "Download error: " + ex.Message;
                    AppendLogLine("ERROR: " + ex.Message);
                    FormMessageBoxHelper.ShowIfAlive(
                        this,
                        "Workshop download failed:\n\n" + ex.Message,
                        "Workshop Download",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error);
                }
            }
            finally
            {
                _isDownloading = false;
                if (!IsDisposed && !Disposing)
                    SetDownloadBusy(false);
            }
        }

        private void OnCancelDownload_Click(object sender, EventArgs e)
        {
            CancelActiveDownload();
            lblDownloadStatus.Text = "Cancelling download...";
        }

        private void OnClose_Click(object sender, EventArgs e)
        {
            Close();
        }

        private void SetSearchBusy(bool busy)
        {
            btnSearch.Enabled = !busy && !_isDownloading;
            btnResolveUrl.Enabled = !busy && !_isDownloading;
            btnPrevPage.Enabled = !busy && !_isDownloading && _currentPage > 1;
            btnNextPage.Enabled = !busy && !_isDownloading && _hasNextPage;
            cmbSort.Enabled = !busy && !_isDownloading;
        }

        private void SetDownloadBusy(bool busy)
        {
            btnCancelDownload.Enabled = busy;
            btnDownloadSelected.Enabled = !busy && lstResults.CheckedItems.Count > 0 && _appId > 0;
            btnSearch.Enabled = !busy && !_isSearching;
            btnResolveUrl.Enabled = !busy && !_isSearching;
            btnPrevPage.Enabled = !busy && !_isSearching && _currentPage > 1;
            btnNextPage.Enabled = !busy && !_isSearching && _hasNextPage;
            cmbSort.Enabled = !busy && !_isSearching;
            lstResults.Enabled = !busy;
            btnSelectAll.Enabled = !busy;
            btnSelectNone.Enabled = !busy;
        }

        private void AppendLogLine(string line)
        {
            if (txtDownloadLog == null || txtDownloadLog.IsDisposed || string.IsNullOrEmpty(line))
                return;

            if (txtDownloadLog.TextLength > 0)
                txtDownloadLog.AppendText(Environment.NewLine);
            txtDownloadLog.AppendText(line);
        }

        private static string FormatFileSize(long bytes)
        {
            if (bytes < 1024)
                return bytes + " B";
            double kb = bytes / 1024.0;
            if (kb < 1024)
                return kb.ToString("0.0", CultureInfo.InvariantCulture) + " KB";
            double mb = kb / 1024.0;
            if (mb < 1024)
                return mb.ToString("0.0", CultureInfo.InvariantCulture) + " MB";
            double gb = mb / 1024.0;
            return gb.ToString("0.00", CultureInfo.InvariantCulture) + " GB";
        }

        private void CancelActiveSearch()
        {
            if (_searchCts == null)
                return;
            try
            {
                _searchCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            _searchCts.Dispose();
            _searchCts = null;
        }

        private void CancelActiveDownload()
        {
            if (_downloadCts == null)
                return;
            try
            {
                _downloadCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            _downloadCts.Dispose();
            _downloadCts = null;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            CancelActiveSearch();
            CancelActiveDownload();

            if (_logFont != null)
            {
                _logFont.Dispose();
                _logFont = null;
            }

            base.OnFormClosed(e);
        }
    }
}
