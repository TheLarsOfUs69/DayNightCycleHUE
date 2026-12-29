# Shows the same color on the Hue lights and the Govee lights of the settings at the same time, to find out how strongly the colors for
# Govee have to be corrected. Switches real lights; their state is restored at the end. SimHub has to be closed, as only one program can
# receive the answers of the Govee lights. The result is written to backup\color-compare.txt.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$dll = Join-Path $root 'src\SimDaylight\bin\Release\User.SimDaylight.dll'
$simHub = 'C:\Program Files (x86)\SimHub'
if (Get-Process SimHubWPF -ErrorAction SilentlyContinue) { throw 'Close SimHub first.' }

[void][Reflection.Assembly]::LoadFrom((Join-Path $simHub 'Newtonsoft.Json.dll'))
[void][Reflection.Assembly]::LoadFrom($dll)
Add-Type -ReferencedAssemblies $dll, (Join-Path $simHub 'Newtonsoft.Json.dll'), 'System.Core', 'WindowsBase', 'System' -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using User.SimDaylightPlugin;
using User.SimDaylightPlugin.Govee;
using User.SimDaylightPlugin.Hue;

public static class ColorCompare
{
    private sealed class Lamp { public string Name; public IPAddress Address; public GoveeState Saved; public int Maximum; }

    private const double Brightness = 60;

    private static int Correct(byte value, double exponent)
    {
        return (int)Math.Round(255 * Math.Pow(value / 255.0, exponent));
    }

    private static JObject HueBody(double brightness, Xy color)
    {
        return new JObject
        {
            { "dynamics", new JObject { { "duration", 0 } } },
            { "on", new JObject { { "on", true } } },
            { "dimming", new JObject { { "brightness", Math.Round(brightness, 2) } } },
            { "color", new JObject { { "xy", new JObject { { "x", Math.Round(color.X, 4) }, { "y", Math.Round(color.Y, 4) } } } } }
        };
    }

    private static JObject RestoreBody(HueLight light)
    {
        var body = new JObject { { "dynamics", new JObject { { "duration", 0 } } }, { "on", new JObject { { "on", light.On } } } };
        if (light.Brightness.HasValue && light.Brightness.Value > 0) { body["dimming"] = new JObject { { "brightness", light.Brightness.Value } }; }
        if (light.Mirek.HasValue) { body["color_temperature"] = new JObject { { "mirek", light.Mirek.Value } }; }
        else if (light.X.HasValue) { body["color"] = new JObject { { "xy", new JObject { { "x", light.X.Value }, { "y", light.Y.Value } } } }; }
        return body;
    }

