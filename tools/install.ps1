# Installs the built plugin into SimHub, restarts SimHub and waits until the plugin runs. Run tools\test.ps1 first, at least with the affected areas.
# The settings are saved in the folder "backup" before.
# Installed language files that differ from the project are only replaced with -UpdateLanguages,
# as they may contain your own changes; the replaced files are kept in the folder "backup".
param(
    [string]$SimHubPath = 'C:\Program Files (x86)\SimHub',
    [switch]$UpdateLanguages
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$bin = "$root\src\SimDaylight\bin\Release"
if (-not (Test-Path "$bin\User.SimDaylight.dll")) { throw 'Plugin not built yet. Run tools\test.ps1 first.' }

$simHub = Get-Process SimHubWPF -ErrorAction SilentlyContinue
if ($simHub) {
    # Close normally (without /F), so that SimHub saves its settings. Needs administrator rights.
    Start-Process taskkill.exe -ArgumentList "/PID $($simHub.Id)" -Verb RunAs -WindowStyle Hidden -Wait
    for ($i = 0; $i -lt 100 -and (Get-Process SimHubWPF -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Milliseconds 200 }
    if (Get-Process SimHubWPF -ErrorAction SilentlyContinue) { throw 'SimHub could not be closed. Nothing was installed.' }
}

# SimHub has saved them while closing. The last ten backups are enough.
$settings = "$SimHubPath\PluginsData\Common\SimDaylight.Settings.json"
if (Test-Path $settings) {
    $backup = "$root\backup\settings-$(Get-Date -Format yyyyMMdd-HHmmss)"
    New-Item -ItemType Directory $backup -Force | Out-Null
    Copy-Item $settings $backup
    Get-ChildItem "$root\backup" -Directory | Where-Object { $_.Name -match '^settings-\d{8}-\d{6}$' } | Sort-Object Name -Descending | Select-Object -Skip 10 | Remove-Item -Recurse -Force
}

Copy-Item "$bin\User.SimDaylight.dll", "$bin\User.SimDaylight.pdb" $SimHubPath -Force
Write-Host 'Plugin installed.'

foreach ($file in Get-ChildItem "$root\src\SimDaylight\Localization" -Filter 'User.SimDaylight*.resx') {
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
$log = "$SimHubPath\Logs\SimHub.txt"
$started = Get-Date
try { Start-Process "$SimHubPath\SimHubWPF.exe" -WorkingDirectory $SimHubPath -Verb RunAs }
catch { throw "The plugin is installed, but SimHub was not started: $($_.Exception.Message)" }
# Every line begins with its time.
for ($i = 0; $i -lt 120; $i++) {
    Start-Sleep -Milliseconds 500
    $line = Get-Content $log -Tail 400 -ErrorAction SilentlyContinue | Where-Object { $_ -match '^\[(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d),\d+\].*SimDaylight: initialized' -and [datetime]$Matches[1] -ge $started.AddSeconds(-1) } | Select-Object -Last 1
    if ($line) { Write-Host "SimHub started. $line" -ForegroundColor Green; exit 0 }
}
throw "The plugin is installed, but it has not reported its start within 60 seconds. See $log"
