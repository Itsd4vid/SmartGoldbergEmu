using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using SmartGoldbergEmu.Models;

namespace SmartGoldbergEmu.Helpers
{
    // Hides native TabControl headers and drives selection from a themed button strip.
    internal sealed class ThemedTabSelector : IDisposable
    {
        internal const string HeaderHiddenTag = "TabHeaderHidden";
        internal const string SelectorButtonTag = "TabSelectorButton";
        internal const string SelectorButtonSelectedTag = "TabSelectorButtonSelected";

        private const float MaxFontSize = 8f;
        private const float MinFontSize = 7.5f;
        private const int ButtonHeight = 26;
        private const int ButtonGap = 2;
        private const int HorizontalTextPadding = 14;

        private readonly Form _host;
        private readonly TabControl _tabControl;
        private readonly Panel _strip;
        private readonly List<Button> _buttons = new List<Button>();
        private ThemeColors _colors;
        private int _reservedStripHeight;
        private bool _syncing;
        private bool _layingOut;
        private bool _disposed;

        public event EventHandler StripHeightChanged;

        public int StripHeight
        {
            get { return _strip != null && !_strip.IsDisposed ? _strip.Height : 0; }
        }

        private ThemedTabSelector(Form host, TabControl tabControl)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _tabControl = tabControl ?? throw new ArgumentNullException(nameof(tabControl));
            _strip = new Panel
            {
                Name = "pnlTabSelector",
                Margin = Padding.Empty,
                Padding = new Padding(2, 2, 2, 2),
                TabStop = false
            };
        }

        public static ThemedTabSelector Attach(Form host, TabControl tabControl)
        {
            if (host == null)
                throw new ArgumentNullException(nameof(host));
            if (tabControl == null)
                throw new ArgumentNullException(nameof(tabControl));
            if (tabControl.Parent != host)
                throw new InvalidOperationException("TabControl must be a direct child of the host form.");

            var selector = new ThemedTabSelector(host, tabControl);
            selector.Initialize();
            return selector;
        }

        public static bool IsHeaderHidden(TabControl tabControl)
        {
            return tabControl != null && tabControl.Tag != null
                && string.Equals(tabControl.Tag.ToString(), HeaderHiddenTag, StringComparison.Ordinal);
        }

        public static bool IsSelectorButton(Button button)
        {
            if (button == null || button.Tag == null)
                return false;
            string tag = button.Tag.ToString();
            return string.Equals(tag, SelectorButtonTag, StringComparison.Ordinal)
                || string.Equals(tag, SelectorButtonSelectedTag, StringComparison.Ordinal);
        }

        public static bool IsSelectorButtonSelected(Button button)
        {
            return button != null && button.Tag != null
                && string.Equals(button.Tag.ToString(), SelectorButtonSelectedTag, StringComparison.Ordinal);
        }

        public void ApplyColors(ThemeColors colors)
        {
            if (_disposed || colors == null || _strip.IsDisposed)
                return;

            _colors = colors;
            _strip.BackColor = colors.ControlBackground;
            for (int i = 0; i < _buttons.Count; i++)
                ApplyButtonColors(_buttons[i], colors);
        }

        private void Initialize()
        {
            HideNativeHeaders();

            _strip.Location = new Point(_tabControl.Left, _tabControl.Top);
            _strip.Width = _tabControl.Width;
            _strip.Height = _strip.Padding.Vertical + ButtonHeight;
            _strip.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

            BuildButtons();
            LayoutButtons();

            _host.Controls.Add(_strip);
            int tabChildIndex = _host.Controls.GetChildIndex(_tabControl);
            _host.Controls.SetChildIndex(_strip, tabChildIndex);

            ApplyStripHeightToTabControl(_strip.Height);

            _tabControl.SelectedIndexChanged += TabControl_SelectedIndexChanged;
            _tabControl.ControlAdded += TabControl_PagesChanged;
            _tabControl.ControlRemoved += TabControl_PagesChanged;
            _strip.SizeChanged += Strip_SizeChanged;
            _strip.Layout += Strip_Layout;

            SyncSelectionFromTabControl();
        }

        private void HideNativeHeaders()
        {
            _tabControl.Appearance = TabAppearance.FlatButtons;
            _tabControl.ItemSize = new Size(0, 1);
            _tabControl.SizeMode = TabSizeMode.Fixed;
            _tabControl.Multiline = true;
            _tabControl.Tag = HeaderHiddenTag;
        }

