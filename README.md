# Day-Night Cycle HUE – SimHub Plugin

SimHub plugin (`User.DayNightCycleHUE.dll`) that adjusts the brightness of Philips Hue lights to the time of day in the
running simulation.

## Behavior

| Situation | Lights |
| --- | --- |
| Game starts | the state of all lights in the sim room is saved, then the control begins |
| On track | follow the daylight of a cloudless summer day |
| Menu, pause, replay | adjustable idle brightness |
| Simulation provides no time of day | idle brightness |
| Game ends, plugin switched off, SimHub closed | saved state is restored |

- If SimHub crashes or the bridge is not reachable, the lights are restored as soon as possible, at the latest at the next
  start of SimHub.
- The lights are only controlled for simulations that are switched on in the list; new ones are switched off at first.
- Only the selected room, zone, group or entertainment area is touched. Its lights that are not selected are off during the control (can be switched off).
- Smart plugs and other devices without dimming are never switched unless they are selected individually. Selected ones are
  off during the control and return to their previous state afterwards.
- Running dynamic scenes may not continue exactly as before.

The time comes from SimHub's `GameData.TimeOfDay`. SimHub provides it for Assetto Corsa EVO, Assetto Corsa Rally,
Assetto Corsa Competizione, Le Mans Ultimate, iRacing, F1 22–26, Gran Turismo 7 and others. The original Assetto Corsa does
not provide it.

## Setup

1. Install the plugin (see [Build](#build)) and enable **Day-Night Cycle HUE** in SimHub.
2. Tab **Hue Bridge & Lights**: search for the bridge or enter its IP address, click **Pair** and press the round button on
   the bridge within 30 seconds.
3. Select the room, zone, group or entertainment area with all lights of the sim room. Optionally control only some of its
   lights. Groups are those created by other apps such as iConnectHue; the Hue app does not show them.
4. Tab **Time Of Day & Behavior**: switch on your simulations and adjust their times.
5. Switch on **Control lights**.

| Setting | Default |
| --- | --- |
| Active (per simulation) | off |
| Sunrise / sunset (per simulation) | 05:00 / 20:00 |
| Ramp-Up / Ramp-Down (per simulation) | 1 / 1 (0 to 2) |
| Brightness day / night / idle | 100 % / 10 % / 60 % |
| Lowest visible brightness | 5 % |
| Switch off the other lights (only if not all lights are controlled) | on |
| Interval of the commands | 5 s |
| Fade when the state changes | 2 s |
| Switch on lights that are off | on |
| Repeat switching commands | off (2 additional commands, 1 to 10) |

A simulation is added with the default times as soon as it is selected in SimHub for the first time.

### Lights that miss a command

If lights or plugs sometimes do not go on or off, **Repeat switching commands** sends every switching command again, about every
2 seconds, also when the previous state is restored. A new switching command replaces outstanding repetitions. When SimHub
closes, only a few seconds remain for them. Dimming commands are not repeated.

In the list, the arrow keys up and down change a time by 30 minutes and a ramp by 0.1; this applies immediately. Typed values
apply with Enter or when leaving the field.

### Course of the day

The height of the sun follows from sunrise and sunset (60 degrees at noon), the brightness from the light of a clear sky as
the eye perceives it. With the default times and 0 % at night: 100 % at 12:30, about 85 % at 16:00, 50 % at 19:00 and 20 % at
sunset. It is dark about 45 minutes after sunset.

**Ramp-Up** and **Ramp-Down** adjust this per simulation: with higher values it gets bright more quickly in the morning and dark
more quickly in the evening, with lower values more slowly. The daylight (0 to 1) is raised to the power of 2^(1 - Ramp-Up) or
2^(Ramp-Down - 1). Noon and the time at which the lights go on and off stay the same.

Many lamps cannot get darker than a few percent. With **night at 0 %**, the curve therefore ends at the **lowest visible
brightness**, and then the lamps are switched off together. The last step remains visible, as the lamps cannot get darker.

## Day-night cycle test

The button on the second tab checks the settings with the real lights, without a game: 3 seconds of idle brightness, start at
16:00, then 24 hours in 3 minutes, and finally the previous state of the lights. It uses the times of the active simulation;
changes apply immediately. Only the interval is fixed: one command per second, longer for many individually selected lights.
The test does not depend on the main switch or the switch of the simulation and ends when a game starts.

The tab **About** shows the installed version and links to this project.

## Remote control (Stream Deck and buttons)

Assign a button to `DayNightCycleHUE.ToggleActive` on the second tab or in SimHub under **Controls and events**.

| Action | Effect |
| --- | --- |
| `DayNightCycleHUE.ToggleActive` | switches the control on or off |
| `DayNightCycleHUE.Enable`, `DayNightCycleHUE.Disable` | switches it on, switches it off |

| Property (`DayNightCycleHUE.*`) | Meaning |
| --- | --- |
| `Enabled` | main switch, e.g. for the state of a Stream Deck button |
| `SimulationEnabled` | the active simulation is switched on in the list |
| `Controlling` | the lights are currently controlled |
| `Mode` | `NoGame`, `Idle`, `NoTime` or `Driving` |
| `TestRunning` | the day-night cycle test is running |
| `BridgeOk` | paired and without an error |
| `TargetBrightness` | brightness last sent in % |
| `SimTime`, `Sunrise`, `Sunset` | times of the active simulation (HH:mm) |

## Data and security

Files in `SimHub\PluginsData\Common\`:

| File | Content |
| --- | --- |
| `DayNightCycleHUE.Settings.json` | settings |
| `DayNightCycleHUE.LightState.json` | saved state of the lights, only exists during the control |

- The access key of the bridge is encrypted for the Windows user and never logged.
- The certificate of the bridge is remembered when pairing and checked on every connection.
- All commands stay in the local network. Only the search asks `discovery.meethue.com` if no bridge is found locally.

## Languages

The plugin follows the language of SimHub. The language files are in `SimHub\Languages\`:
`User.DayNightCycleHUE.resx` (English) and `User.DayNightCycleHUE.de-DE.resx` (German). Further languages can be added as
`User.DayNightCycleHUE.<culture code>.resx`; texts that are missing or empty there appear in English.

Existing files are not overwritten by the plugin. `tools\install.ps1 -UpdateLanguages` replaces them.

## Build

Requirements: .NET SDK and an installed SimHub.

| Script | Purpose |
| --- | --- |
| `tools\build.ps1` | builds the plugin |
| `tools\test.ps1` | builds and runs all tests with a simulated bridge; SimHub is not changed |
| `tools\install.ps1` | installs the built plugin and restarts SimHub (only if no sim is running) |

Example: `powershell -ExecutionPolicy Bypass -File tools\test.ps1`

| Source file | Purpose |
| --- | --- |
| `DayNightCycleHUE.cs` | entry point, settings, properties and actions |
| `Daylight.cs` | daylight curve and detection of the situation |
| `CycleTest.cs` | simulated race for the day-night cycle test |
| `LightController.cs` | saves, controls and restores the lights |
| `Hue\HueClient.cs`, `Hue\HueDiscovery.cs` | Hue API v2 (light groups: old API), search for the bridge |
| `SettingsControl.xaml(.cs)`, `ColumnsPanel.cs`, `StepBox.cs` | settings page, sections side by side, fields with a fixed format |
| `Models.cs`, `SimulationNames.cs`, `Localization.cs` | settings, readable names, languages |
