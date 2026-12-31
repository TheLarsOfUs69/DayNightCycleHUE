# SimDaylight – SimHub Plugin

SimHub plugin (`User.SimDaylight.dll`) that adjusts the brightness and optionally the color of Philips Hue and Govee lights to the
time of day in the running sim.

Click a picture to enlarge it in the gallery.

<table>
  <tr>
    <td><a href="https://thelarsofus69.github.io/SimDaylight/#settings"><img src="docs/screenshots/settings.png" width="165" alt="Sims and course of the day"></a></td>
    <td><a href="https://thelarsofus69.github.io/SimDaylight/#color"><img src="docs/screenshots/color.png" width="165" alt="Color control and test"></a></td>
    <td><a href="https://thelarsofus69.github.io/SimDaylight/#bridge"><img src="docs/screenshots/bridge.png" width="165" alt="Connections and lights"></a></td>
    <td><a href="https://thelarsofus69.github.io/SimDaylight/#calibration"><img src="docs/screenshots/calibration.png" width="165" alt="Light calibration"></a></td>
    <td><a href="https://thelarsofus69.github.io/SimDaylight/#about"><img src="docs/screenshots/about.png" width="165" alt="Version and release notes"></a></td>
  </tr>
  <tr>
    <td align="center">Sims and course of the day</td>
    <td align="center">Color control and test</td>
    <td align="center">Connections and lights</td>
    <td align="center">Light calibration</td>
    <td align="center">Version and release notes</td>
  </tr>
</table>

## Settings page

The top shows the connection, the active sim, its time and the current brightness (the highest one of the controlled lights) and color of the lights (an empty circle: no color control). The tab **Light & Color Settings**
lists the sims; a gamepad symbol marks the active one. The round button of an entry switches its color control, the buttons to
reset and remove it appear when the mouse points at it. For the selected sim, a chart shows brightness and color of the lights
over 24 hours: the solid line belongs to lights that can show colors, the dashed one to all others. The current time moves through the chart
while driving and during the day-night cycle test. A screen can only approximate the colors of the lights. All colors of the page
follow the theme and the accent color of SimHub. Explanations appear when the mouse is over an info symbol or the text beside it. Until lights are connected, the page opens on the tab **Connection & Lights**.

## Behavior

| Situation | Lights |
| --- | --- |
| Sim starts | the state of all lights in the sim room and of the selected Govee lights is saved, then the control begins |
| On track | follow the daylight of a cloudless summer day |
| Menu, pause, replay | adjustable idle brightness |
| Sim provides no time of day | idle brightness |
| Sim ends, plugin switched off, SimHub closed | saved state is restored |

- If SimHub crashes or the lights are not reachable, they are restored as soon as possible, at the latest at the next
  start of SimHub.
- The lights are only controlled for sims that are switched on in the list; new ones are switched off at first.
- Of the Hue lights, only the selected room, zone, group or entertainment area is touched. Its lights that are not selected are off during the control (can be switched off).
- Smart plugs and other devices without dimming are never switched unless they are selected individually. Selected ones are
  off during the control and return to their previous state afterwards.
- With **Switch on lights that are off**, lights that were off before are switched on, and lights switched off by hand while driving go on again within a minute. Without it, lights
  that are off stay off.
- Lights that were off before fade out in their current color. They keep their own brightness and color for the next time they are switched on.
- Running dynamic scenes may not continue exactly as before.

The time comes from SimHub's `GameData.TimeOfDay`. SimHub provides it for Assetto Corsa EVO, Assetto Corsa Rally,
Assetto Corsa Competizione, Le Mans Ultimate, iRacing, F1 22–26, Gran Turismo 7 and others. The original Assetto Corsa does
not provide it.

## Setup

