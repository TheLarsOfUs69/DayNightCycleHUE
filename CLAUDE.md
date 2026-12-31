# Project rules

- The leading language is English: code, comments, log messages, scripts, commit messages and README.
- No visible text in code or XAML. All UI texts are in `src/SimDaylight/Localization`:
  - `User.SimDaylight.resx`: English, leading
  - `User.SimDaylight.de-DE.resx`: German, informal address ("du")
- With every change to a UI text, update both files in the same commit (same keys, order and placeholders).
  `tools/test.ps1` checks this, including missing and unused keys.
- English headings in the UI (tabs, sections, columns) start every word with a capital letter; German follows its spelling rules.
- UI texts always say "sim" / "sims" (German "die Sim" / "Sims"), never game, simulation or Spiel (decided by the user, checked by a test).
- The name is `SimDaylight` everywhere: displayed name, class, properties, actions, files and repository (namespace `User.SimDaylightPlugin`, as it must
  differ from the class). It must stay: SimHub, the saved settings and assigned buttons depend on it. Until 0.8.2, the plugin was called
  `DayNightCycleHUE`; never create a repository with this name again, as it would end the redirects of GitHub.
- The version is maintained only in `SimDaylight.csproj` (shown on the tab "About"). Raise it once per push that changes the
  plugin: middle number for new functions, last number for corrections and texts; 1.0.0 is the first public release.
- Every release gets new screenshots in the README: run `tools/screenshots.ps1` after raising the version, look at all five pictures (settings, color, connections, calibration, about; the one of the calibration is always included, decided by the user) and commit them with
  the version; `tools/release.ps1` checks this. They replace the old ones, no archive (decided by the user). They show the real settings of the
  sims in English, but the invented room "Mancave" (`tests/LogicTest/TestRoom.cs`, names and selection decided by the user, also used by the tests): never show real names or addresses there. "los+" includes them, but ask before
  uploading if something private is visible.
- A click on a picture of the README opens the gallery `docs\index.html` (GitHub Pages, `https://thelarsofus69.github.io/SimDaylight/`, approved by the user).
  `tools/gallery.ps1` creates it, called by `tools/screenshots.ps1`; never edit it by hand. Everything in `docs` is public there.
- Every new version gets a section in `CHANGELOG.md` (English) and a GitHub release: when the user approves the upload, commit
  and run `tools/release.ps1`: it checks everything first, then pushes and releases. No release if only notes, tests or tools have changed. Never change a published version or tag.
- The language follows SimHub; there is no manual option. Texts missing in a language file appear in English.
- While working and before installing, run only the affected tests: `tools/test.ps1 -Only LogicTest` or areas of the UI test (`-Only Night,Drag`, names in `Areas` of `tests/UiTest/Program.cs`). Run all of them once
  with `tools/test.ps1` before a commit; what has already passed with exactly this source is skipped, also by `tools/release.ps1`.
- Tests never wait for a fixed time: `Pump` for everything pending, `Tick` for the regular update of the page, `WaitFor` for another thread, `Wait` only for animations. Every area opens its own page
  and must also pass alone. A new setting needs a value in the test "Export and import". After shortening tests, build in errors on purpose and check that they are found.
- The DLL does not contain the number of the commit: the tested, the installed and the published DLL are the same file. Keep it that way. Never install into SimHub without being asked, as it restarts SimHub.
  A running sim is no reason to wait (decided by the user).
- SimHub runs with administrator rights here. Close and start it only elevated (`-Verb RunAs`), as `tools/install.ps1` does;
  no Windows prompt appears on the user's PC (UAC is set to "never notify"), so do not announce one, only that SimHub restarts. Copying files to the SimHub folder does not need these rights.
- Never log or commit the application key of the bridge or its address. Paths of the old API contain the key: always pass a
  `label` to `HueClient.SendAsync` for them.
- Lights outside of the selected room must never be switched, nor devices without dimming (smart plugs) unless selected individually.
- Only dimmable lights can follow the daylight.
- Send "on" only to lights that are off: a Paulmann LED strip on the user's bridge pumped when every dimming step contained it (confirmed).
  The only exception is the option "Repeat on/off commands", which is off by default.
- The user decided: all lights that follow the daylight switch together, no color effect to hide the last step before switching off. Only the glow switches the color
  lights on earlier and off later (`IsColorOff`); lights without colors never take part in it, as they would falsify its color.

## Updates and publication

- The repository is public: never commit private data (real addresses, keys, names of lights or rooms, also not in the
  screenshots of the README). License: PolyForm Strict 1.0.0 with an
  additional permission for streams and videos (decided by the user: nobody may change, redistribute or sell the plugin).
