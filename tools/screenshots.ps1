# Replaces the pictures of the README (docs\screenshots) with new ones of the current version and the settings of this PC.
# The bridge is only read, no light is switched. Its address is replaced before drawing; names of rooms and lights stay visible:
# look at the pictures before committing them. Nothing is replaced if something fails.
param([string]$SimHubPath = 'C:\Program Files (x86)\SimHub')

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$settings = "$SimHubPath\PluginsData\Common\DayNightCycleHUE.Settings.json"
if (-not (Test-Path $settings)) { throw 'The plugin has no settings on this PC.' }

& "$PSScriptRoot\build.ps1" -SimHubPath $SimHubPath
if ($LASTEXITCODE) { throw 'Build failed.' }

$new = "$root\tests\UiTest\bin\screenshots"
if (Test-Path $new) { Remove-Item $new -Recurse -Force }
dotnet run --project "$root\tests\UiTest" -c Release "-p:SimHubPath=$SimHubPath" -- $new $settings
if ($LASTEXITCODE) { throw 'The screenshots could not be created. The old ones were kept.' }

$target = "$root\docs\screenshots"
New-Item -ItemType Directory $target -Force | Out-Null
Copy-Item "$new\*.png" $target -Force
# Checked by release.ps1
$version = ([xml](Get-Content "$root\src\DayNightCycleHUE\DayNightCycleHUE.csproj" -Raw)).SelectSingleNode('//Version').InnerText
[IO.File]::WriteAllText("$target\version.txt", "$version`r`n")
# Gallery that opens with a click on a picture of the README
& "$PSScriptRoot\gallery.ps1"
Write-Host "Screenshots of version $version saved in docs\screenshots. Look at them before committing." -ForegroundColor Green
