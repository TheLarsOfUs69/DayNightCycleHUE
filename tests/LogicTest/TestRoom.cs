using System.Collections.Generic;
using System.Linq;
using User.SimDaylightPlugin;
using User.SimDaylightPlugin.Hue;

namespace LogicTest
{
    /// <summary>
    /// Invented room with lights of every kind, used by the tests and by the screenshots of the README. Names and selection were decided by the user;
    /// real names of rooms and lights never belong here.
    /// </summary>
    internal static class TestRoom
    {
        public const string Name = "Mancave", Lamp = "Simrig Bias Light", LampId = "00:00:00:00:00:00:00:01", Plug = "Window Light";
        public static readonly string[] Colors = { "Ambient Sim Left", "Ambient Sim Right" };
        public static readonly string[] Whites = { "Backlight Monitors", "Ceiling" };
        public static readonly string[] Dimmable = { "Desk Left", "Desk Right" };
        public static readonly string[] NotSelected = { "Ceiling", "Desk Left", "Desk Right" };
        /// <summary>The Hue lights that are controlled.</summary>
        public static IEnumerable<string> Selected { get { return Colors.Concat(Whites).Concat(Dimmable).Except(NotSelected); } }

        /// <summary>New lights in different states; the ID of each one is its name.</summary>
        public static List<HueLight> Lights()
        {
            var lights = new List<HueLight>
            {
                new HueLight { Name = "Desk Left", On = true, Brightness = 55 },
                new HueLight { Name = "Desk Right", On = false, Brightness = 35 },
                new HueLight { Name = "Ceiling", On = true, Brightness = 40, Mirek = 250, MirekMin = 153, MirekMax = 454 },
                new HueLight { Name = "Ambient Sim Left", On = true, Brightness = 70, X = 0.5, Y = 0.4, MirekMin = 153, MirekMax = 500 },
                new HueLight { Name = "Ambient Sim Right", On = false, Brightness = 60, X = 0.2, Y = 0.15, MirekMin = 153, MirekMax = 500 },
                new HueLight { Name = "Backlight Monitors", On = true, Brightness = 30, Mirek = 300, MirekMin = 153, MirekMax = 454 },
                new HueLight { Name = Plug, On = true }
            };
            foreach (var light in lights)
            {
                light.Id = light.Name;
                light.DeviceId = "device " + light.Name;
            }
            return lights;
        }

        public static HueRoom Room()
        {
            return new HueRoom { Id = "mancave", Name = Name, GroupedLightId = "all", Children = new HashSet<string>(Lights().Select(l => l.DeviceId)) };
        }

        /// <summary>Bridge, room, lights and Govee lamp; everything else in the settings stays.</summary>
        public static void Apply(PluginSettings settings, string address)
        {
            settings.BridgeIp = address;
            settings.BridgeId = "B1";
            settings.BridgeName = "Hue Bridge";
            settings.BridgeCertificate = "";
            settings.ProtectedKey = "x";
            settings.RoomId = Room().Id;
            settings.RoomName = Name;
            settings.WholeRoom = false;
            settings.LightIds = Selected.ToList();
            settings.PlugIds = new List<string> { Plug };
            settings.ColorExcludedIds = new List<string>();
            settings.LightMaximums = new Dictionary<string, int>();
            settings.GoveeLamps = new List<GoveeLamp> { new GoveeLamp { Id = LampId, Model = "H6008", Name = Lamp } };
        }
    }
}
