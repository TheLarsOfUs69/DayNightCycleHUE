using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace User.SimDaylightPlugin
{
    /// <summary>Common part of the chart and its marker: data, geometry and redrawing after changes.</summary>
    public abstract class DayLayer : FrameworkElement
    {
        /// <summary>Space above for the glow and below for the hours.</summary>
        protected const double TopSpace = 26;
        private const double BottomSpace = 22;
        /// <summary>Space above the curve at 100 %.</summary>
        private const double Headroom = 8;

        public static readonly DependencyProperty ScheduleProperty = Register("Schedule", typeof(SimSchedule), null, OnSourceChanged);
        public static readonly DependencyProperty SettingsProperty = Register("Settings", typeof(PluginSettings), null, OnSourceChanged);
        public static readonly DependencyProperty TextBrushProperty = Register("TextBrush", typeof(Brush), Brushes.White, null);
        public static readonly DependencyProperty AccentProperty = Register("Accent", typeof(Brush), Brushes.Gray, null);

        public SimSchedule Schedule { get { return (SimSchedule)GetValue(ScheduleProperty); } set { SetValue(ScheduleProperty, value); } }
        public PluginSettings Settings { get { return (PluginSettings)GetValue(SettingsProperty); } set { SetValue(SettingsProperty, value); } }
        public Brush TextBrush { get { return (Brush)GetValue(TextBrushProperty); } set { SetValue(TextBrushProperty, value); } }
        public Brush Accent { get { return (Brush)GetValue(AccentProperty); } set { SetValue(AccentProperty, value); } }

        private static DependencyProperty Register(string name, Type type, object value, PropertyChangedCallback changed)
        {
            return DependencyProperty.Register(name, type, typeof(DayLayer), new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsRender, changed));
        }

        private static void OnSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var layer = (DayLayer)d;
            // Weak, as the settings live longer than the page.
            if (e.OldValue != null) { PropertyChangedEventManager.RemoveHandler((INotifyPropertyChanged)e.OldValue, layer.OnDataChanged, ""); }
            if (e.NewValue != null) { PropertyChangedEventManager.AddHandler((INotifyPropertyChanged)e.NewValue, layer.OnDataChanged, ""); }
        }

        private void OnDataChanged(object sender, PropertyChangedEventArgs e)
        {
            // The settings can also be changed by a button, i.e. on another thread.
            if (CheckAccess()) { InvalidateVisual(); }
            else { Dispatcher.BeginInvoke(new Action(InvalidateVisual)); }
        }

        protected bool CanDraw { get { return Schedule != null && Settings != null && ActualWidth > 10 && PlotHeight > 10; } }
        protected double PlotHeight { get { return ActualHeight - TopSpace - BottomSpace; } }

        protected double ToX(double minutes)
        {
            return minutes / ClockTime.MinutesPerDay * ActualWidth;
        }

        protected double ToY(double brightness)
        {
            return TopSpace + PlotHeight - (PlotHeight - Headroom) * brightness / 100;
        }

        protected bool UsesColor { get { return Settings.ColorEnabled && Schedule.UseColor; } }

        protected LightTarget TargetAt(double minutes)
        {
            return ColorCurve.TargetAt(minutes, Schedule, Settings);
        }

        /// <summary>Brightness of the color lights; without the color control, there is no boost.</summary>
        protected double LevelOf(LightTarget target)
        {
            if (UsesColor) { return target.IsColorOff ? 0 : target.ColorBrightness; }
            return target.IsOff ? 0 : target.Brightness;
        }

        /// <summary>Color of the light on the screen; the accent color if only the brightness is controlled.</summary>
        protected Color ColorOf(LightTarget target)
        {
            if (UsesColor) { return ScreenColor(target.Color); }
            var accent = Accent as SolidColorBrush;
            return accent != null ? Color.FromRgb(accent.Color.R, accent.Color.G, accent.Color.B) : Colors.Gray;
        }

        internal static Color ScreenColor(Xy color)
        {
            byte r, g, b;
            ColorMath.ToRgb(color, out r, out g, out b);
            return Color.FromRgb(r, g, b);
        }
    }

    /// <summary>24 hours of a simulation: color and brightness of the lights, as the plugin calculates them.</summary>
    public sealed class DayChart : DayLayer
    {
        private const int MinutesPerStep = 5;
        private const double MinTimeGap = 10;
        /// <summary>Opacity of the background, of the sky and of the surface at its top and bottom; the marker calculates with them, too.</summary>
        internal const double AreaOpacity = 0.06;
        internal const byte SkyAlpha = 42, SurfaceTopAlpha = 240, SurfaceBottomAlpha = 150;

        protected override void OnRender(DrawingContext dc)
        {
            if (!CanDraw) { return; }
            var area = new Rect(0, TopSpace, ActualWidth, PlotHeight);
            dc.PushClip(new RectangleGeometry(area, 7, 7));
            Rectangle(dc, area, AreaOpacity);

            GradientStopCollection sky = new GradientStopCollection(), light = new GradientStopCollection();
            StreamGeometry surface = new StreamGeometry(), curve = new StreamGeometry(), others = new StreamGeometry();
            using (var s = surface.Open())
            using (var c = curve.Open())
            using (var o = others.Open())
            {
                s.BeginFigure(new Point(0, area.Bottom), true, true);
                for (var t = 0; t <= ClockTime.MinutesPerDay; t += MinutesPerStep)
                {
                    var target = TargetAt(t);
                    var color = ColorOf(target);
                    var share = (double)t / ClockTime.MinutesPerDay;
                    sky.Add(new GradientStop(Color.FromArgb((byte)(LevelOf(target) > 0 ? SkyAlpha : 0), color.R, color.G, color.B), share));
                    light.Add(new GradientStop(color, share));
                    var p = new Point(ToX(t), ToY(LevelOf(target)));
                    var q = new Point(p.X, ToY(target.IsOff ? 0 : target.Brightness));
                    s.LineTo(p, false, false);
                    if (t == 0) { c.BeginFigure(p, false, false); o.BeginFigure(q, false, false); }
                    else { c.LineTo(p, true, true); o.LineTo(q, true, true); }
                }
                s.LineTo(new Point(area.Right, area.Bottom), false, false);
            }
            dc.DrawRectangle(new LinearGradientBrush(sky, 0), null, area);
            // The gradient belongs to the whole day, the surface always covers it completely.
            dc.PushOpacityMask(new LinearGradientBrush(Color.FromArgb(SurfaceTopAlpha, 0, 0, 0), Color.FromArgb(SurfaceBottomAlpha, 0, 0, 0), 90));
            dc.DrawGeometry(new LinearGradientBrush(light, new Point(0, 0), new Point(ActualWidth, 0)) { MappingMode = BrushMappingMode.Absolute }, null, surface);
            dc.Pop();

            for (var hour = 3; hour < 24; hour += 3) { Rectangle(dc, new Rect(Math.Round(ToX(hour * 60)), TopSpace, 1, PlotHeight), 0.1); }
            if (UsesColor)
            {
                dc.PushOpacity(0.55);
                dc.DrawGeometry(null, new Pen(TextBrush, 1.2) { DashStyle = new DashStyle(new double[] { 3, 3 }, 0) }, others);
                dc.Pop();
            }
            dc.DrawGeometry(null, new Pen(Accent, 2) { LineJoin = PenLineJoin.Round }, curve);
            dc.Pop();

            for (var hour = 0; hour <= 24; hour += HourStep)
            {
                var text = Text(hour.ToString("00") + ":00");
                DrawText(dc, text, ToX(hour * 60), area.Bottom + 5, 0.65);
            }
            if (!UsesColor) { return; }
            // The names of the other two are more important than the one of the night.
            _names.Clear();
            NightNames = 0;
            if (Settings.SunriseGlow) { DrawGlow(dc, Schedule.SunriseMinutes, Schedule.SunriseGlowStartOffset, Schedule.SunriseGlowEndOffset, Settings.SunriseGlowStartColor, Settings.SunriseGlowColor, Settings.SunriseGlowBias, Loc.T("UI_Color_Sunrise")); }
            if (Settings.SunsetGlow) { DrawGlow(dc, Schedule.SunsetMinutes, Schedule.SunsetGlowStartOffset, Schedule.SunsetGlowEndOffset, Settings.SunsetGlowStartColor, Settings.SunsetGlowColor, Settings.SunsetGlowBias, Loc.T("UI_Color_Sunset")); }
            if (NightGlow.HasNight(Schedule, Settings)) { DrawNight(dc); }
        }

        /// <summary>Areas of the names above the chart.</summary>
        private readonly List<Rect> _names = new List<Rect>();

        /// <summary>How often the name of the night is shown.</summary>
        internal int NightNames { get; private set; }
        internal IEnumerable<Rect> Names { get { return _names; } }

        private void DrawNight(DrawingContext dc)
        {
            int first, length;
            NightGlow.Range(Schedule, Settings, out first, out length);
            DrawLine(dc, NightBiasSlider.NightBrush(Settings), first, length);
            // Usually, the night has a part on both sides of the chart: its name is above both, if there is enough space. The longer one gets it in any case.
            var evening = Math.Min(length, ClockTime.MinutesPerDay - first);
            var parts = new[] { new { Middle = first + evening / 2.0, Length = evening }, new { Middle = (length - evening) / 2.0, Length = length - evening } };
            var text = Text(Loc.T("UI_Color_NightGlow"));
            foreach (var part in parts.Where(p => p.Length > 0).OrderByDescending(p => p.Length))
            {
                var place = Place(text, ToX(part.Middle));
                if (NightNames > 0 && ToX(part.Length) < text.Width || _names.Any(n => n.IntersectsWith(place))) { continue; }
                DrawText(dc, text, ToX(part.Middle), 1, 0.75);
                _names.Add(place);
                NightNames++;
            }
        }

        /// <summary>Hours between two times below the chart: every second one is hidden if they would be too close. The first and the last
        /// time are moved into the chart, so it is tightest beside them.</summary>
        public int HourStep
        {
            get { return ToX(3 * 60) - 1.5 * Text("00:00").Width >= MinTimeGap ? 3 : 6; }
        }

        private void Rectangle(DrawingContext dc, Rect rect, double opacity)
        {
            dc.PushOpacity(opacity);
            dc.DrawRectangle(TextBrush, null, rect);
            dc.Pop();
        }

        /// <summary>Line above the chart; a glow over midnight has two parts.</summary>
        private void DrawGlow(DrawingContext dc, int sun, int start, int end, string from, string to, int bias, string label)
        {
            if (start >= end) { return; }
            var first = (sun + start + 2 * ClockTime.MinutesPerDay) % ClockTime.MinutesPerDay;
            var length = end - start;
            var brush = BiasSlider.GlowBrush((Color)ColorConverter.ConvertFromString(from), (Color)ColorConverter.ConvertFromString(to), bias);
            DrawLine(dc, brush, first, length);
            var text = Text(label);
            var center = Math.Min(ToX(first + length / 2.0), ActualWidth);
            _names.Add(Place(text, center));
            DrawText(dc, text, center, 1, 0.75);
        }

        private void DrawLine(DrawingContext dc, Brush brush, int first, int length)
        {
            double x = ToX(first), width = ToX(length);
            dc.PushClip(new RectangleGeometry(new Rect(0, 0, ActualWidth, TopSpace)));
            dc.DrawRoundedRectangle(brush, null, new Rect(x, TopSpace - 7, width, 4), 2, 2);
            if (first + length > ClockTime.MinutesPerDay) { dc.DrawRoundedRectangle(brush, null, new Rect(x - ActualWidth, TopSpace - 7, width, 4), 2, 2); }
            dc.Pop();
        }

        /// <summary>Area of a name with some distance to the next one.</summary>
        private Rect Place(FormattedText text, double center)
        {
            return new Rect(Left(text, center) - 4, 0, text.Width + 8, text.Height);
        }

        private double Left(FormattedText text, double center)
        {
            return Math.Max(0, Math.Min(ActualWidth - text.Width, center - text.Width / 2));
        }

        /// <summary>Centered, but within the chart.</summary>
        private void DrawText(DrawingContext dc, FormattedText text, double center, double y, double opacity)
        {
            dc.PushOpacity(opacity);
            dc.DrawText(text, new Point(Left(text, center), y));
            dc.Pop();
        }

        private FormattedText Text(string text)
        {
            return new FormattedText(text, Loc.Culture, FlowDirection.LeftToRight, new Typeface(TextElement.GetFontFamily(this), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
                11, TextBrush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        }
    }

    /// <summary>Current time in the chart. A layer of its own, so that the chart is not redrawn while it moves.</summary>
    public sealed class DayMarker : DayLayer
    {
        public static readonly DependencyProperty TimeProperty = DependencyProperty.Register("Time", typeof(double), typeof(DayMarker), new FrameworkPropertyMetadata(-1.0, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty PageBrushProperty = DependencyProperty.Register("PageBrush", typeof(Brush), typeof(DayMarker), new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.AffectsRender));

        /// <summary>Background of the page behind the chart.</summary>
        public Brush PageBrush { get { return (Brush)GetValue(PageBrushProperty); } set { SetValue(PageBrushProperty, value); } }

        public DayMarker()
        {
            IsHitTestVisible = false;
        }

        /// <summary>Minutes since midnight; negative if there is no time.</summary>
        public double Time { get { return (double)GetValue(TimeProperty); } set { SetValue(TimeProperty, value); } }

        protected override void OnRender(DrawingContext dc)
        {
            if (!CanDraw || Time < 0) { return; }
            var target = TargetAt(Time);
            var light = ColorOf(target);
            var sky = Blend(ColorIn(PageBrush), ColorIn(TextBrush), DayChart.AreaOpacity);
            if (LevelOf(target) > 0) { sky = Blend(sky, light, DayChart.SkyAlpha / 255.0); }
            var surface = Blend(sky, light, (DayChart.SurfaceTopAlpha + DayChart.SurfaceBottomAlpha) / 2 / 255.0);
            var point = new Point(ToX(Time), ToY(LevelOf(target)));
            // The background is different above and below the curve.
            DrawLine(dc, point.X, TopSpace, point.Y, sky);
            DrawLine(dc, point.X, point.Y, TopSpace + PlotHeight, surface);
            // One of the two rings is visible on every background.
            dc.DrawEllipse(Brushes.Black, null, point, 8.5, 8.5);
            dc.DrawEllipse(Brushes.White, null, point, 7, 7);
            dc.DrawEllipse(new SolidColorBrush(light), null, point, 5, 5);
        }

        /// <summary>Dark on a bright background and the other way round; the thin edge helps on medium colors.</summary>
        private static void DrawLine(DrawingContext dc, double x, double top, double bottom, Color background)
        {
            if (bottom <= top) { return; }
            var dark = IsBright(background);
            dc.PushOpacity(0.4);
            dc.DrawRectangle(dark ? Brushes.White : Brushes.Black, null, new Rect(x - 2, top, 4, bottom - top));
            dc.Pop();
            dc.DrawRectangle(dark ? Brushes.Black : Brushes.White, null, new Rect(x - 1, top, 2, bottom - top));
        }

        /// <summary>Black has more contrast than white (relative luminance as in WCAG).</summary>
        private static bool IsBright(Color c)
        {
            return 0.2126 * c.ScR + 0.7152 * c.ScG + 0.0722 * c.ScB > 0.179;
        }

        private static Color ColorIn(Brush brush)
        {
            var solid = brush as SolidColorBrush;
            return solid != null ? solid.Color : Colors.Gray;
        }

        private static Color Blend(Color below, Color above, double opacity)
        {
            Func<byte, byte, byte> mix = (a, b) => (byte)Math.Round(a + (b - a) * opacity);
            return Color.FromRgb(mix(below.R, above.R), mix(below.G, above.G), mix(below.B, above.B));
        }
    }
}