        private void BuildButtons()
        {
            for (int i = 0; i < _buttons.Count; i++)
            {
                Button old = _buttons[i];
                old.Click -= SelectorButton_Click;
                _strip.Controls.Remove(old);
                old.Dispose();
            }
            _buttons.Clear();

            FontFamily family = (_tabControl.Font ?? Control.DefaultFont).FontFamily;
            for (int i = 0; i < _tabControl.TabPages.Count; i++)
            {
                TabPage page = _tabControl.TabPages[i];
                var button = new Button
                {
                    Name = "btnTabSelector" + i,
                    Text = page.Text,
                    AutoSize = false,
                    FlatStyle = FlatStyle.Flat,
                    UseVisualStyleBackColor = false,
                    Font = new Font(family, MaxFontSize, FontStyle.Regular),
                    TextAlign = ContentAlignment.MiddleCenter,
                    Margin = Padding.Empty,
                    Padding = Padding.Empty,
                    Tag = SelectorButtonTag,
                    TabStop = true,
                    Cursor = Cursors.Hand,
                    Height = ButtonHeight
                };
                button.FlatAppearance.BorderSize = 1;
                button.Click += SelectorButton_Click;
                _buttons.Add(button);
                _strip.Controls.Add(button);
            }
        }

        private void SelectorButton_Click(object sender, EventArgs e)
        {
            var button = sender as Button;
            if (button == null || _syncing)
                return;

            int index = _buttons.IndexOf(button);
            if (index < 0 || index >= _tabControl.TabCount)
                return;

            if (_tabControl.SelectedIndex != index)
                _tabControl.SelectedIndex = index;
            else
                SyncSelectionFromTabControl();
        }

        private void TabControl_SelectedIndexChanged(object sender, EventArgs e)
        {
            SyncSelectionFromTabControl();
        }

        private void TabControl_PagesChanged(object sender, ControlEventArgs e)
        {
            if (_disposed || !(e.Control is TabPage))
                return;

            BuildButtons();
            LayoutButtons();
            SyncSelectionFromTabControl();
        }

        private void Strip_Layout(object sender, LayoutEventArgs e)
        {
            LayoutButtons();
        }

        private void Strip_SizeChanged(object sender, EventArgs e)
        {
            LayoutButtons();
        }

        private void LayoutButtons()
        {
            if (_disposed || _layingOut || _strip.IsDisposed || _buttons.Count == 0)
                return;

            _layingOut = true;
            try
            {
                int availableWidth = Math.Max(1, _strip.ClientSize.Width - _strip.Padding.Horizontal);
                if (availableWidth <= 1 && _strip.Width > 0)
                    availableWidth = Math.Max(1, _strip.Width - _strip.Padding.Horizontal);

                FontFamily family = _buttons[0].Font.FontFamily;
                int gapTotal = ButtonGap * Math.Max(0, _buttons.Count - 1);
                int singleRowContentWidth = Math.Max(1, availableWidth - gapTotal);

                float chosenFontSize = MaxFontSize;
                int[] singleRowWidths = null;
                bool fitsSingleRow = false;

                for (float fontSize = MaxFontSize; fontSize >= MinFontSize - 0.01f; fontSize -= 0.5f)
                {
                    float candidateSize = Math.Max(MinFontSize, fontSize);
                    int[] measured = MeasureButtonWidths(family, candidateSize);
                    int total = 0;
                    for (int i = 0; i < measured.Length; i++)
                        total += measured[i];

                    if (total <= singleRowContentWidth)
                    {
                        chosenFontSize = candidateSize;
                        singleRowWidths = measured;
                        DistributeExtraWidth(singleRowWidths, singleRowContentWidth - total);
                        fitsSingleRow = true;
                        break;
                    }
                }

                List<int[]> rows;
                int[] rowCounts;
                if (fitsSingleRow)
                {
                    rows = new List<int[]>(1) { singleRowWidths };
                    rowCounts = new[] { _buttons.Count };
                }
                else
                {
                    chosenFontSize = MaxFontSize;
                    int[] naturalWidths = MeasureButtonWidths(family, chosenFontSize);
                    rows = ComputeRowPartition(naturalWidths, availableWidth, ButtonGap, out rowCounts);
                }

                ApplyFontToButtons(family, chosenFontSize);

                int buttonIndex = 0;
                int y = _strip.Padding.Top;
                for (int r = 0; r < rows.Count; r++)
                {
                    int[] widths = rows[r];
                    int x = _strip.Padding.Left;
                    for (int c = 0; c < widths.Length; c++)
                    {
                        _buttons[buttonIndex].SetBounds(x, y, Math.Max(1, widths[c]), ButtonHeight);
                        x += widths[c] + ButtonGap;
                        buttonIndex++;
                    }
                    y += ButtonHeight + ButtonGap;
                }

                int rowCount = Math.Max(1, rows.Count);
                int stripHeight = CalculateStripHeight(rowCount, _strip.Padding.Vertical);
                if (_strip.Height != stripHeight)
                    _strip.Height = stripHeight;

                ApplyStripHeightToTabControl(_strip.Height);
            }
            finally
            {
                _layingOut = false;
            }
        }

