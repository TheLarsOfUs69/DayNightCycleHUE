using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace User.SimDaylightPlugin
{
    /// <summary>
    /// Text with an info symbol behind it. The hint appears as a tooltip over both of them and the gap in between, also while the setting is disabled.
    /// Without enough space, only the text gets shorter; the tooltip then begins with all of it. Without a hint, there is no symbol.
    /// </summary>
    public sealed class HintText : Control
    {
        public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(HintText));
        public static readonly DependencyProperty HintProperty = DependencyProperty.Register(nameof(Hint), typeof(string), typeof(HintText));
        public static readonly DependencyProperty TextStyleProperty = DependencyProperty.Register(nameof(TextStyle), typeof(Style), typeof(HintText));

        public string Text { get { return (string)GetValue(TextProperty); } set { SetValue(TextProperty, value); } }
        public string Hint { get { return (string)GetValue(HintProperty); } set { SetValue(HintProperty, value); } }
        /// <summary>Style of the text, e.g. the one of a subheading.</summary>
        public Style TextStyle { get { return (Style)GetValue(TextStyleProperty); } set { SetValue(TextStyleProperty, value); } }

        internal ShortText Caption { get; private set; }
        internal TextBlock Symbol { get; private set; }

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            Caption = (ShortText)GetTemplateChild("Caption");
            Symbol = (TextBlock)GetTemplateChild("Symbol");
            // Text and symbol do not react to the mouse themselves, so that both have one common tooltip.
            SetBinding(ToolTipProperty, new Binding(nameof(ToolTip)) { Source = Caption });
        }
    }
}
