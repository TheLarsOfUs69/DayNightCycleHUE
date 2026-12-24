# Project rules

- The leading language is English: code, comments, log messages, scripts, commit messages and README.
- No visible text in code or XAML. All UI texts are in `src/DayNightCycleHUE/Localization`:
  - `User.DayNightCycleHUE.resx`: English, leading
  - `User.DayNightCycleHUE.de-DE.resx`: German, informal address ("du")
- With every change to a UI text, update both files in the same commit (same keys, order and placeholders).
  `tools/test.ps1` checks this, including missing and unused keys.
- English headings in the UI (tabs, sections, columns) start every word with a capital letter; German follows its spelling rules.
- The displayed name is "Day-Night Cycle HUE". The technical name `DayNightCycleHUE` (class, properties, actions, files, repository)
  must stay: SimHub, the saved settings and assigned buttons depend on it.
- The version is maintained only in `DayNightCycleHUE.csproj` (shown on the tab "About"). Raise it once per push that changes the
  plugin: middle number for new functions, last number for corrections and texts; 1.0.0 is the first public release.
- The language follows SimHub; there is no manual option. Texts missing in a language file appear in English.
- Run `tools/test.ps1` before every commit. Never install into SimHub without being asked, as it restarts SimHub.
- SimHub runs with administrator rights here. Close and start it only elevated (`-Verb RunAs`), as `tools/install.ps1` does;
  the user has to confirm the Windows prompt. Copying files to the SimHub folder does not need these rights.
- Never log or commit the application key of the bridge or its address. Paths of the old API contain the key: always pass a
  `label` to `HueClient.SendAsync` for them.
- Lights outside of the selected room must never be switched, nor devices without dimming (smart plugs) unless selected individually.
- Only dimmable lights can follow the daylight.
- Send "on" only to lights that are off: a Paulmann LED strip on the user's bridge pumped when every dimming step contained it (confirmed).
  The only exception is the option "Repeat switching commands", which is off by default.
- The user decided: all lights switch together, no color effect to hide the last step before switching off.

## Planned

- Color temperature following the daylight: extend `LightTarget` and `DaylightCurve.Target` in `Daylight.cs` and
  `TargetBody` in `LightController.cs`. The saved light state already contains the color, and restoring it is implemented.