        private int[] MeasureButtonWidths(FontFamily family, float fontSize)
        {
            var widths = new int[_buttons.Count];
            using (var measureFont = new Font(family, fontSize, FontStyle.Regular))
            {
                for (int i = 0; i < _buttons.Count; i++)
                {
                    Size textSize = TextRenderer.MeasureText(
                        _buttons[i].Text,
                        measureFont,
                        new Size(int.MaxValue, ButtonHeight),
                        TextFormatFlags.SingleLine);
                    widths[i] = textSize.Width + HorizontalTextPadding;
                }
            }
            return widths;
        }

        internal static int CalculateStripHeight(int rowCount, int verticalPadding)
        {
            int effectiveRows = Math.Max(1, rowCount);
            return Math.Max(0, verticalPadding)
                + (effectiveRows * ButtonHeight)
                + (Math.Max(0, effectiveRows - 1) * ButtonGap);
        }

        internal static List<int[]> ComputeRowPartition(
            int[] naturalWidths,
            int availableWidth,
            int buttonGap,
            out int[] rowCounts)
        {
            if (naturalWidths == null || naturalWidths.Length == 0)
            {
                rowCounts = Array.Empty<int>();
                return new List<int[]>();
            }

            int n = naturalWidths.Length;
            int safeAvailable = Math.Max(1, availableWidth);
            int safeGap = Math.Max(0, buttonGap);

            // Find the fewest rows (1..n) where every row fits without clipping.
            int[][] chosenSlices = null;
            for (int targetRows = 1; targetRows <= n; targetRows++)
            {
                int[][] evenSlices = BuildBalancedSlices(naturalWidths, targetRows);
                if (AllRowsFit(evenSlices, safeAvailable, safeGap))
                {
                    chosenSlices = evenSlices;
                    break;
                }

                int[][] greedySlices = BuildGreedySlices(naturalWidths, safeAvailable, safeGap);
                if (greedySlices.Length <= targetRows && AllRowsFit(greedySlices, safeAvailable, safeGap))
                {
                    chosenSlices = greedySlices;
                    break;
                }
            }

            // Fallback when an individual button label is wider than availableWidth: one button per row.
            if (chosenSlices == null)
                chosenSlices = BuildBalancedSlices(naturalWidths, n);

            var rows = new List<int[]>(chosenSlices.Length);
            rowCounts = new int[chosenSlices.Length];
            for (int r = 0; r < chosenSlices.Length; r++)
            {
                int[] rowWidths = chosenSlices[r];
                rowCounts[r] = rowWidths.Length;
                int rowGapTotal = safeGap * Math.Max(0, rowWidths.Length - 1);
                int rowContentWidth = Math.Max(1, safeAvailable - rowGapTotal);

                int rowSum = 0;
                for (int c = 0; c < rowWidths.Length; c++)
                    rowSum += rowWidths[c];

                if (rowSum < rowContentWidth)
                    DistributeExtraWidth(rowWidths, rowContentWidth - rowSum);
                else if (rowSum > rowContentWidth)
                    ShrinkWidthsToFit(rowWidths, rowSum, rowContentWidth);

                rows.Add(rowWidths);
            }

            return rows;
        }

        private static bool AllRowsFit(int[][] slices, int availableWidth, int buttonGap)
        {
            for (int r = 0; r < slices.Length; r++)
            {
                int[] row = slices[r];
                int total = buttonGap * Math.Max(0, row.Length - 1);
                for (int c = 0; c < row.Length; c++)
                    total += row[c];
                if (total > availableWidth)
                    return false;
            }
            return true;
        }

        private static int[][] BuildBalancedSlices(int[] naturalWidths, int rowCount)
        {
            int n = naturalWidths.Length;
            int effectiveRows = Math.Max(1, Math.Min(rowCount, n));
            var slices = new int[effectiveRows][];
            int baseSize = n / effectiveRows;
            int remainder = n % effectiveRows;
            int offset = 0;

            for (int r = 0; r < effectiveRows; r++)
            {
                int count = baseSize + (r < remainder ? 1 : 0);
                var slice = new int[count];
                Array.Copy(naturalWidths, offset, slice, 0, count);
                slices[r] = slice;
                offset += count;
            }

            return slices;
        }