- The update reads the releases of this repository. It needs the tag `v<version>`, exactly one ZIP and the structure made by `tools/release.ps1`; changing
  one of them breaks the update for everyone who has an older version.
- The update works at any time, also while driving (decided by the user: whoever clicks knows what they are doing).
- The restart uses the method `Exit` of the main window of SimHub, which is not an official interface. If it is missing, the user is asked to restart.

## Look of the settings page

- Styleguide: based on version 1.19.0 of `C:\Users\Lars\DEV\simhub-styleguide`, whose first version was made from this plugin. Only here: chart, round
  color button (`ColorDot`), `StepBox`, `NightBiasSlider`, `DarkField`, the text instead of a slider and the times beside the bars of the glows (not in the styleguide yet, the user decides); `GradientSlider` is `BiasSlider` with the real course of the glow (style `Bias`); `SelectionList` and `SelectionItem` are called `SimulationList` and
  `SimulationItem`, `FieldGroupsPanel` is `SunGroupsPanel`, `ChoiceDialog` is `TransferDialog`, `DeviceRow` is `LampRow`, `ThreePartsPanel` is `RoomLightsPanel`; `ColorWheel` uses `ColorMath`, `StateDot` and `KelvinUpright` are bound to the states of this plugin. Not copied, as nothing here needs them: tables (`WideTable`, `SideBar`), number fields, collapsible cards, `EntryRow`, `SubRow`, `FieldHead`,
  `FieldOverride`, `HeadReset`, `EmptyInput` (`StepBox` can never be empty and applies its input itself).
  With every change of the look, ask the user whether it is also added to the styleguide.
- Tooltips (decided by the user, also in the styleguide): an explanation (`*_Hint`) appears over the text of a setting and the info symbol behind it as one area (`HintText`, for
  switches `HintRow`), also if it is disabled, never over sliders and fields. Controls without a text (test buttons, color fields, symbols) keep a short `*_Tooltip`, no heading is
  added for them. "Sunrise" and "Sunset" explain their four fields together. Checked by tests.
- Info symbol (chosen by the user from drafts, also in the styleguide): circle of 9 drawn as lines, 3 behind the text and halfway between the top of the line and the top of the capital
  letters (`HintText.SymbolTop`), accent color while the mouse is over text or symbol. For several lines, it is at the first one; alone behind the choices of a lamp, it is centered.
- Symbols of the lights (`KindDot`, approved by the user from a preview, also in the styleguide): 18 like the check mark, in front of the name in all lists (Hue: behind the check mark, Govee: behind the dot, calibration),
  with a short tooltip and no text. Color = color wheel, white tones = warm to cool, dimming only = black to 2700 K, on/off only = both halves without a transition. Govee is always color.
- The lights in "Color Control" are only those with colors or white tones (decided by the user); the calibration has all controlled ones.
- Tooltips are short (at most 135 characters per line, checked by a test): nothing that can be seen or found by trying, no arrow keys, no limits or steps. Details belong in the README.
- The arrow keys change all times by 5 minutes, ramps and boost by 0.1 (decided by the user).
- Order of the tabs: the settings first, as the bridge is only set up once; without a paired bridge, its tab opens first (decided by the user, only
  for this plugin, not for the styleguide).
- The release notes on the tab "About" are the embedded `CHANGELOG.md`: write it for users. It is not translated.
- All styles are in `Theme.xaml`. Colors come only from the theme of SimHub (`BlackBrush` = text, `WhiteBrush` = background,
  `AccentColorBrush`), tints from the opacity. No fixed colors except status colors and those of the lights.
- Decided by the user: active tab filled with the accent color and exactly as high as the bar, very subtle tint of the cards, sliders filled up
  to the thumb, subtle gradient on buttons, version behind the title, list of simulations never higher than the details beside it.
- Narrow window (decided by the user, also in the styleguide): if the details would have less than 340 beside the list, `ListDetailsPanel` puts
  the list above them with the whole width and at most five entries. The chart hides 3, 9, 15 and 21 h if the times would be too close.
- Settings for sunrise and sunset (`SunGroupsPanel`, decided by the user, also in the styleguide): the fields keep
  their size, the gaps between them grow from 10 to 30 and the one before sunset from 25 to 50. If the chart is wide enough, sunset starts in its middle
  (12:00) and only this gap grows on. If the smallest gaps do not fit, sunset is below sunrise with gaps of 30.
