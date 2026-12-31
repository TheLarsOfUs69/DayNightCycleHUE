# Changelog

All notable changes to this project. The version is set in `src\SimDaylight\SimDaylight.csproj`.

- `0.x.0`: new functions
- `0.x.y`: corrections and texts
- `1.0.0`: first public release

To install a release, close SimHub and extract the ZIP into the SimHub folder. Settings are kept; language files you have
changed yourself are replaced, so keep a copy of them.

## [0.12.0] - 2026-12-30

### Added

- **Night glow**: the color lights show one or three colors at night instead of the white tone. With three colors, they merge into each other: start, middle and end of the night. The
  sunset glow changes directly into the first one, the last one directly into the sunrise glow.
- Each of the three colors can be replaced by **Lights off** in its color wheel, e.g. for a dark middle of the night.
- While the night glow is used, all lights that do not show it are off at night. Its brightness is the one for **Night**; at 0 %, there is no night glow.
- The bar below it has a line for each of the two changes of the color. Its **Test** shows the whole night in fast motion.
- **Copy colors by dragging**: hold a color field and drag it to another one. **Lights off** can be dragged to the other colors of the night. Escape cancels.
- The times at which the colors change are now beside the bars of all glows, for the selected sim.

### Changed

- **Interval of the commands** is now called **Command interval**, **Fade of the commands** is now called **Light transition**.
- The color fields have no border anymore and get a little brighter under the mouse.
- The bars of **Glow bias** are plain gray without a line while they have no effect.
- **Glow Start** and **Glow End** keep their times when you change the time of sunrise or sunset; until now, both moved along. Only if the sunrise or sunset would no
  longer be within the glow, the start or the end moves to the same time. The other one always stays.
- **Glow Start** can be at most as late as the sunrise or sunset, **Glow End** at least as late. The same time is allowed. If a glow was completely before or after it, its
  start or end is adjusted once.

## [0.11.1] - 2026-12-30

### Changed

- Every setting with an explanation now has an info symbol, which is smaller than before and slightly raised. The explanation appears over the symbol and over the text beside it, also
  while the setting is disabled; the symbol gets the accent color when the mouse is over one of them.
- All explanations are much shorter. Details are in the README.
- The arrow keys up and down change all times by 5 minutes; for sunrise and sunset, it was 30 minutes.
- A round symbol in front of each light shows what it is capable of: color, white tones, dimming only or on/off only. It replaces the text behind the lights.
- The list of lights in **Color Control** no longer contains lights that can only be dimmed. They follow the daylight as before.
- **Remote Control**: clearer text with more space, so that it stays in one line. Long names of assigned buttons are below it instead of being cut off.

## [0.11.0] - 2026-12-29

### Added

- **Govee lights**, alone or together with Philips Hue. They are controlled directly over Wi-Fi, without the Govee cloud, and follow brightness, colors, glow and boost like the
  Hue lights. **LAN Control** has to be switched on for each lamp in the Govee app. Tested with the H6008 (bulb); other Wi-Fi models with LAN Control should work, but are
  untested. Models with Bluetooth only are not supported. Feedback on GitHub is welcome.
- Each Govee light has a row with its state, name (the pencil changes it), **Control** (color, off during the sim, or ignore), **Dimming Intervals**, i.e. how many steps it gets while
  dimming, and a button to remove it.
- **Light Calibration**: shows the same color or white on all controlled lights, so that lights of different strength can be adjusted to each other with **Max. Brightness**. If Hue and
  Govee are used together, a slider also adapts the colors of the Govee lights.
- Property `GoveeOk`.

### Changed

- The tab **Connection & Lights** replaces **Hue Bridge & Lights**: one search finds Hue Bridges and Govee lights at the same time, a popup shows them for selection. An existing
  connection to a Hue Bridge is kept.
- The top names the system that is connected or has a problem. If one of them is not reachable, the lights of the other one are still controlled.