        private static int[][] BuildGreedySlices(int[] naturalWidths, int availableWidth, int buttonGap)
        {
            var slices = new List<int[]>();
            var current = new List<int>();
            int currentWidth = 0;

            for (int i = 0; i < naturalWidths.Length; i++)
            {
                int nextWidth = naturalWidths[i];
                int needed = current.Count == 0 ? nextWidth : (currentWidth + buttonGap + nextWidth);
                if (current.Count > 0 && needed > availableWidth)
                {
                    slices.Add(current.ToArray());
                    current.Clear();
                    current.Add(nextWidth);
                    currentWidth = nextWidth;
                }
                else
                {
                    current.Add(nextWidth);
                    currentWidth = needed;
                }
            }

            if (current.Count > 0)
                slices.Add(current.ToArray());

            return slices.ToArray();
        }

        private void ApplyFontToButtons(FontFamily family, float fontSize)
        {
            for (int i = 0; i < _buttons.Count; i++)
            {
                Font old = _buttons[i].Font;
                _buttons[i].Font = new Font(family, fontSize, FontStyle.Regular);
                if (old != null && !old.IsSystemFont)
                    old.Dispose();
            }
        }

        private static void DistributeExtraWidth(int[] widths, int extra)
        {
            if (extra <= 0 || widths.Length == 0)
                return;

            int baseAdd = extra / widths.Length;
            int remain = extra % widths.Length;
            for (int i = 0; i < widths.Length; i++)
            {
                widths[i] += baseAdd;
                if (i < remain)
                    widths[i]++;
            }
        }

        private static void ShrinkWidthsToFit(int[] widths, int total, int contentWidth)
        {
            if (total <= contentWidth || widths.Length == 0)
                return;

            // Proportional shrink so every button stays on one line when text is still wide at MinFontSize.
            for (int i = 0; i < widths.Length; i++)
            {
                widths[i] = Math.Max(1, (int)Math.Floor(widths[i] * (double)contentWidth / total));
            }

            int sum = 0;
            for (int i = 0; i < widths.Length; i++)
                sum += widths[i];
            int fix = contentWidth - sum;
            for (int i = 0; fix != 0 && i < widths.Length; i++)
            {
                if (fix > 0)
                {
                    widths[i]++;
                    fix--;
                }
                else if (widths[i] > 1)
                {
                    widths[i]--;
                    fix++;
                }
            }
        }

        private void ApplyStripHeightToTabControl(int stripHeight)
        {
            int delta = stripHeight - _reservedStripHeight;
            if (delta == 0)
                return;

            _tabControl.Top += delta;
            _tabControl.Height = Math.Max(1, _tabControl.Height - delta);
            _reservedStripHeight = stripHeight;

            EventHandler handler = StripHeightChanged;
            if (handler != null)
                handler(this, EventArgs.Empty);
        }

        private void SyncSelectionFromTabControl()
        {
            if (_disposed || _syncing)
                return;

            _syncing = true;
            try
            {
                int selected = _tabControl.SelectedIndex;
                for (int i = 0; i < _buttons.Count; i++)
                {
                    bool isSelected = i == selected;
                    _buttons[i].Tag = isSelected ? SelectorButtonSelectedTag : SelectorButtonTag;
                    if (_colors != null)
                        ApplyButtonColors(_buttons[i], _colors);
                    else
                        _buttons[i].Invalidate();
                }
            }
            finally
            {
                _syncing = false;
            }
        }

        private static void ApplyButtonColors(Button button, ThemeColors colors)
        {
            if (button == null || button.IsDisposed)
                return;

            bool selected = IsSelectorButtonSelected(button);
            if (selected)
            {
                button.BackColor = colors.Highlight;
                button.ForeColor = colors.HighlightText;
                button.FlatAppearance.BorderColor = colors.Highlight;
                button.FlatAppearance.MouseOverBackColor = colors.Highlight;
                button.FlatAppearance.MouseDownBackColor = colors.Highlight;
            }
            else
            {
                button.BackColor = colors.ControlBackground;
                button.ForeColor = colors.ControlForeground;
                button.FlatAppearance.BorderColor = colors.Border;
                button.FlatAppearance.MouseOverBackColor = colors.Background;
                button.FlatAppearance.MouseDownBackColor = colors.Background;
            }
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 1;
            button.UseVisualStyleBackColor = false;
            button.TextAlign = ContentAlignment.MiddleCenter;
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;

            _tabControl.SelectedIndexChanged -= TabControl_SelectedIndexChanged;
            _tabControl.ControlAdded -= TabControl_PagesChanged;
            _tabControl.ControlRemoved -= TabControl_PagesChanged;
            _strip.Layout -= Strip_Layout;
            _strip.SizeChanged -= Strip_SizeChanged;

            for (int i = 0; i < _buttons.Count; i++)
            {
                _buttons[i].Click -= SelectorButton_Click;
                _buttons[i].Dispose();
            }
            _buttons.Clear();

            if (!_strip.IsDisposed)
            {
                _host.Controls.Remove(_strip);
                _strip.Dispose();
            }
        }
    }
}
