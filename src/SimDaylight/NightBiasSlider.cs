using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace User.SimDaylightPlugin
{
    /// <summary>
    /// Bar of the whole night with a line for each of the two changes between its three colors. Every line is moved on its own and stops before the other one.
    /// The style is in the theme.
    /// </summary>
    public sealed class NightBiasSlider : Control
    {
        private const int LargeChange = 5;

        public static readonly DependencyProperty FirstProperty = Value("First", 33);
        public static readonly DependencyProperty SecondProperty = Value("Second", 67);
        public static readonly DependencyProperty BarBrushProperty = DependencyProperty.Register("BarBrush", typeof(Brush), typeof(NightBiasSlider));

        /// <summary>Middle of the change in percent of the night.</summary>
        public int First { get { return (int)GetValue(FirstProperty); } set { SetValue(FirstProperty, value); } }
        public int Second { get { return (int)GetValue(SecondProperty); } set { SetValue(SecondProperty, value); } }
        public Brush BarBrush { get { return (Brush)GetValue(BarBrushProperty); } set { SetValue(BarBrushProperty, value); } }

        internal Thumb FirstLine { get; private set; }
        internal Thumb SecondLine { get; private set; }

        private static DependencyProperty Value(string name, int value)
        {
            return DependencyProperty.Register(name, typeof(int), typeof(NightBiasSlider),
                new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, e) => ((NightBiasSlider)d).Place()));
        }

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            FirstLine = (Thumb)GetTemplateChild("FirstLine");
            SecondLine = (Thumb)GetTemplateChild("SecondLine");
            foreach (var line in new[] { FirstLine, SecondLine })
            {
                var isSecond = ReferenceEquals(line, SecondLine);
                line.DragDelta += (s, e) => Move(isSecond, (int)Math.Round((Center(isSecond) + e.HorizontalChange) / ActualWidth * 100));
                line.PreviewMouseLeftButtonDown += (s, e) => line.Focus();
                line.KeyDown += (s, e) =>
                {
                    var step = e.Key == Key.Left || e.Key == Key.Down ? -1 : e.Key == Key.Right || e.Key == Key.Up ? 1 : 0;
                    if (step == 0) { return; }
                    Move(isSecond, (isSecond ? Second : First) + step);
                    e.Handled = true;
                };
            }
            Place();
        }

        /// <summary>Moves one line as far as the other one and the edge allow.</summary>
        internal void Move(bool second, int value)
        {
            const int edge = PluginSettings.MinNightBias, gap = PluginSettings.MinNightGap;
            if (second) { SetCurrentValue(SecondProperty, Math.Max(First + gap, Math.Min(100 - edge, value))); }
            else { SetCurrentValue(FirstProperty, Math.Max(edge, Math.Min(Second - gap, value))); }
        }

        /// <summary>A click on the bar moves the nearest line a little, as with the other sliders.</summary>
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            var x = e.GetPosition(this).X;
            var second = Math.Abs(x - Center(true)) < Math.Abs(x - Center(false));
            Move(second, (second ? Second : First) + (x > Center(second) ? LargeChange : -LargeChange));
            e.Handled = true;
        }

        protected override void OnRenderSizeChanged(SizeChangedInfo info)
        {
            base.OnRenderSizeChanged(info);
            Place();
        }

        private double Center(bool second)
        {
            return ActualWidth * (second ? Second : First) / 100;
        }

        private void Place()
        {
            if (FirstLine == null) { return; }
            FirstLine.Margin = new Thickness(Center(false) - FirstLine.Width / 2, 0, 0, 0);
            SecondLine.Margin = new Thickness(Center(true) - SecondLine.Width / 2, 0, 0, 0);
        }

        /// <summary>Course of the colors over the night; dark parts are transparent.</summary>
        internal static Brush NightBrush(PluginSettings settings)
        {
            var shape = new NightGlow.Shape(settings.NightGlowBiasStart, settings.NightGlowBiasEnd);
            Color start = Parse(settings.NightGlowStartColor), middle = Parse(settings.NightGlowMiddleColor), end = Parse(settings.NightGlowEndColor);
            var stops = new GradientStopCollection();
            if (!settings.NightGlowGradient) { stops.Add(new GradientStop(middle, 0)); }
            else
            {
                AddChange(stops, start, settings.NightGlowStartOff, middle, settings.NightGlowMiddleOff, shape.FirstStart, shape.FirstEnd);
                AddChange(stops, middle, settings.NightGlowMiddleOff, end, settings.NightGlowEndOff, shape.SecondStart, shape.SecondEnd);
            }
            return Frozen(stops);
        }

        /// <summary>The three colors with equal shares.</summary>
        internal static Brush StepBrush(PluginSettings settings)
        {
            return Frozen(new GradientStopCollection
            {
                new GradientStop(Parse(settings.NightGlowStartColor), 0), new GradientStop(Parse(settings.NightGlowMiddleColor), 0.5), new GradientStop(Parse(settings.NightGlowEndColor), 1)
            });
        }

        /// <summary>Strip between two color fields.</summary>
        internal static Brush ChangeBrush(string from, bool isFromOff, string to, bool isToOff)
        {
            var stops = new GradientStopCollection();
            AddChange(stops, Parse(from), isFromOff, Parse(to), isToOff, 0, 1);
            return Frozen(stops);
        }

        private static void AddChange(GradientStopCollection stops, Color from, bool isFromOff, Color to, bool isToOff, double start, double end)
        {
            // It goes off in its last color and on in the next one.
            stops.Add(new GradientStop(isFromOff ? Clear(to) : from, start));
            stops.Add(new GradientStop(isToOff ? Clear(from) : to, end));
            if (isFromOff && isToOff) { stops[stops.Count - 2].Color = stops[stops.Count - 1].Color = Colors.Transparent; }
        }

        private static Color Clear(Color color)
        {
            return Color.FromArgb(0, color.R, color.G, color.B);
        }

        private static Color Parse(string color)
        {
            return (Color)ColorConverter.ConvertFromString(color);
        }

        private static Brush Frozen(GradientStopCollection stops)
        {
            var brush = new LinearGradientBrush(stops, 0);
            brush.Freeze();
            return brush;
        }
    }
}