- Beside the list, the area of the chart (191 high) starts exactly at the first entry, so that the names of the glow are beside the heading of the card. Decided
  by the user, only here, never in the styleguide: nothing is at the right end of this heading. It must end before the chart in every language, hence the
  short "Sonnenauf- und -untergang". Below the list, the area is 165 high with room for the names.
- Smallest width for all tests of the UI: 412 for the page (a card is 366 wide), as in the SimHub window of the user. Tests of widths use few, well-chosen
  widths (five in `CheckNarrow`, decided by the user), not small steps.
- Narrow window (decided by the user, also in the styleguide except for `GlowGrid`): `StatusPanel` moves time, brightness and color into a second row if the distances
  would be less than 10. `GlowGrid` first shortens the names ("Sunrise..." must stay readable), then the test buttons and gaps, then the colors; the headings
  "Start", "End" and "Light Boost" always stay. The name of the bias moves to the left instead of getting shorter. A test button too narrow for "Cancel" shows a cross. Beside the white tones, the glow is never narrower than 438
  (`MinSecondWidth`). `ContentButtonPanel` puts the reset button below the lights. Headings of cards and links (`ShortText`) end with "..." and have a
  tooltip then; info symbol and switch stay visible.
- "Remote Control" (`ActionEditor`, decided by the user, also in the styleguide): SimHub's own editor, but the text gets the width it needs (at most 60 %) instead of always 40 %. Assigned buttons that would be cut off beside it are below it.
- The switch of the color control shows "Enabled" / "Disabled", its former text is the tooltip (decided by the user, only here, not in the styleguide).
- Status card: the values are left-aligned below their titles, only the circle of the light color is centered. It is as big as `ColorDot` and empty if the
  plugin does not control the color (decided by the user, only here, not in the styleguide). No column may depend on a value, so that nothing moves.
- The main switch has the text "Enabled" / "Disabled" (German "Aktiv" / "Inaktiv") beside it, unlike the styleguide (decided by the user, only here).
- "Brightness" at the top is the highest value of the lights controlled at the moment (decided by the user); the property `TargetBrightness` stays without boost.
- The marker is only shown for the simulation the time belongs to. Its line is dark on bright and bright on dark backgrounds, separately above
  and below the curve; the point keeps the color of the light and has a white and a dark ring (decided by the user). Bar and placeholders of the test are always visible.
- Entries of the simulation list: switch and round color button always visible, reset and remove only while the mouse is over them.
  No title above the chart; the list shows which simulation is selected.
- Check the screenshots of `tools/test.ps1` in `tests/UiTest/bin/shots` after every change, also light theme and narrow window.

## Export and import

- `SettingsFile` has a fixed list of the exported values: a new setting on the tab "Light & Color Settings" must be added there (checked by a test). Never export
  the bridge, its key, the room, lights or the main switch.
- Files of older versions must stay readable, also those with the former name `DayNightCycleHUE` (until 0.8.2). Raise `Format` only if older versions of the plugin would misunderstand a new file.
- Decided by the user: sections are chosen in both directions, at first only the sim; the backup is ticked, contains all global sections and the existing sim,
  and nothing is imported unless it has been written. Buttons below the list, `TransferDialog` and the icons are also in the styleguide.

## Govee

- Common part (`LightController`, `LightFrame`) plus one output with its own loop per system: a system that is not reachable never holds up the other one. A test only fails if
  no system in use works. Hue alone must behave exactly as before Govee.
- Local interface only, never the cloud. Protocol and test results with two H6008 are in `C:\Users\Lars\DEV\DayNightCycleHUE-Govee\GOVEE.md` (only a source, never merge or install it).
- `brightness` and `colorwc` switch on a light that is off (confirmed): send nothing to a light that has to stay off. Order when going on: brightness, 100 ms later the color,
  then `turn` (confirmed: no flash). Dim down before switching off.
- Commands are not confirmed: check with `devStatus`, repeat a few times at most (`MaxCorrections`). One light did not go off once (confirmed).
- White below 2700 K is imitated with the color of a black body, not with `ColorMath.ToRgb` (tested by the user, looks better).
- Port 4002 is opened by `GoveeHub` only while lamps are connected or searched; only one program can use it. Never log addresses or whole IDs (`GoveeLamp.Shorten`).
- Speed per lamp: 5, 10 or 20 steps per second, default 10 (decided by the user). Lamps, connections and speeds are never exported.
- `TestRoom` has lights of every kind of both systems: use it for tests of a whole room and extend it there; small tests keep their two or three lights. Never use real names in tests.
- Tests only use imitated lamps on this computer (127.0.0.x, ports 24001 to 24003, for the UI test 24011 to 24013, as both run at the same time). A test that uses a `GoveeHub` must always pass its `create` function, so that no real lamp is switched.
- Decided by the user: public texts say tested with H6008, other Wi-Fi models with LAN Control untested, Bluetooth only not supported, feedback welcome.
- Tab "Connection & Lights" (draft approved by the user): one search for both systems, its popup appears after every search; a card with the connections, one with three parts for Hue
  (`RoomLightsPanel`), one for Govee. The top names the system; yellow if single lamps are missing, red if a whole system is missing. Structure, rows and calibration are also in the styleguide (1.15.0).

