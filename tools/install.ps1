# Installs the built plugin into SimHub and restarts SimHub. Run tools\test.ps1 first.
# Installed language files that differ from the project are only replaced with -UpdateLanguages,
# as they may contain your own changes; the replaced files are kept in the folder "backup".
param(
    [string]$SimHubPath = 'C:\Program Files (x86)\SimHub',
    [switch]$UpdateLanguages
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$bin = "$root\src\DayNightCycleHUE\bin\Release"
if (-not (Test-Path "$bin\User.DayNightCycleHUE.dll")) { throw 'Plugin not built yet. Run tools\test.ps1 first.' }

# Never restart SimHub while a sim is running.
$running = '0'
try { $running = (Invoke-WebRequest 'http://localhost:8888/api/GetProperty/DataCorePlugin.GameRunning' -UseBasicParsing -TimeoutSec 5).Content.Trim() } catch { }
if ($running -ne '0') { throw 'A sim is running. Close it and try again.' }

$simHub = Get-Process SimHubWPF -ErrorAction SilentlyContinue
if ($simHub) {
    # Close normally (without /F), so that SimHub saves its settings. Needs administrator rights.
    Start-Process taskkill.exe -ArgumentList "/PID $($simHub.Id)" -Verb RunAs -WindowStyle Hidden -Wait
    for ($i = 0; $i -lt 20 -and (Get-Process SimHubWPF -ErrorAction SilentlyContinue); $i++) { Start-Sleep 1 }
    if (Get-Process SimHubWPF -ErrorAction SilentlyContinue) { throw 'SimHub could not be closed. Nothing was installed.' }
}

Copy-Item "$bin\User.DayNightCycleHUE.dll", "$bin\User.DayNightCycleHUE.pdb" $SimHubPath -Force
Write-Host 'Plugin installed.'

foreach ($file in Get-ChildItem "$root\src\DayNightCycleHUE\Localization" -Filter 'User.DayNightCycleHUE*.resx') {
    $target = "$SimHubPath\Languages\$($file.Name)"
    if ((Test-Path $target) -and (Get-FileHash $target).Hash -ne (Get-FileHash $file.FullName).Hash) {
        if (-not $UpdateLanguages) {
            Write-Warning "$($file.Name) differs from the project and was not replaced. Use -UpdateLanguages to replace it."
            continue
        }
        $backup = "$root\backup\languages-$(Get-Date -Format yyyyMMdd-HHmmss)"
        New-Item -ItemType Directory $backup -Force | Out-Null
        Copy-Item $target $backup
        Write-Host "Previous $($file.Name) saved in $backup"
    }
    Copy-Item $file.FullName $target -Force
}

# SimHub runs with administrator rights, so it is also started with them (Windows asks for confirmation).
try { Start-Process "$SimHubPath\SimHubWPF.exe" -WorkingDirectory $SimHubPath -Verb RunAs }
catch { throw "The plugin is installed, but SimHub was not started: $($_.Exception.Message)" }
Write-Host 'SimHub started with administrator rights.'
