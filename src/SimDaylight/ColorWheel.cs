using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace User.SimDaylightPlugin
{
    /// <summary>Round color picker as in the Hue app: the angle is the hue, strong colors are at the edge.</summary>
    public sealed class ColorWheel : FrameworkElement
    {
        private const double Border = 12;
        private const double MarkerRadius = 10;

        private static readonly Lazy<ImageSource> SmallPicture = new Lazy<ImageSource>(() => CreateImage(64));

        /// <summary>Small color wheel as a symbol.</summary>
        public static ImageSource Picture { get { return SmallPicture.Value; } }

        private BitmapSource _image;
        private double _hue;
        private double _saturation;
        private bool _hasMarker = true;

        /// <summary>The user has chosen a color; also reported while dragging.</summary>
        public event EventHandler ColorPicked;

        public ColorWheel()
        {
            Cursor = Cursors.Hand;
        }

        /// <summary>"#RRGGBB"</summary>
        public string SelectedColor
        {
            get
            {
                var c = Rgb(_hue, _saturation);
                return "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2");
            }
            set
            {
                byte r, g, b;
                ColorMath.TryParseHex(value, out r, out g, out b);
                ColorMath.ToHue(r, g, b, out _hue, out _saturation);
                InvalidateVisual();
            }
        }

        /// <summary>Without the marker, no color is chosen; the next click shows it again.</summary>
        public bool HasMarker
        {
            get { return _hasMarker; }
            set
            {
                _hasMarker = value;
                InvalidateVisual();
            }
        }

        private double Radius { get { return Math.Max(1, Math.Min(ActualWidth, ActualHeight) / 2 - Border); } }
        private Point Center { get { return new Point(ActualWidth / 2, ActualHeight / 2); } }

        /// <summary>Chooses the color at the position; outside of the wheel, the nearest one at the edge.</summary>
        internal void Pick(Point position)
        {
            var offset = position - Center;
            _saturation = Math.Min(1, offset.Length / Radius);
            _hue = (Math.Atan2(-offset.Y, offset.X) * 180 / Math.PI + 360) % 360;
            HasMarker = true;
            var handler = ColorPicked;
            if (handler != null) { handler(this, EventArgs.Empty); }
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            CaptureMouse();
            Pick(e.GetPosition(this));
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (IsMouseCaptured) { Pick(e.GetPosition(this)); }
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (!IsMouseCaptured) { return; }
            ReleaseMouseCapture();
            e.Handled = true;
        }

        /// <summary>Without a fixed size, it is a square as big as the space allows.</summary>
        protected override Size MeasureOverride(Size available)
        {
            var size = Math.Min(available.Width, available.Height);
            return double.IsInfinity(size) ? new Size() : new Size(size, size);
        }

        protected override void OnRender(DrawingContext drawing)
        {
            var radius = Radius;
            var center = Center;
            // The transparent area makes the edge clickable, too.
            drawing.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            if (_image == null) { _image = CreateImage(256); }
            drawing.PushClip(new EllipseGeometry(center, radius, radius));
            drawing.DrawImage(_image, new Rect(center.X - radius, center.Y - radius, 2 * radius, 2 * radius));
            drawing.Pop();

            if (!_hasMarker) { return; }
            var angle = _hue * Math.PI / 180;
            var marker = center + new Vector(Math.Cos(angle), -Math.Sin(angle)) * _saturation * radius;
            drawing.DrawEllipse(null, new Pen(Brushes.Black, 5), marker, MarkerRadius, MarkerRadius);
            drawing.DrawEllipse(new SolidColorBrush(Rgb(_hue, _saturation)), new Pen(Brushes.White, 3), marker, MarkerRadius, MarkerRadius);
        }

        private static Color Rgb(double hue, double saturation)
        {
            byte r, g, b;
            ColorMath.FromHue(hue, saturation, out r, out g, out b);
            return Color.FromRgb(r, g, b);
        }

        private static BitmapSource CreateImage(int size)
        {
            var pixels = new byte[size * size * 4];
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    double dx = (x + 0.5) * 2 / size - 1, dy = 1 - (y + 0.5) * 2 / size;
                    var color = Rgb((Math.Atan2(dy, dx) * 180 / Math.PI + 360) % 360, Math.Min(1, Math.Sqrt(dx * dx + dy * dy)));
                    var i = (y * size + x) * 4;
                    pixels[i] = color.B;
                    pixels[i + 1] = color.G;
                    pixels[i + 2] = color.R;
                }
            }
            var image = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgr32, null, pixels, size * 4);
            image.Freeze();
            return image;
        }
    }
}
