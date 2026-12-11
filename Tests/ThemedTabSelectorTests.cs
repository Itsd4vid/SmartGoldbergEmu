using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using SmartGoldbergEmu.Helpers;
using Xunit;

namespace SmartGoldbergEmu.Tests
{
    public sealed class ThemedTabSelectorTests
    {
        [Fact]
        public void ComputeRowPartition_SixShortTabs_FitsOnSingleRowWithZeroClipping()
        {
            string[] labels =
            {
                "General",
                "Mods",
                "Server",
                "Overlay",
                "Storage",
                "Launch"
            };

            int[] natural = MeasureLabels(labels, 8f);
            int[] rowCounts;
            List<int[]> rows = ThemedTabSelector.ComputeRowPartition(natural, 596, 2, out rowCounts);

            Assert.Single(rows);
            Assert.Equal(new[] { 6 }, rowCounts);
            AssertEveryButtonFitsNaturalWidth(natural, rows, 596, 2);
            Assert.Equal(30, ThemedTabSelector.CalculateStripHeight(rows.Count, 4));
        }

        [Fact]
        public void ComputeRowPartition_EightSettingsTabs_WrapsIntoTwoBalancedRowsWithoutClipping()
        {
            string[] labels =
            {
                "User Account",
                "Save Management",
                "Overlay",
                "Notifications",
                "Metrics",
                "Emulator",
                "Workshop",
                "Network && Hub"
            };

            int[] natural = MeasureLabels(labels, 8f);
            int[] rowCounts;
            List<int[]> rows = ThemedTabSelector.ComputeRowPartition(natural, 596, 2, out rowCounts);

            Assert.Equal(2, rows.Count);
            Assert.Equal(new[] { 4, 4 }, rowCounts);
            AssertEveryButtonFitsNaturalWidth(natural, rows, 596, 2);
            Assert.Equal(58, ThemedTabSelector.CalculateStripHeight(rows.Count, 4));
        }

        [Fact]
        public void ComputeRowPartition_SkewedTabWidths_FallsBackToGreedyPackingWithoutClipping()
        {
            int[] natural = { 120, 120, 120, 260, 90, 90 };
            int[] rowCounts;
            List<int[]> rows = ThemedTabSelector.ComputeRowPartition(natural, 500, 2, out rowCounts);

            Assert.Equal(2, rows.Count);
            Assert.Equal(new[] { 3, 3 }, rowCounts);
            AssertEveryButtonFitsNaturalWidth(natural, rows, 500, 2);
        }

        private static int[] MeasureLabels(string[] labels, float fontSize)
        {
            var widths = new int[labels.Length];
            using (var font = new Font(SystemFonts.DefaultFont.FontFamily, fontSize, FontStyle.Regular))
            {
                for (int i = 0; i < labels.Length; i++)
                {
                    Size measured = TextRenderer.MeasureText(
                        labels[i],
                        font,
                        new Size(int.MaxValue, 26),
                        TextFormatFlags.SingleLine);
                    widths[i] = measured.Width + 14;
                }
            }
            return widths;
        }

        private static void AssertEveryButtonFitsNaturalWidth(
            int[] natural,
            List<int[]> rows,
            int availableWidth,
            int buttonGap)
        {
            int idx = 0;
            for (int r = 0; r < rows.Count; r++)
            {
                int[] row = rows[r];
                int rowTotal = buttonGap * (row.Length - 1);
                for (int c = 0; c < row.Length; c++)
                {
                    Assert.True(
                        row[c] >= natural[idx],
                        $"Button {idx} width {row[c]} is smaller than natural width {natural[idx]}.");
                    rowTotal += row[c];
                    idx++;
                }

                Assert.Equal(availableWidth, rowTotal);
            }

            Assert.Equal(natural.Length, idx);
        }
    }
}
