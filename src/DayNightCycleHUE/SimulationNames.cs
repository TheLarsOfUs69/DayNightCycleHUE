using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace User.DayNightCycleHuePlugin
{
    /// <summary>Readable names for the simulation codes used by SimHub.</summary>
    public static class SimulationNames
    {
        // Only codes whose name cannot be derived by splitting them into words.
        private static readonly Dictionary<string, string> Known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "LMU", "Le Mans Ultimate" },
            { "IRacing", "iRacing" },
            { "FM7", "Forza Motorsport 7" },
            { "FM8", "Forza Motorsport" },
            { "FH4", "Forza Horizon 4" },
            { "FH5", "Forza Horizon 5" },
            { "RRRE", "RaceRoom Racing Experience" },
            { "RFactor1", "rFactor" },
            { "RFactor2", "rFactor 2" },
            { "PCars", "Project CARS" },
            { "PCars2", "Project CARS 2" },
            { "BeamNgDrive", "BeamNG.drive" },
            { "ETS2", "Euro Truck Simulator 2" },
            { "ATS", "American Truck Simulator" },
            { "LFS", "Live for Speed" }
        };

        public static string DisplayName(string code)
        {
            code = (code ?? "").Trim();
            string name;
            if (Known.TryGetValue(code, out name)) { return name; }
            // "F12024" -> "F1 2024"; "AssettoCorsaEVO" -> "Assetto Corsa EVO"; "Automobilista2" -> "Automobilista 2"
            name = Regex.Replace(code, @"^F1(?=20\d\d$)", "F1 ");
            return Regex.Replace(name, @"(?<=[a-z])(?=[A-Z0-9])|(?<=[A-Z])(?=[A-Z][a-z])", " ");
        }
    }
}
