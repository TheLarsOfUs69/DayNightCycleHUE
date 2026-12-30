using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace User.SimDaylightPlugin
{
    /// <summary>
    /// Grid of the glow colors. Columns: name, start color, connection, end color, gap, test, gap, boost. If there is not enough space, first the names
    /// get shorter, then the test buttons and gaps, at last the colors with their connection. The headings always stay readable.
    /// </summary>
    public sealed class GlowGrid : Grid
    {
        private const double MaxCaption = 150, Caption = 128, MinCaption = 112;
        private const double ColorField = 42, MinColorField = 20;
        private const double Connection = 20, MinConnection = 5;
        private const double ColorGap = 8, MinColorGap = 6;
        private const double TestButton = 90, MinTestButton = 40;
        private const double TestGap = 12, MinTestGap = 8;
        private const double Boost = 92, MinBoost = 86;
        private const double HeadingGap = 6;
        /// <summary>The bias begins below the text of the switch above it.</summary>
        private const double BiasIndent = 46;
        private const double Colors = 2 * ColorField + Connection;

        /// <summary>Width from which nothing has to get smaller.</summary>
        public const double FullWidth = Caption + Colors + ColorGap + TestButton + TestGap + Boost;

        protected override Size MeasureOverride(Size available)
        {
            if (!double.IsInfinity(available.Width)) { Fit(Math.Floor(available.Width)); }
            return base.MeasureOverride(available);
        }

        private void Fit(double width)
        {
            // The heading of the boost with its info symbol decides on the width of its column.
            var endless = new Size(double.PositiveInfinity, double.PositiveInfinity);
            var boostHeading = InternalChildren.OfType<HintText>().First(t => GetRow(t) == 0 && GetColumn(t) == 7);
            boostHeading.Measure(endless);
            var needed = Math.Ceiling(boostHeading.DesiredSize.Width);
            var fullWidth = FullWidth + Math.Max(0, needed - Boost);
            var missing = Math.Max(0, fullWidth - width);
            Func<double, double, double> shrink = (full, min) =>
            {
                var less = Math.Min(missing, full - min);
                missing -= less;
                return full - less;
            };
            var name = shrink(Math.Max(Caption, Math.Min(MaxCaption, Caption + width - fullWidth)), MinCaption);
            var test = shrink(TestButton, MinTestButton);
            var colorGap = shrink(ColorGap, MinColorGap);
            var testGap = shrink(TestGap, MinTestGap);
            var boost = shrink(Math.Max(Boost, needed), Math.Max(MinBoost, needed));

            // Start of the end color, so that its heading does not touch the one of the start color
            var start = InternalChildren.OfType<TextBlock>().First(t => GetRow(t) == 0 && GetColumn(t) == 1);
            start.Measure(endless);
            var step = Math.Max(MinColorField + MinConnection, Math.Ceiling(start.DesiredSize.Width) + HeadingGap);
            var colors = shrink(Colors, step + MinColorField);
            var connection = Math.Max(MinConnection, Math.Round(Connection * colors / Colors));
            if ((colors + connection) / 2 < step) { connection = 2 * step - colors; }
            // Both fields have the same width in whole pixels.
            if ((colors - connection) % 2 != 0) { connection++; }
            var field = (colors - connection) / 2;

            // The name of the bias is moved to the left rather than shortened.
            foreach (var bias in InternalChildren.OfType<HintText>().Where(t => GetRow(t) > 0 && GetColumn(t) == 0))
            {
                bias.Measure(endless);
                var margin = bias.Margin;
                var left = Math.Max(0, Math.Min(BiasIndent, Math.Floor(name - (bias.DesiredSize.Width - margin.Left))));
                if (margin.Left != left) { bias.Margin = new Thickness(left, margin.Top, margin.Right, margin.Bottom); }
            }

            var widths = new[] { name, field, connection, field, colorGap, test, testGap, boost };
            for (var i = 0; i < widths.Length; i++)
            {
                if (ColumnDefinitions[i].Width.Value != widths[i]) { ColumnDefinitions[i].Width = new GridLength(widths[i]); }
            }
        }
    }
}
