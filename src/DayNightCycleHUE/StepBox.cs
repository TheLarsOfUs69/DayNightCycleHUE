using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace User.DayNightCycleHuePlugin
{
    public enum StepFormat
    {
        /// <summary>"00:00" to "23:59", steps of 30 minutes by default, continues after midnight.</summary>
        Time,
        /// <summary>"0.0" to "2.0", steps of 0.1. The separator is the one of the bound text.</summary>
        Ramp,
        /// <summary>"1.0" to "10.0", steps of 0.1.</summary>
        Boost
    }

    /// <summary>
    /// Text box with a fixed format: only the digits can be overwritten, and only with valid values.
    /// The arrow keys up and down change the value step by step and apply it immediately.
    /// </summary>
    public sealed class StepBox : TextBox
    {
        private const int DefaultMinutesPerStep = 30;
        private const double NumberStep = 0.1;

        public StepFormat Format { get; set; }

        /// <summary>Step of the arrow keys for times.</summary>
        public int MinutesPerStep { get; set; } = DefaultMinutesPerStep;

        private double Minimum { get { return Format == StepFormat.Boost ? PluginSettings.MinBoost : 0; } }
        private double Maximum { get { return Format == StepFormat.Boost ? PluginSettings.MaxBoost : SimSchedule.MaxRamp; } }

        public StepBox()
        {
            // Everything that could change the text past the format.
            IsUndoEnabled = false;
            AllowDrop = false;
            InputMethod.SetIsInputMethodEnabled(this, false);
            CommandManager.AddPreviewExecutedHandler(this, OnCommand);
        }

        protected override void OnPreviewTextInput(TextCompositionEventArgs e)
        {
            foreach (var c in e.Text) { Type(c); }
            e.Handled = true;
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Up: Step(1); break;
                case Key.Down: Step(-1); break;
                case Key.Back: Clear(true); break;
                case Key.Delete: Clear(false); break;
                case Key.Space: break;
                default: base.OnPreviewKeyDown(e); return;
            }
            e.Handled = true;
        }

        /// <summary>Also when changing to another window, e.g. the sim: the box keeps its focus there. Its own context menu does not count.</summary>
        protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            base.OnLostKeyboardFocus(e);
            if (!(e.NewFocus is ContextMenu) && !(e.NewFocus is MenuItem)) { Apply(); }
        }

        private void Apply()
        {
            var binding = GetBindingExpression(TextProperty);
            if (binding != null && IsEnabled) { binding.UpdateSource(); }
        }

        private void OnCommand(object sender, ExecutedRoutedEventArgs e)
        {
            if (e.Command == ApplicationCommands.Cut) { e.Handled = true; }
            if (e.Command != ApplicationCommands.Paste) { return; }
            e.Handled = true;
            string text;
            try { text = Clipboard.GetText(); }
            catch (System.Runtime.InteropServices.ExternalException) { return; } // used by another program
            Paste(text);
        }

        internal void Paste(string text)
        {
            text = (text ?? "").Trim();
            if (Format == StepFormat.Time)
            {
                int minutes;
                if (ClockTime.TryParse(text, out minutes)) { Show(ClockTime.Format(minutes), Text.Length); }
                return;
            }
            double value;
            if (TryParseNumber(text, out value) && value >= Minimum && value <= Maximum) { Show(FormatNumber(value), Text.Length); }
        }

        private void Type(char c)
        {
            var separator = SeparatorIndex;
            if (separator < 0) { return; }
            if (c == ':' || c == '.' || c == ',')
            {

                Select(separator + 1, 0);
                return;
            }
            if (c < '0' || c > '9') { return; }
            if (Format == StepFormat.Boost && SelectionStart <= separator)
            {
                TypeInteger(c, separator);
                return;
            }

            var position = SelectionStart;
            if (position == separator) { position++; }
            if (position >= Text.Length) { return; }
            var digits = Text.ToCharArray();
            if (Format == StepFormat.Time && position == 0 && c > '2')
            {
                // "7" can only mean 07 hours.
                digits[0] = '0';
                position = 1;
            }
            digits[position] = c;
            // The first digit counts; the one after it is adjusted, e.g. 2 typed in 05:00 gives 20:00.
            if (!IsValid(digits) && position == 0) { digits[Format == StepFormat.Time ? 1 : 2] = '0'; }
            if (!IsValid(digits)) { return; }
            position++;
            Show(new string(digits), position == separator ? position + 1 : position);
        }

        /// <summary>The number before the separator has one digit, except for 10.</summary>
        private void TypeInteger(char c, int separator)
        {
            var decimals = Text.Substring(separator);
            // After a 1, a 0 makes 10 and any other digit is the decimal place.
            if (SelectionStart == 1 && Text[0] == '1' && c == '0') { Show("10" + decimals[0] + "0", 3); }
            else if (SelectionStart == 1 && separator == 1) { Show(Text.Substring(0, 2) + c, 3); }
            else if (c != '0') { Show(c + decimals, c == '1' ? 1 : 2); }
        }

        /// <summary>Sets the selected digits, or the one before or after the cursor, to 0.</summary>
        private void Clear(bool backwards)
        {
            var separator = SeparatorIndex;
            if (separator < 0) { return; }
            var from = SelectionStart;
            var to = from + SelectionLength;
            var cursor = from;
            if (SelectionLength == 0)
            {
                if (backwards) { from--; }
                if (from == separator) { from += backwards ? -1 : 1; }
                if (from < 0 || from >= Text.Length) { return; }
                to = from + 1;
                cursor = backwards ? from : to;
            }
            Show(new string(Text.Select((c, i) => i >= from && i < to && i != separator ? '0' : c).ToArray()), cursor);
        }

        private void Step(int direction)
        {
            var cursor = SelectionStart;
            if (Format == StepFormat.Time)
            {
                int minutes;
                if (!ClockTime.TryParse(Text, out minutes)) { return; }
                Show(ClockTime.Format(minutes + direction * MinutesPerStep), cursor);
            }
            else
            {
                double value;
                if (!TryParseNumber(Text, out value)) { return; }
                Show(FormatNumber(Math.Max(Minimum, Math.Min(Maximum, value + direction * NumberStep))), cursor);
            }
            Apply();
            Select(cursor, 0);
        }

        private int SeparatorIndex { get { return Text.IndexOfAny(new[] { ':', '.', ',' }); } }

        /// <summary>Values below the minimum are possible while typing; they are corrected when they are applied.</summary>
        private bool IsValid(char[] text)
        {
            int minutes;
            double value;
            return Format == StepFormat.Time
                ? ClockTime.TryParse(new string(text), out minutes)
                : TryParseNumber(new string(text), out value) && value <= Maximum;
        }

        private static bool TryParseNumber(string text, out double value)
        {
            return double.TryParse(text.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value) && !double.IsNaN(value);
        }

        private string FormatNumber(double value)
        {
            var separator = SeparatorIndex;
            var text = Math.Round(value, 1, MidpointRounding.AwayFromZero).ToString("0.0", CultureInfo.InvariantCulture);
            return separator < 0 ? text : text.Replace('.', Text[separator]);
        }

        private void Show(string text, int cursor)
        {
            // Keeps the binding; it is updated when the box loses the focus.
            SetCurrentValue(TextProperty, text);
            Select(Math.Min(cursor, text.Length), 0);
        }
    }
}
