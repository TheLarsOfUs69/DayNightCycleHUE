using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace User.SimDaylightPlugin
{
    /// <summary>
    /// Slider for the change between the two colors of a glow. Its bar shows the whole glow with the current setting; the line is always in the middle
    /// of the change. The style is in the theme.
    /// </summary>
    public sealed class BiasSlider : Slider
    {
        public static readonly DependencyProperty StartColorProperty = DependencyProperty.Register("StartColor", typeof(Color), typeof(BiasSlider), new PropertyMetadata(Colors.Gray, OnColorChanged));
        public static readonly DependencyProperty EndColorProperty = DependencyProperty.Register("EndColor", typeof(Color), typeof(BiasSlider), new PropertyMetadata(Colors.Gray, OnColorChanged));
        public static readonly DependencyProperty BarBrushProperty = DependencyProperty.Register("BarBrush", typeof(Brush), typeof(BiasSlider));

        public Color StartColor { get { return (Color)GetValue(StartColorProperty); } set { SetValue(StartColorProperty, value); } }
        public Color EndColor { get { return (Color)GetValue(EndColorProperty); } set { SetValue(EndColorProperty, value); } }
        /// <summary>Set by the slider itself.</summary>
        public Brush BarBrush { get { return (Brush)GetValue(BarBrushProperty); } private set { SetValue(BarBrushProperty, value); } }

        private static void OnColorChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((BiasSlider)d).UpdateBar();
        }

        protected override void OnValueChanged(double oldValue, double newValue)
        {
            base.OnValueChanged(oldValue, newValue);
            UpdateBar();
        }

        private void UpdateBar()
        {
            BarBrush = GlowBrush(StartColor, EndColor, (int)Value);
        }

        /// <summary>Course of the colors from the start to the end of a glow.</summary>
        internal static Brush GlowBrush(Color start, Color end, int bias)
        {
            var shape = new ColorCurve.GlowShape(bias);
            var stops = new GradientStopCollection { new GradientStop(start, shape.ChangeStart), new GradientStop(end, shape.ChangeEnd) };
            var brush = new LinearGradientBrush(stops, 0);
            brush.Freeze();
            return brush;
        }
    }
}