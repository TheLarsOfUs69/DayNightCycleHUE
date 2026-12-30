using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace User.SimDaylightPlugin
{
    /// <summary>
    /// Grid of the glow colors. Columns: name, start color, connection, end color, gap, test, gap, boost. If there is not enough space, first the names
    /// get shorter, then the test buttons and gaps, at last the colors with their connection. The headings always stay readable. The night has a third color
    /// behind the other two, so that its test button is narrower; the bar with the number of its colors is always at the right edge.
    /// </summary>
    public sealed class GlowGrid : Grid
    {
        private const double MaxCaption = 150, Caption = 132, MinCaption = 112;
        private const double ColorField = 42, MinColorField = 20;
        private const double Connection = 20, MinConnection = 5;
        private const double ColorGap = 8, MinColorGap = 6;
        private const double TestButton = 90, MinTestButton = 40;
        private const double TestGap = 12, MinTestGap = 8;
        private const double Boost = 92, MinBoost = 86;
        private const double HeadingGap = 6;
        /// <summary>Bar with the number of colors of the night and the gap before it.</summary>
        private const double Steps = 52, MinSteps = 36, StepsGap = 6;
        /// <summary>The bias begins below the text of the switch above it.</summary>
        private const double BiasIndent = 46;
        private const double Colors = 2 * ColorField + Connection;

        public static readonly DependencyProperty HasThreeColorsProperty =
            DependencyProperty.Register("HasThreeColors", typeof(bool), typeof(GlowGrid), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsMeasure));

        /// <summary>The night has three colors instead of one.</summary>
        public bool HasThreeColors { get { return (bool)GetValue(HasThreeColorsProperty); } set { SetValue(HasThreeColorsProperty, value); } }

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

            SetWidths(this, name, field, connection, field, colorGap, test, testGap, boost);

            // The rest of the row of the night
            double more = HasThreeColors ? connection + field : 0, rest = test + testGap + boost - more;
            var steps = Math.Max(MinSteps, Math.Min(Steps, rest - StepsGap - MinTestButton));
            var nightTest = Math.Min(test, rest - StepsGap - steps);
            SetWidths(InternalChildren.OfType<Grid>().First(g => g.Name == "NightRest"), HasThreeColors ? connection : 0, HasThreeColors ? field : 0, colorGap, nightTest, rest - nightTest - steps, steps);
        }

        private static void SetWidths(Grid grid, params double[] widths)
        {
            for (var i = 0; i < widths.Length; i++)
            {
                if (grid.ColumnDefinitions[i].Width.Value != widths[i]) { grid.ColumnDefinitions[i].Width = new GridLength(widths[i]); }
            }
        }
    }

    /// <summary>For a color field that can stand for darkness instead of a color.</summary>
    public static class DarkField
    {
        public static readonly DependencyProperty IsDarkProperty = DependencyProperty.RegisterAttached("IsDark", typeof(bool), typeof(DarkField), new PropertyMetadata(false));

        public static bool GetIsDark(DependencyObject field) { return (bool)field.GetValue(IsDarkProperty); }
        public static void SetIsDark(DependencyObject field, bool value) { field.SetValue(IsDarkProperty, value); }
    }
}