- Rows of the Govee lights (`LampRow`, all decided by the user): dot, name, pencil, flash, use, speed, bin (only while the mouse is over the row), with headings and in columns; the
  longest name decides on the position of the pencils. Nothing hangs at the right edge, no popup. Renaming happens in the row: field instead of the name, check mark of the same size instead of the
  pencil, nothing moves; only Enter and the check mark apply the name, Escape and everything else that leaves the field cancel. Narrow: two or three lines without headings, their info symbols are then behind the choices of the first lamp.
- `GoveeUse` per lamp instead of a check box (decided by the user): "Color" (`Control`), "Off" (`SwitchOff`: off during the whole control and the calibration, restored afterwards, stays on if switched on by hand) or "Ignore". The columns are called "Control" and "Dimming Intervals" (`Use`, `Speed`). No common
  switch "switch off the others" as for Hue, as Govee knows no rooms. Lamps that are only switched off do not count as configured.
- "Light Calibration" (decided by the user): all controlled lights of both systems with their maximum brightness, five colors and a big wheel; `ColorPreview.Calibration` includes lights without colors
  and has priority over a game. It ends with the tab and the page and replaces a running test. It takes over the same devices as the control: others, plugs and lamps set to "Off" are off, too. The maximums are only there, not in the lists. While a color is shown, lights that cannot show it (also excluded
  ones) are off, fading in 500 ms (`IsDark`); buttons and slider for whites switch them on again. The color lights change without a fade. Text in the buttons, white on colors, black on whites. The
  upright slider for whites shows only its current value below, no limits; wheel without marker = white, pale knob = color.
- All sliders of the calibration begin and end below each other: the name "Govee Color Correction" decides on the width, even if hidden; longer names of lights end with "..." (decided by the user).
- Maximum brightness per light (10 to 100 %, Hue: `LightMaximums`, Govee: `GoveeLamp.MaxBrightness`): applies to everything the plugin shows including the preview, never to the restored state.
  Never exported. `TargetBrightness` stays without it.
- `GoveeCorrection` (0 to 100 % = exponent 1 to 2.2) only applies to colors, not to the imitated white, and always; its slider is only visible if color lights of both systems are controlled
  (decided by the user). Default 50, confirmed by the user with two H6008 beside Hue lights.

## Color control

- The colors apply to all simulations, `SimSchedule.UseColor` only decides whether a simulation uses them. Without color control
  no color command may be sent, so that the lights keep their own color.
- Lights that can only be dimmed never get a color command. Lights with white tones do not take part in the glow
  and its boost (decided by the user).
- An open color picker and the test of the menu glow always override the control, also during a game or a test, and show
  a new color without a fade. Only the color lights are affected (decided by the user, needed for fine-tuning).
- The sunrise and sunset tests run through the real course of all controlled lights in a loop, also during a game, with 3 seconds
  of real night after the fade (decided by the user: with less, they seemed to break off).
- The boost never exceeds the brightness of the day; its flat top in the chart is correct (confirmed by the user).
- A glow that is switched off disables its whole row including colors and test (decided by the user: the tests belong to the glow); a running test ends. The headings above are
  disabled if sunrise and sunset glow are both off.
- `StepsGrid`: the bar of the smoothing begins where the sliders begin, with the same height of the row; only without enough space it is below its name (decided by the user).
- Light curve smoothing (`CurveSmoothing`, decided by the user: off, normal, strong; off by default): only ever raises the brightness, only around corners, and never changes the times
  at which lights go on and off. A new setting with an influence on the brightness must be added to its cache key. Its bar (`Steps`) is also in the styleguide.
- Glow times (decided by the user): start <= time of sunrise or sunset <= end, the same time is allowed (0 minutes: no glow). Moving sunrise or sunset leaves both
  times of the glow as they are; only the one that would no longer fit moves to the same time, never the other one to keep the length, and it does not move back. They are
  saved as minutes relative to sunrise or sunset, so `KeepGlow` converts them, but not while loading.