1. Close SimHub, extract the ZIP of the latest [release](https://github.com/TheLarsOfUs69/SimDaylight/releases) into the SimHub
   folder (or see [Build](#build)), start SimHub and enable **SimDaylight** in SimHub.
2. Tab **Connection & Lights**: click **Search Devices**, select what the plugin should control and click **Connect**. For a Hue Bridge, press its round
   button within 30 seconds; if it is not found, enter its IP address. For Govee, see [Govee lights](#govee-lights).
3. Hue only: select the room, zone, group or entertainment area with all lights of the sim room. Optionally control only some of its
   lights. Groups are those created by other apps such as iConnectHue; the Hue app does not show them.
4. Tab **Light & Color Settings**: switch on your sims in the list. A click on a sim shows its times, which
   you can adjust.
5. Switch on the plugin with the switch at the top right (**Enabled**).

### Light calibration

The section **Light Calibration** on the tab **Connection & Lights** contains all controlled lights of both systems. While its switch is on, they show the same color or white with
their maximum brightness, chosen with five buttons (red, green, blue, 2700 K, 5000 K), the color wheel or the slider for white tones. Lights without colors are off while a color is
shown, and everything that is off during the sim is also off here. It also works while driving and ends when you change the tab or leave the page.

- **Max. Brightness** reduces all brightnesses of a light, including glow and boost: with 30 %, it reaches 30 % at noon and 15 % when the others have 50 %. This way, a strong bulb
  matches a weak lamp. The values always apply.
- **Govee Color Correction** is only shown if color lights of both systems are controlled: without correction, Govee lamps show colors paler than Hue lights. White tones are not affected.

Govee lamps only know whole percents, so with a low maximum, single steps may be visible during slow fades. The state before the sim
is restored unchanged.

### Govee lights

- In the Govee app, switch on **LAN Control** in the settings of each lamp. Without this switch, the lamp cannot be controlled over the network. Lamp and PC have to be in the
  same network, not in a guest network.
- Tested with the bulb **H6008**. Other Wi-Fi models with LAN Control should work, but are untested; models with Bluetooth only are not supported. Feedback is
  welcome as an [issue](https://github.com/TheLarsOfUs69/SimDaylight/issues).
- **Control** of each lamp: **Color** (follows the daylight), **Off** (off as long as the light control is active, then restored; a lamp switched on by hand meanwhile stays on) or
  **Ignore** (never switched). The pencil beside a lamp changes its name (the network interface does not know the one of the app). **Dimming Intervals**: if a lamp lags
  behind while dimming, choose **Slow**; if steps are visible, choose **Fast**. The bin at the end of a row, visible while the mouse is over it, removes the lamp.
- The lamps know no fades, so the plugin sends every step in between (5, 10 or 20 per second). As they do not confirm any command, their state is checked regularly and missed
  commands are repeated.
- White tones below 2700 K are imitated with a color. Scenes and several colors of a light strip cannot be restored after the sim, only on/off, brightness and one color.
- Only one program at a time can receive the answers of Govee lamps (UDP port 4002). If another one uses it, the plugin shows a message and tries again.

### Defaults

| Setting | Default |
| --- | --- |
| Active (per sim) | off |
| Sunrise / sunset (per sim) | 05:00 / 20:00 |
| Glow start / end at sunrise (per sim) | 30 minutes before / 60 minutes after sunrise |
| Glow start / end at sunset (per sim) | 60 minutes before / 30 minutes after sunset |
| Ramp-Up / Ramp-Down (per sim) | 1 / 1 (0 to 2) |
| Brightness day / night / idle | 100 % / 10 % / 60 % |
| Lowest visible brightness | 5 % |
| Switch off the other lights (only if not all lights are controlled) | on |
| Command interval | 5 s |
| Light transition | 5 s (at most the interval) |
| Menu transition | 2 s (0 to 10 s) |
| Switch on lights that are off | on |
| Repeat on/off commands | off (2 repetitions, 1 to 10) |
| Color control / Color (per sim) | off / on |
| White tones day / sunrise and sunset / night / idle | 5500 K / 2200 K / 2000 K / 4000 K |
| Sunrise glow / sunset glow / night glow / menu glow | off / off / off / off |
| Colors of the sunrise glow, start / end | `#6E9BFF` (cool blue) / `#FF8C69` (soft orange) |
| Colors of the sunset glow, start / end | `#FFA820` (gold) / `#FF4A14` (red) |
| Colors of the night glow, start / middle / end | `#2828FF` (blue) / `#8C28FF` (violet) / `#2828FF` (blue) |
| Light Boost (per glow) | off, 2.0 (1.0 to 10.0) |

A sim is added with the default times as soon as it is selected in SimHub for the first time.

### Export and import

**Export** below the list of sims saves the selected sim and, if chosen, the sections **Timing And Behavior**, **Brightness** and **Color Control** to a
JSON file. **Import** shows the sections of a file; only the selected ones are applied. The three global sections apply to all sims. If current settings would be
replaced, a backup is offered: it contains all three global sections and the sim and is imported in the same way. If the backup is canceled or fails, nothing
is imported. A file is checked completely before anything is changed; values outside of the limits are corrected.

The sim is stored with its code in SimHub (e.g. `AssettoCorsaEVO`). If it is not in the list yet, it is added. Its switches are imported, too. Connections, room, lights
(including the selection for the color control) and the main switch are never part of a file.

### Timing

| Setting | Applies to |
| --- | --- |
| Command interval | distance of the commands while driving |
| Light transition | fade of each of these commands; as long as the interval, the light changes without a pause |
| Menu transition | everything else: menu, pause, replay, start and end of the control, switching the color control |

The light transition cannot be longer than the interval, as the next command would cut it short. The menu transition does not
depend on the interval; when it is finished on track, the interval starts again. A new command replaces a running fade. If the
sim reports a pause, the transition therefore starts at once; missing data is ignored for a second. Commands for the whole
room keep a distance of one second.

### Lights that miss a command

If lights or plugs sometimes do not go on or off, **Repeat on/off commands** sends every switching command again, about every
2 seconds, also when the previous state is restored. A new switching command replaces outstanding repetitions. When SimHub
closes, only a few seconds remain for them. Dimming commands are not repeated. During the repetitions, switching by hand is overridden, and some lights may flicker briefly.
Govee lights do not need this, as they are always checked.

In the fields of a sim, the arrow keys up and down change a time by 5 minutes and a ramp by 0.1; this applies immediately. Typed values
apply with Enter or when leaving the field.

### Course of the day

The height of the sun follows from sunrise and sunset (60 degrees at noon), the brightness from the light of a clear sky as
the eye perceives it. With the default times and 0 % at night: 100 % at 12:30, about 85 % at 16:00, 50 % at 19:00 and 20 % at
sunset. It is dark about 45 minutes after sunset.

**Dawn** and **Dusk** set per sim how many minutes before sunrise it begins to get light and how many minutes after sunset it is dark (5 to 120). They only stretch
or compress the light between sunset and sunrise, the day stays the same. At first, both follow from the length of the day; resetting the sim restores this. In a
night too short for the set times, each of them gets at most half of it.

**Ramp-Up** and **Ramp-Down** adjust this per sim: with higher values it gets bright more quickly in the morning and dark
more quickly in the evening, with lower values more slowly. The daylight (0 to 1) is raised to the power of 2^(1 - Ramp-Up) or
2^(Ramp-Down - 1). Noon and the time at which the lights go on and off stay the same.

Many lamps cannot get darker than a few percent. With **night at 0 %**, the curve therefore ends at the **lowest visible
brightness**, and then the lamps are switched off together (color lights with a glow later, see below). The last step remains visible, as the lamps cannot get darker.

**Light curve smoothing** (off, normal or strong, for all sims) finds corners in the course of the brightness, e.g. where a light boost begins or ends, and rounds them. Up to
15 (normal) or 25 minutes (strong) on both sides of a corner get brighter, never darker and never above the highest brightness set; the rest of the course and the times at
which the lights go on and off stay the same. Color lights and all others are smoothed separately. The chart shows the result.

### Color control

With the switch in **Color Control**, the lights also change their color. The colors apply to all sims; the round color
button of each sim determines whether it uses them. Without color control, no color commands are sent: the lights keep
the color they have.

The bridge reports what a Hue light is capable of; a round symbol in front of its name shows it in all lists. Govee lights are always treated as color lights. The list in **Color Control**
only contains lights with colors or white tones; those without a checkmark are only dimmed.

| Type | Symbol | Behavior |
| --- | --- | --- |
| Color | color wheel | white tones and glow |
| White tones | from warm to cool white | white tones within the range of the light, no glow |
| Dimming only | from black to warm white | brightness only |
| On/off only | half black, half warm white | does not follow the daylight, can only be switched |

- The white tone follows the height of the sun: night at -6 degrees, sunrise and sunset at 0, day from 20 degrees on. The ramps
  only change the brightness. While a sunrise or sunset glow is switched on, the way to the white of the day begins at the end of the
  sunrise glow and the way back ends at the start of the sunset glow. On its other side, the glow merges directly into the white of
  the night; the white tone changes in the middle of the glow, hidden behind the color. The white of the night only has an effect if the brightness at night is above 0 %.
- The optional **sunrise and sunset glow** is shown between **Glow Start** and **Glow End** of the sim and has two colors.
  It fades in with the start color during the first quarter, changes gradually into the end color during the next two and fades out
  during the last one, so that each color gets half of the time. **Glow bias** moves the change of the color (20 to 80 % of the glow); its bar shows the
  resulting course. The part that gets shorter also fades more quickly, so that both colors are always fully reached. The sunrise or sunset is always within its glow: the start is
  at most as late, the end at least as late. If you move the sunrise or sunset, the glow keeps its times; only a start or end that would no longer fit moves to the same time.
- If the lights are off at night, the color lights go on at **Glow Start** in the morning, directly with the start color and at the lowest visible
  brightness, and off at **Glow End** in the evening, with the end color. If it is already light at **Glow Start** or still light at **Glow End**, they go on and off
  with the daylight. All other lights only follow the daylight.
- While a color is being chosen, the selected color lights show it steadily and at once, even during a sim or a test; the other lights keep following it.
- The edge of the color wheel corresponds to the strongest colors of current Hue lights (gamut C), which a screen cannot show. Lights
  that are capable of less show the nearest color.
- **Copy a color**: hold a color field and drag it to another one; a circle with the color follows the mouse and the target gets a frame. It is copied when the button is released. Beside a
  field or with Escape, nothing changes. **Lights off** can only be dragged to the other colors of the night, all other fields are pale meanwhile. Fields of a glow that is switched off do not take part.
- The optional **night glow** replaces the white tone of the night on the color lights. All other lights are off at night while it is used. It lasts from the end of the sunset
  glow to the start of the sunrise glow and changes directly into their colors; without one of them, it begins or ends with the darkness. Its brightness is the one for **Night**; at
  0 %, there is no night glow.
  - The two sides at the end of the row, with one field and with three fields, choose one color or three colors with a transition. With three, the first one is shown at the beginning, the second one in the middle and the third one at the end of the night. With one, it is the
    same all night; the other two are kept.
  - **Lights off** in the color wheel of one of the three colors makes this part of the night dark. The lights fade out in the last color and in again in the next one.
  - The two lines on its bar are the changes between the colors. Each one is moved on its own and stops before the other one. They are saved as a share of the night, as they apply to all
    sims; the times beside the bar are those of the selected sim.
- The times beside **Glow bias** show for the selected sim when the colors have changed halfway.
- The optional **menu glow** replaces the white tone in the menu, during a pause and in a replay.
- **Light Boost** multiplies the calculated brightness of the lights that show the glow; 1.0 changes nothing. It fades in and out
  with the glow and never exceeds the brightness of the day. The other lights and the times at which
  the lights go on and off do not depend on it. From about 2.0 on, the lights may get brighter again for a moment before sunset; the
  light curve smoothing makes this gentler.
- **Test** beside the sunrise and sunset glow lets all controlled lights run through sunrise or sunset of the active sim in fast
  motion (8 minutes per second), with the set brightness, colors and boost. The range covers 30 minutes of
  daylight beyond the glow and about 3 seconds of night, in which the lights stay dark or at the brightness of the night. It starts again and again until it is
  cancelled or the settings page is left, also during a sim. It is only available while the glow is switched on; the course without it is
  shown by the day-night cycle test.
- **Test** beside the night glow shows the whole night in a loop, with 30 minutes before and after it, in at most 30 seconds.
- **Test** beside the menu glow shows its color steadily on the selected color lights, with the brightness for menu, pause and replay.
- Afterwards, the lights get their previous colors back. Gradient lights show a single color during the control; their gradient is
  restored. Dynamic effects such as a candle are not restored.

## Day-night cycle test

The button on the tab **Light & Color Settings** checks the settings with the real lights, without a sim: 24 hours in
fast motion (8 minutes per second), starting at 16:00, and finally the previous state of the lights. The menu is not part of it. After 5 seconds of
night, the clock jumps to the beginning of dawn or of its glow; with the default times, the test takes a little more than 2 minutes. It uses the times of the active sim;
changes apply immediately. Only the interval is fixed: one command per second, longer for many individually selected lights.
The test does not depend on the main switch or the switch of the sim and ends when a sim starts.

The tab **About** shows the installed version, links to this project and the release notes of all versions (the changelog, built into the plugin).

## Updates

The dot behind the version at the top shows the result of the last check:

| Dot | Meaning |
| --- | --- |
| green | the plugin is up to date |
| red, **Update available** | a click shows the release notes of all newer versions; **OK** downloads the update |
| yellow, **Update check failed** | a click checks again; the reason is in the tooltip |

- The plugin checks when SimHub starts and then once a day (every hour while it fails). Without a click, nothing is downloaded or changed.
- The download is only accepted if its checksum matches the one of GitHub and the ZIP contains the expected version. After a last message, the plugin
  replaces its files and restarts SimHub, also while a sim is running.
- The previous DLL stays as `User.SimDaylight.dll.previous` in the SimHub folder. To go back, close SimHub and rename it.
- Language files are replaced, too. Files with your own changes are kept as `....resx.own-<version>`.

## Remote control (Stream Deck and buttons)

Assign a button to `SimDaylight.ToggleActive` on the tab **Light & Color Settings** or in SimHub under **Controls and events**.

| Action | Effect |
| --- | --- |
| `SimDaylight.ToggleActive` | switches the control on or off |
| `SimDaylight.Enable`, `SimDaylight.Disable` | switches it on, switches it off |

| Property (`SimDaylight.*`) | Meaning |
| --- | --- |
| `Enabled` | main switch, e.g. for the state of a Stream Deck button |
| `SimulationEnabled` | the active sim is switched on in the list |
| `Controlling` | the lights are currently controlled |
| `Mode` | `NoGame`, `Idle`, `NoTime` or `Driving` |
| `TestRunning` | the day-night cycle test or a sunrise or sunset test is running |
| `BridgeOk` | Hue Bridge paired and without an error |
| `GoveeOk` | at least one of the selected Govee lights is reachable |
| `TargetBrightness` | brightness last sent in %, without glow in the dark and Light Boost |
| `SimTime`, `Sunrise`, `Sunset` | times of the active sim (HH:mm) |

## Data and security

Files in `SimHub\PluginsData\Common\`:

| File | Content |
| --- | --- |
| `SimDaylight.Settings.json` | settings |
| `SimDaylight.LightState.json`, `SimDaylight.GoveeState.json` | saved state of the Hue and Govee lights, only exist during the control |

- The access key of the bridge is encrypted for the Windows user and never logged.
- The certificate of the bridge is remembered when pairing and checked on every connection.
- The local interface of Govee has neither access data nor encryption; every device in the network can control the lamps.
- All commands to the lights stay in the local network. The search asks `discovery.meethue.com` if no bridge is found locally, and the check for updates
  asks `api.github.com`. It sends nothing but the name and version of the plugin.

## Languages

The plugin follows the language of SimHub. The language files are in `SimHub\Languages\`:
`User.SimDaylight.resx` (English) and `User.SimDaylight.de-DE.resx` (German). Further languages can be added as
`User.SimDaylight.<culture code>.resx`; texts that are missing or empty there appear in English.

Existing files are only replaced by an update. `tools\install.ps1 -UpdateLanguages` replaces them, too.

## Build

Requirements: .NET SDK and an installed SimHub.

| Script | Purpose |
| --- | --- |
| `tools\build.ps1` | builds the plugin and the tests |
| `tools\test.ps1` | builds and runs all tests with a simulated bridge and simulated Govee lamps; SimHub is not changed. What has already passed with exactly this source is skipped. `-Only LogicTest` or `-Only Night,Drag` runs only a test program or areas of the UI test, `-Force` runs everything again |
| `tools\install.ps1` | saves the settings in `backup`, installs the built plugin, restarts SimHub (even while a sim is running) and waits until the plugin runs |
| `tools\screenshots.ps1` | replaces the pictures at the top of this page, with the settings of this PC, invented lights and a simulated drive |
| `tools\gallery.ps1` | creates the gallery `docs\index.html` (GitHub Pages) from the pictures at the top of this page and links them to it; called by `screenshots.ps1` |
| `tools\release.ps1` | checks everything, then pushes the committed state and publishes the tested DLL as a GitHub release with a ZIP; `-CheckOnly` publishes nothing |

Example: `powershell -ExecutionPolicy Bypass -File tools\test.ps1`

| Source file | Purpose |
| --- | --- |
| `SimDaylight.cs` | entry point, settings, properties and actions |
| `Daylight.cs` | daylight curve and detection of the situation |
| `LightColor.cs` | color of the light by the height of the sun, color conversions |
| `SettingsFile.cs`, `TransferDialog.xaml` | exported files, popups of export and import |
| `LightTest.cs`, `NightTest.cs`, `CycleTest.cs` | simulated time for the sunrise and sunset test, the night test and the day-night cycle test |
| `NightGlow.cs` | colors and darkness of the night |
| `SettingsControl.ColorDrag.cs` | copies a color by dragging it to another field |
| `LightController.cs`, `LightFrame.cs` | common part of the control: situation, tests, what the lights should show |
| `Hue\HueOutput.cs`, `Govee\GoveeOutput.cs` | save, control and restore the lights of one system, each in its own loop |
| `Hue\HueClient.cs`, `Hue\HueDiscovery.cs` | Hue API v2 (light groups: old API), search for the bridge |
| `Govee\GoveeClient.cs`, `Govee\GoveeHub.cs`, `Govee\GoveeColor.cs` | local interface of Govee, one shared connection with search, colors |
| `DeviceDialog.xaml(.cs)`, `SettingsControl.Connection.cs`, `RoomLightsPanel.cs`, `LampRow.cs` | popup of the search, tab with the connections |
| `SettingsControl.xaml(.cs)`, `ColumnsPanel.cs`, `HintText.cs`, `StepBox.cs`, `ColorWheel.cs` | settings page, sections side by side, texts with an info symbol, fields with a fixed format, color picker |
| `Theme.xaml`, `Card.cs`, `DayChart.cs` | look of the page, sections, chart over 24 hours with the marker |
| `Models.cs`, `SimulationNames.cs`, `Localization.cs` | settings, readable names, languages |
| `Updates.cs`, `UpdateMark.cs`, `UpdateDialog.xaml(.cs)` | check, download and installation of updates, dot behind the version, popups |
| `ReleaseNotes.cs` | reads the changelog for the tab **About** and the update |

## License

Free for noncommercial use under the [PolyForm Strict License 1.0.0](LICENSE.md), plus an additional permission for streams and videos. Changing,
redistributing and selling the plugin are not allowed. The source code is public so that everyone can see what the plugin does.