    public static void Run(string settingsFile, string resultFile)
    {
        var none = CancellationToken.None;
        var settings = JsonConvert.DeserializeObject<PluginSettings>(File.ReadAllText(settingsFile));
        settings.Normalize();
        var names = new[] { "Sunrise start", "Sunrise end", "Sunset start", "Sunset end", "Menu" };
        var colors = new[] { settings.SunriseGlowStartColor, settings.SunriseGlowColor, settings.SunsetGlowStartColor, settings.SunsetGlowColor, settings.MenuGlowColor };
        var exponents = Enumerable.Repeat(1.0, colors.Length).ToArray();
        var ids = settings.GoveeLamps.Where(l => l.IsSelected).ToList();

        using (var govee = new GoveeClient())
        using (var hue = new HueClient(settings.BridgeIp, KeyProtector.Unprotect(settings.ProtectedKey), settings.BridgeCertificate))
        {
            Console.WriteLine("Searching the lights ...");
            govee.SearchAsync(TimeSpan.FromSeconds(3), none).Wait();
            var lamps = new List<Lamp>();
            foreach (var l in ids)
            {
                var device = govee.Find(l.Id);
                var state = device != null ? govee.GetStateAsync(device.Address, none).Result : null;
                if (state == null) { Console.WriteLine("Does not answer: " + l.DisplayName); continue; }
                lamps.Add(new Lamp { Name = l.DisplayName, Address = device.Address, Saved = state, Maximum = l.MaxBrightness });
            }
            var room = hue.GetRoomsAsync(none).Result.First(r => r.Id == settings.RoomId);
            var lights = hue.GetLightsAsync(none).Result.Where(room.Contains)
                .Where(l => l.X.HasValue && !settings.ColorExcludedIds.Contains(l.Id) && (settings.WholeRoom || settings.LightIds.Contains(l.Id))).ToList();
            if (lamps.Count == 0 || lights.Count == 0) { Console.WriteLine("At least one color light of each system is needed. Nothing has been changed."); return; }

            var index = 0;
            var maximum = lamps[0].Maximum;
            var hueShown = -1;
            try
            {
                Console.WriteLine();
                Console.WriteLine("1-5         color");
                Console.WriteLine("Up / Down   correction of the Govee color (1.0 = none, 2.2 = full)");
                Console.WriteLine("Right/Left  brightness of the Govee lights");
                Console.WriteLine("Esc         end, restores all lights");
                Console.WriteLine();
                while (true)
                {
                    byte r, g, b;
                    ColorMath.TryParseHex(colors[index], out r, out g, out b);
                    if (hueShown != index)
                    {
                        foreach (var light in lights)
                        {
                            int own;
                            var limit = settings.LightMaximums.TryGetValue(light.Id, out own) ? own : 100;
                            hue.PutLightAsync(light.Id, HueBody(Brightness * limit / 100, ColorMath.FromRgb(r, g, b)), none).Wait();
                            Thread.Sleep(110);
                        }
                        hueShown = index;
                    }
                    var color = new GoveeColor(Correct(r, exponents[index]), Correct(g, exponents[index]), Correct(b, exponents[index]), 0);
                    foreach (var lamp in lamps) { govee.Brightness(lamp.Address, (int)Math.Round(Brightness * maximum / 100)); }
                    Thread.Sleep(100);
                    foreach (var lamp in lamps) { govee.Color(lamp.Address, color); }
                    Console.Write("\r" + (names[index] + ": correction " + exponents[index].ToString("0.0") + ", RGB " + color.Red + " " + color.Green + " " + color.Blue + ", maximum " + maximum + " %").PadRight(78));

                    var key = Console.ReadKey(true).Key;
                    if (key == ConsoleKey.Escape) { break; }
                    if (key >= ConsoleKey.D1 && key <= ConsoleKey.D5) { index = key - ConsoleKey.D1; }
                    else if (key >= ConsoleKey.NumPad1 && key <= ConsoleKey.NumPad5) { index = key - ConsoleKey.NumPad1; }
                    else if (key == ConsoleKey.UpArrow) { exponents[index] = Math.Min(3.0, Math.Round(exponents[index] + 0.1, 1)); }
                    else if (key == ConsoleKey.DownArrow) { exponents[index] = Math.Max(0.5, Math.Round(exponents[index] - 0.1, 1)); }
                    else if (key == ConsoleKey.RightArrow) { maximum = Math.Min(100, maximum + 2); }
                    else if (key == ConsoleKey.LeftArrow) { maximum = Math.Max(10, maximum - 2); }
                }
                var result = names.Select((n, i) => n + " " + colors[i] + ": " + exponents[i].ToString("0.0")).Concat(new[] { "Maximum of Govee: " + maximum + " %" });
                File.WriteAllLines(resultFile, result);
            }
            finally
            {
                Console.WriteLine();
                foreach (var lamp in lamps)
                {
                    if (lamp.Saved.HasColor) { govee.Color(lamp.Address, lamp.Saved.Color); }
                    Thread.Sleep(100);
                    if (lamp.Saved.Brightness > 0) { govee.Brightness(lamp.Address, lamp.Saved.Brightness); }
                    if (!lamp.Saved.On) { govee.Turn(lamp.Address, false); }
                    Thread.Sleep(700);
                    if (!lamp.Saved.On) { govee.Turn(lamp.Address, false); }
                }
                foreach (var light in lights)
                {
                    try { hue.PutLightAsync(light.Id, RestoreBody(light), none).Wait(); }
                    catch (AggregateException) { Console.WriteLine("Could not be restored: " + light.Name); }
                    Thread.Sleep(110);
                }
                Console.WriteLine("All lights restored.");
            }
        }
    }
}
'@
$backup = Join-Path $root 'backup'
New-Item -ItemType Directory $backup -Force | Out-Null
try { [ColorCompare]::Run((Join-Path $simHub 'PluginsData\Common\SimDaylight.Settings.json'), (Join-Path $backup 'color-compare.txt')) }
# Without the address of the bridge.
catch { Write-Host ('Failed: ' + ($_.Exception.GetBaseException().Message -replace '\b\d{1,3}(\.\d{1,3}){3}\b', '<ip>')) }