## [0.10.0] - 2026-12-29

### Added

- **Dawn** and **Dusk** below the times of each sim: how many minutes before sunrise it begins to get light and how many minutes after sunset it is dark. Until you
  move them, everything stays as it was.
- **Light curve smoothing** under Brightness (off, normal or strong): finds corners in the course of the brightness and rounds them. The lights only get brighter, never darker.
- **Glow bias** for the sunrise and sunset glow: when the start color changes into the end color. The slider shows the resulting course of the colors.

### Changed

- With **Night** at 0 %, the color lights now go on exactly at **Glow Start** in the morning and off at **Glow End** in the evening, even if it is still or already dark.
  Before, the glow had to wait for the daylight. All other lights only follow the daylight. The chart and both tests show it, too.
- While the sunrise, sunset or menu glow is switched off, its colors and its test are disabled, too.

## [0.9.1] - 2026-12-29

### Changed

- The day-night cycle test starts directly at 16:00; the menu and its glow are no longer part of it.

### Fixed

- Lights that were off before a drive or a test lit up in their old color for a moment, e.g. in the one of the menu glow: at the beginning, they now go on in the right
  color, and at the end, they fade out in their current one.

## [0.9.0] - 2026-12-29

### Changed

- The plugin is now called **SimDaylight**; until 0.8.2, its name was Day-Night Cycle HUE. This also applies to its files, properties and actions, e.g.
  `SimDaylight.ToggleActive`.
- Files exported by older versions can still be imported.

## [0.8.2] - 2026-12-29

### Changed

- The fields for sunrise and sunset stay closer together in a wide window, and sunset starts in the middle of the chart.
- Narrow window: time, brightness and color of the light are in a second row at the top, names and buttons of the glow colors get smaller, and the button to
  reset the colors is below the lights.
- The chart is higher and starts at the first sim of the list; the section is called **Sunrise And Sunset**.
- The switch of the color control shows **Enabled** or **Disabled**; its tooltip explains it.

### Fixed

- In a narrow window, values at the top, names of the glow colors and names of lights were partly covered; long headings and links were cut off.

## [0.8.1] - 2026-12-28

### Changed

- The buttons **Import** and **Export** have the same icons as their popups.

## [0.8.0] - 2026-12-28

### Added

- **Export** and **Import** below the list of sims. A file can contain the selected sim, timing and behavior, brightness and color control; you choose
  the sections in both directions. The sim is stored under its name in SimHub, so it works immediately on another PC.
- Before current settings are replaced, the import shows a warning and offers a backup, which can be imported again in the same way.
- Bridge, room, lights and the main switch are never exported.

## [0.7.6] - 2026-12-28

### Changed

- In a narrow window, the list of sims is above the chart and uses the whole width. It shows up to five sims and scrolls if there are more.
- The settings below the chart are called **Sunrise** and **Sunset** instead of Morning and Evening, their first field is called **Time**.
- These settings always use the whole width of the chart: the gaps between the fields grow with the window. More distance between sunrise and
  sunset if they are below each other.

### Fixed

- The times below the chart no longer overlap in a narrow window: 3, 9, 15 and 21 h are hidden if there is not enough space.
- "Connection problem" at the top is no longer cut off in a narrow window.

## [0.7.5] - 2026-12-28

### Changed

- The main switch at the top right now says **Enabled** or **Disabled**. Its tooltip explains what it does.
- Popups have a soft shadow.

### Fixed

- A time, ramp or Light Boost that has been typed also applies when changing directly to another window, e.g. the sim.
- An empty field for the IP address shows the address of the paired bridge again.

## [0.7.4] - 2026-12-27

### Changed

- **Brightness** at the top always shows the highest value of the lights that are controlled at the moment, also while a color is being chosen or tested.
- The line below no longer repeats a percentage while driving: with Light Boost, it differed from the one above.

## [0.7.3] - 2026-12-27