- Dawn and dusk (`DawnMinutes`, `DuskMinutes`) belong to the sim, as they also apply without the color control (decided by the user, not in the color card). 0 = by the
  length of the day. `NaturalTime` stretches only the night side; every use of the height of the sun at night must go through it.
- Glow bias (decided by the user): applies to all sims like the colors. Whatever the bias is, both colors must be fully reached, hence the limits 20 to 80 % and the shorter
  fades (`GlowShape`). It never changes the boost. `BiasSlider`: a bar of 14 with the live course of the colors and a plain line instead of the round knob.
- Night glow (`NightGlow`, decided by the user): one or three independent colors (`NightGlowGradient`), each of the three can be dark ("Lights off", crossed out field). While it is used, only
  color lights are on at night, all others are off (`WithoutNight`), so that they do not disturb it. No brightness of its own: it uses "Night", and at 0 % the row is disabled.
  Instead of the slider for the white of the night, "Night glow active" is shown, its name stays readable; for a selected sim without color, the slider is visible. The neighboring glows change
  directly into it without a white.
- `NightBiasSlider`: two lines, each only moves itself and is blocked by the other one, never pushes it. Saved in percent, as they apply to all sims; the text shows the times ("22:59 | 01:16").
  Sunrise and sunset show "50 % | 04:52". The times follow the selected sim at once.
- A bias without an effect (glow off, night at 0 % or with one color) is a plain gray bar (`BlackBrush`, 14 %) without lines; name and times are pale (decided by the user, not in the styleguide yet).
- Row of the night (decided by the user from previews): the three fields (26 wide, connections 13) are together exactly as wide as the two of the sunset, so that the test button never moves; with one color,
  it looks like the menu glow. The choice shows one | three small fields (`ColorStep`, `StepField`) instead of "1 | 3" and is exactly as wide as switch and field of the boost. Its colors are fixed (dark blue | blue, violet, orange), as similar
  colors of the user looked like one; white edge on the chosen side, the other one is faded to 50 % with a subtle edge.
  No second switch in this area, as it would look like another function.
- Color fields (`ColorField`, decided by the user, not in the styleguide yet): only the color, no border and no gradient; a little brighter under the mouse. "Lights off" is a gray field with a line.
  Not brighter right after a color has been dropped, until the mouse has left the field. The connections end exactly at the fields (no overlap, it would be visible on pale fields). SimHub does not place the page on whole pixels: `GlowGrid`
  needs `SnapsToDevicePixels`, otherwise the background shines through between them as a dark line (`CheckEdges`).
  The buttons of the calibration with a text (`ColorButton`) keep their border. Disabled choices (`Steps`) are pale.
- Colors are copied by dragging (`SettingsControl.ColorDrag.cs`, decided by the user from previews, not in the styleguide yet): applied when the button is released, never on the way; circle exactly at the pointer.
  "Lights off" only goes to colors of the night, the other fields are pale meanwhile. A click without moving still opens the wheel.
- The name of the night is above both of its parts in the chart (decided by the user), if there is enough space.
- "Command interval" (German "Befehlstakt") and "Light transition" ("Lichtübergang"): English names decided by the user.
- Sunrise and sunset glow have a start and an end color, by default with equal shares of the time (decided by the user). `SunriseGlowColor` and
  `SunsetGlowColor` are the end colors: they were the only ones in 0.3 and keep their stored names.
- Towards the day, a glow merges into the white of sunrise and sunset (decided by the user: a cooler white made the end of the sunrise
  glow look hard), towards the night into the white of the night. The white changes in the middle of the glow, for lights without colors, too.
- Night at 0 %: the color lights go on at the start of the glow (at the latest with the daylight) directly with the start color and off at its end (at the earliest with
  the daylight) with the end color, without any white (decided by the user). The
  first command of the dawn has no fade, as the lamp would otherwise fade from its last color. The boost still fades.
- The color wheel uses the gamut of the lights, not sRGB: with sRGB, the colors looked much paler than in the Hue app (confirmed).
- Brightness and color are sent in one command per light; a room command is only used if it is the same for all lights.
- The day-night cycle test only shows the day and night: no menu and no menu glow at its beginning or end (decided by the user).
- Lights that are off ignore brightness and color (`attribute_may_have_no_effect`, confirmed with a lamp of the user), but keep them if they are in the same command as
  `"on": false`. Lights that were off before therefore fade to the lowest brightness first and then get everything in one command; never send their color separately.
  When a light with colors is switched on, it starts at the lowest brightness with the right color (`StartBody`), as it would fade from its last color otherwise.
- After a restore, the saved state counts for a few seconds instead of the bridge's answer, which may still contain the plugin's color.
