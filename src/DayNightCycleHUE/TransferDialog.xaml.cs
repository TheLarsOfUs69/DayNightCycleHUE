using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace User.DayNightCycleHuePlugin
{
    /// <summary>Popup of the export and import: choice of the sections, or a message with OK.</summary>
    public partial class TransferDialog : Window
    {
        private readonly Func<TransferDialog, bool> _confirm;
        private readonly Func<SettingsParts, string> _warning;

        private TransferDialog(FrameworkElement owner, string symbol, string title, string message)
        {
            InitializeComponent();
            Symbol.Data = (Geometry)FindResource(symbol);
            Title = Heading.Text = title;
            Message.Text = message;
            // The theme may only be set in the window of SimHub.
            foreach (var key in new[] { "BlackBrush", "WhiteBrush", "AccentColorBrush" })
            {
                var brush = owner.TryFindResource(key);
                if (brush != null) { Resources[key] = brush; }
            }
            Owner = GetWindow(owner);
        }

        /// <param name="parts">Sections that can be chosen; at first, only the simulation is, as the others apply to all of them.</param>
        /// <param name="warning">What would be replaced by these sections; empty if nothing.</param>
        /// <param name="confirm">Does the work; the popup stays open if the result is false.</param>
        internal TransferDialog(FrameworkElement owner, string symbol, string title, string message, string button, SettingsParts parts, string simulation,
            Func<SettingsParts, string> warning, Func<TransferDialog, bool> confirm)
            : this(owner, symbol, title, message)
        {
            _warning = warning;
            _confirm = confirm;
            OkButton.Content = button;
            SimulationText.Text = Loc.F("UI_Transfer_Simulation", "sim", simulation);
            foreach (var box in Boxes) { box.Key.Visibility = parts.HasFlag(box.Value) ? Visibility.Visible : Visibility.Collapsed; }
            SimulationBox.IsChecked = parts.HasFlag(SettingsParts.Simulation);
            Update();
        }

        /// <summary>Message with OK only.</summary>
        internal TransferDialog(FrameworkElement owner, string symbol, string title, string message, bool isError)
            : this(owner, symbol, title, message)
        {
            Error.Text = isError ? message : "";
            Message.Visibility = isError ? Visibility.Collapsed : Visibility.Visible;
            Sections.Visibility = CancelButton.Visibility = Visibility.Collapsed;
            CancelButton.IsCancel = false;
            OkButton.IsCancel = true;
            OkButton.Content = Loc.T("UI_Update_Ok");
        }

        private Dictionary<CheckBox, SettingsParts> Boxes
        {
            get
            {
                return new Dictionary<CheckBox, SettingsParts>
                {
                    { SimulationBox, SettingsParts.Simulation }, { TimingBox, SettingsParts.Timing }, { BrightnessBox, SettingsParts.Brightness }, { ColorBox, SettingsParts.Color }
                };
            }
        }

        internal SettingsParts Chosen
        {
            get { return Boxes.Where(b => b.Key.IsChecked == true).Aggregate(SettingsParts.None, (sum, b) => sum | b.Value); }
        }

        internal bool WithBackup { get { return BackupArea.Visibility == Visibility.Visible && BackupBox.IsChecked == true; } }

        private void Update()
        {
            var warning = _warning(Chosen);
            Warning.Text = warning;
            BackupArea.Visibility = warning.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            OkButton.IsEnabled = Chosen != SettingsParts.None;
            Error.Text = "";
        }

        private void Section_Click(object sender, RoutedEventArgs e)
        {
            Update();
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            Error.Text = "";
            if (_confirm == null || _confirm(this)) { Close(); }
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void Move(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed) { DragMove(); }
        }
    }

    /// <summary>The whole way of the export and import, from the click on the button to the result.</summary>
    internal static class Transfer
    {
        private const string ExportSymbol = "ExportIcon";
        private const string ImportSymbol = "ImportIcon";
        private const string Extension = ".json";
        private static string _folder;

        /// <summary>File dialogs: the path, or null if canceled. Replaced in the tests.</summary>
        internal static Func<Window, string, string> ChooseTarget = (owner, name) => Choose(new SaveFileDialog { FileName = name, DefaultExt = Extension, AddExtension = true }, owner);
        internal static Func<Window, string> ChooseSource = owner => Choose(new OpenFileDialog(), owner);

        public static void Export(FrameworkElement owner, DayNightCycleHUE plugin, SimSchedule simulation, string version)
        {
            var parts = SettingsParts.Global | (simulation != null ? SettingsParts.Simulation : SettingsParts.None);
            new TransferDialog(owner, ExportSymbol, Loc.T("UI_Export_Title"), Loc.T("UI_Export_Message"), Loc.T("UI_Export"), parts, simulation != null ? simulation.Name : "", chosen => "", dialog =>
            {
                var name = dialog.Chosen.HasFlag(SettingsParts.Simulation) ? simulation.Name : DayNightCycleHUE.DisplayName;
                string path;
                return Save(dialog, plugin, simulation, dialog.Chosen, name, version, "UI_Export_Failed", out path);
            }).ShowDialog();
        }

        /// <returns>The imported simulation; null if there is none.</returns>
        public static SimSchedule Import(FrameworkElement owner, DayNightCycleHUE plugin, string version)
        {
            var source = ChooseSource(Window.GetWindow(owner));
            if (source == null) { return null; }
            SettingsFile file;
            try { file = SettingsFile.Read(File.ReadAllText(source)); }
            catch (Exception ex)
            {
                var problem = ex as SettingsFileException;
                Log.Warn("Import failed: " + (ex.InnerException ?? ex).GetType().Name);
                Tell(owner, Loc.F("UI_Import_Failed", "error", problem == null ? ex.Message : Loc.T(
                    problem.Error == SettingsFileError.Newer ? "UI_Import_Newer" : problem.Error == SettingsFileError.Foreign ? "UI_Import_Foreign" : "UI_Import_Damaged")), true);
                return null;
            }

            var name = file.Simulation != null ? file.Simulation.Name : "";
            var existing = file.Simulation != null ? plugin.FindSimulation(file.Simulation.Simulation) : null;
            Func<SettingsParts, string> warning = chosen =>
            {
                var replaced = existing != null && chosen.HasFlag(SettingsParts.Simulation);
                if ((chosen & SettingsParts.Global) != 0) { return replaced ? Loc.F("UI_Import_WarnBoth", "sim", name) : Loc.T("UI_Import_WarnGlobal"); }
                return replaced ? Loc.F("UI_Import_WarnSim", "sim", name) : "";
            };
            SimSchedule imported = null;
            string result = null;
            new TransferDialog(owner, ImportSymbol, Loc.T("UI_Import_Title"), Loc.T("UI_Import_Message"), Loc.T("UI_Import"), file.Parts, name, warning, dialog =>
            {
                string backup = null;
                if (dialog.WithBackup)
                {
                    // Everything that this file could replace, so that one backup is enough.
                    var parts = SettingsParts.Global | (existing != null ? SettingsParts.Simulation : SettingsParts.None);
                    var target = Loc.F("UI_Transfer_BackupName", "name", existing != null ? existing.Name : DayNightCycleHUE.DisplayName, "date", DateTime.Now.ToString("yyyy-MM-dd HH-mm"));
                    if (!Save(dialog, plugin, existing, parts, target, version, "UI_Import_BackupFailed", out backup)) { return false; }
                }
                var chosen = dialog.Chosen;
                imported = plugin.Import(file, chosen);
                var sections = new List<string>();
                if (chosen.HasFlag(SettingsParts.Simulation)) { sections.Add(Loc.F("UI_Transfer_Simulation", "sim", name)); }
                if (chosen.HasFlag(SettingsParts.Timing)) { sections.Add(Loc.T("UI_Section_Behavior")); }
                if (chosen.HasFlag(SettingsParts.Brightness)) { sections.Add(Loc.T("UI_Section_Brightness")); }
                if (chosen.HasFlag(SettingsParts.Color)) { sections.Add(Loc.T("UI_Section_Color")); }
                result = Loc.T("UI_Import_Done") + "\n" + string.Join("\n", sections.Select(s => "\u2022 " + s)) + (backup != null ? "\n\n" + Loc.F("UI_Import_BackupPath", "path", backup) : "");
                return true;
            }).ShowDialog();
            if (result != null) { Tell(owner, result, false); }
            return imported;
        }

        /// <summary>Asks for the file and writes it. If it is canceled or fails, the popup stays open; an error is shown in it.</summary>
        private static bool Save(TransferDialog dialog, DayNightCycleHUE plugin, SimSchedule simulation, SettingsParts parts, string name, string version, string failed, out string path)
        {
            path = ChooseTarget(dialog, FileName(name));
            if (path == null) { return false; }
            try
            {
                var json = SettingsFile.Write(plugin.Settings, simulation, parts, version);
                File.WriteAllText(path, json, new UTF8Encoding(false));
                // Only a file that can be imported again counts.
                if (SettingsFile.Read(File.ReadAllText(path)).Parts != parts) { throw new SettingsFileException(SettingsFileError.Damaged); }
                Log.Info("Settings exported: " + parts);
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("Export failed: " + ex.GetType().Name);
                dialog.Error.Text = Loc.F(failed, "error", ex.Message);
                return false;
            }
        }

        internal static string FileName(string name)
        {
            return string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '-' : c)) + Extension;
        }

        private static string Choose(FileDialog dialog, Window owner)
        {
            dialog.Filter = Loc.T("UI_Transfer_FileType") + " (*" + Extension + ")|*" + Extension;
            dialog.InitialDirectory = _folder ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (dialog.ShowDialog(owner) != true) { return null; }
            _folder = Path.GetDirectoryName(dialog.FileName);
            return dialog.FileName;
        }

        private static void Tell(FrameworkElement owner, string message, bool isError)
        {
            new TransferDialog(owner, ImportSymbol, Loc.T("UI_Import_Title"), message, isError).ShowDialog();
        }
    }
}
