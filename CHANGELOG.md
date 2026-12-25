# Changelog

All notable changes to this project. The version is set in `src\DayNightCycleHUE\DayNightCycleHUE.csproj`.

- `0.x.0`: new functions
- `0.x.y`: corrections and texts
- `1.0.0`: first public release

To install a release, close SimHub and extract the ZIP into the SimHub folder. Settings are kept; language files you have
changed yourself are replaced, so keep a copy of them.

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