### Changed

- All texts now say **sim** instead of a mixture of game, simulation and sim, in English and German.

## [0.7.2] - 2026-12-27

### Added

- **Light Color** at the top: a circle in the current color of the lights, also while a color is being chosen or tested. It is empty while the plugin does
  not control the color or the lights are off.

### Changed

- **Light Now** at the top is now called **Brightness**.
- Narrow window: long names of the tabs are no longer cut off while there is enough space for all of them.
- The scroll bar ends at the same height as the content of the page.

## [0.7.1] - 2026-12-27

- First version that can be installed with a click on **Update available**. The functions are the same as in 0.7.0.

## [0.7.0] - 2026-12-27

### Added

- **Updates with a click:** a dot behind the version shows whether the plugin is up to date (green), an update is available (red) or the check has
  failed (yellow). A click on **Update available** shows what is new, downloads the update, installs it and restarts SimHub.
- License: free for noncommercial use; changing, redistributing and selling are not allowed. Streams and videos are explicitly permitted.

## [0.6.0] - 2026-12-27

### Added

- Release notes of all versions on the tab **About**. A click on a version shows or hides its notes.

### Changed

- The tab with the settings is now the first one and is called **Light & Color Settings**. Until a bridge is paired, the page opens on
  the tab **Hue Bridge & Lights**.
- The values at the top use the whole width.

## [0.5.2] - 2026-12-26

### Changed

- Lights off at night: they go on directly with the start color of the sunrise glow and off with the end color of the sunset glow,
  without a white tone in between. The glow begins and ends together with the light.
- Lights on at night: the glow merges directly into the white tone of the night.

## [0.5.1] - 2026-12-26

### Changed

- The tests of the sunrise and sunset glow include about 3 seconds of night, so that they no longer seem to break off.

## [0.5.0] - 2026-12-26

### Added

- New look of the settings page: sections as cards, switches, filled sliders and symbols. All colors follow the theme and the
  accent color selected in SimHub.
- Chart with the brightness and the color of the lights over 24 hours for every simulation. It follows every change at once.
- The current time moves through the chart while driving and during the day-night cycle test.
- Overview at the top: bridge, simulation, time and what the lights show at the moment.

### Changed

- The simulations are a list on the left; the times of the selected one are shown beside it. A gamepad symbol marks the active one.
- The tests of the sunrise and sunset glow run through the real sunrise or sunset of all controlled lights in fast motion and start again
  until they are cancelled.
- The color control of a simulation is switched with a round color button in the list.
- "Repeat switching commands" is now called "Repeat on/off commands".
- Most hints are behind info symbols.
- The bar of the day-night cycle test is always visible.

## [0.4.0] - 2026-12-25

### Added

- **Glow Start** and **Glow End** for sunrise and sunset per simulation; they move along with sunrise and sunset.
- Sunrise and sunset glow have a start and an end color. The previous color becomes the end color.

### Changed

- The color picker and the color tests work at any time, also while driving, and show a color at once.
- The test of the sunrise and sunset glow shows the whole course from the start color to the end color and back.
- The white tone stays warm during a glow, so that the change to daylight is softer.
- The white tone of the night is disabled while the lights are off at night.

## [0.3.0] - 2026-12-24

### Added

- Color control: white tones by the height of the sun, optional sunrise, sunset and menu glow, per light and per simulation.
- Color wheel with a preview and tests on the real lights.
- Light Boost for the sunrise and sunset glow.
- Separate settings for the fade of the commands and the menu transition.

### Changed

- A pause applies at once.
- The day-night cycle test cuts the night short.
- Colors and gradients of the lights are restored after the control.

## [0.2.0] - 2026-12-24

### Added

- Ramp-Up and Ramp-Down shape the morning and the evening per simulation.
- Times and ramps have a fixed format; the arrow keys change them step by step.
- Tab **About** with the version and links to GitHub.
