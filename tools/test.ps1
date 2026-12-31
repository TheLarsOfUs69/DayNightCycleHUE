# Builds everything and runs the tests that have not passed yet with exactly this source, both test programs at the same time. SimHub is not changed.
# The UI test briefly opens windows and saves pictures in tests\UiTest\bin\shots.
#   tools\test.ps1                      complete: skips what has already passed, also in a run with -Only
#   tools\test.ps1 -Only Night,Drag     only these areas of the UI test (names in tests\UiTest\Program.cs), a few seconds; does not count for the complete run
#   tools\test.ps1 -Only UiTest         one test program
#   tools\test.ps1 -Force               everything again
# What has passed is saved in bin\tested. release.ps1 publishes exactly the tested DLL. -IfChanged is no longer needed and kept for old commands.
param([string]$SimHubPath = 'C:\Program Files (x86)\SimHub', [string]$Only = '', [switch]$Force, [switch]$IfChanged)

$root = Split-Path $PSScriptRoot
$env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')
$tested = "$root\bin\tested"
$dll = "$root\src\SimDaylight\bin\Release\User.SimDaylight.dll"
$programs = 'LogicTest', 'UiTest'
# Files that affect the result besides the plugin itself; the UI test shares the imitated devices of the other one.
$own = @{ LogicTest = '^tests/LogicTest/'; UiTest = '^tests/(UiTest/|LogicTest/(Fake\w+|TestRoom)\.cs$)' }

# All files known to Git and new ones, and the built DLL
function Get-Fingerprints {
    $files = git -C $root -c core.quotepath=off ls-files --cached --others --exclude-standard | Sort-Object -Unique
    if ($LASTEXITCODE -or -not $files) { throw 'The files of the project could not be read.' }
    $common = @("SimHub $((Get-Item "$SimHubPath\SimHubWPF.exe" -ErrorAction SilentlyContinue).VersionInfo.FileVersion)")
    $common += if (Test-Path $dll) { "DLL $((Get-FileHash $dll).Hash)" } else { 'no DLL' }
    $hashes = @{}
    foreach ($file in $files | Where-Object { $_ -match '^(src|tests)/|^CHANGELOG\.md$|^[^/]+\.(slnx|props|targets)$' }) {
        $hashes[$file] = if (Test-Path -LiteralPath "$root\$file") { (Get-FileHash -LiteralPath "$root\$file").Hash } else { 'missing' }
    }
    $result = @{}
    $sha = [Security.Cryptography.SHA256]::Create()
    foreach ($name in $programs) {
        $lines = $common + @($hashes.Keys | Where-Object { $_ -notmatch '^tests/' -or $_ -match $own[$name] } | Sort-Object | ForEach-Object { "$_ $($hashes[$_])" })
        $result[$name] = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($lines -join "`n"))).Replace('-', '')
    }
    return $result
}

function Test-Passed($name, $fingerprints) {
    $file = "$tested\$name.txt"
    return (Test-Path $file) -and (Get-Content $file -Raw).Trim() -eq $fingerprints[$name]
}

$areas = @([regex]::Matches([IO.File]::ReadAllText("$root\tests\UiTest\Program.cs"), '(?m)^            \{ "(\w+)", ') | ForEach-Object { $_.Groups[1].Value })
$names = @($Only -split '[,\s]+' | Where-Object { $_ })
$unknown = $names | Where-Object { $_ -notin $programs + $areas }
if ($unknown) { Write-Host "Unknown: $($unknown -join ', '). Available: $(($programs + $areas) -join ', ')" -ForegroundColor Red; exit 1 }
$chosenAreas = @($names | Where-Object { $_ -in $areas })
if ('UiTest' -in $names) { $chosenAreas = @() }
$selected = @($programs | Where-Object { -not $names -or $_ -in $names -or ($_ -eq 'UiTest' -and $chosenAreas) })

if (-not $names -and -not $Force) {
    $before = Get-Fingerprints
    if (-not ($programs | Where-Object { -not (Test-Passed $_ $before) })) { Write-Host 'ALREADY TESTED, nothing has changed since then.' -ForegroundColor Green; exit 0 }
}
& "$PSScriptRoot\build.ps1" -SimHubPath $SimHubPath
if ($LASTEXITCODE) { Write-Host 'Build failed.' -ForegroundColor Red; exit 1 }

$before = Get-Fingerprints
$running = @()
New-Item -ItemType Directory $tested -Force | Out-Null
foreach ($name in $selected) {
    $isPart = $name -eq 'UiTest' -and $chosenAreas
    if (-not $isPart -and -not $Force -and (Test-Passed $name $before)) { Write-Host "$name has already passed with this source."; continue }
    $dir = "$root\tests\$name\bin"
    # The plugin never overwrites existing language files, so remove those of earlier runs.
    # A part only replaces its own pictures.
    foreach ($old in "$dir\Release\net48\Languages", $(if ($isPart) { "$dir\shots\Languages" } else { "$dir\shots" })) { if (Test-Path $old) { Remove-Item $old -Recurse -Force } }
    if (-not $isPart -and (Test-Path "$tested\$name.txt")) { Remove-Item "$tested\$name.txt" }
    $arguments = if ($name -eq 'LogicTest') { "`"$root\src\SimDaylight`"" } else { "`"$dir\shots`" - $($chosenAreas -join ' ')" }
    $process = Start-Process "$dir\Release\net48\$name.exe" $arguments -NoNewWindow -PassThru -RedirectStandardOutput "$tested\$name.log" -RedirectStandardError "$tested\$name.err"
    # Without reading the handle, there is no exit code later.
    $null = $process.Handle
    $running += [pscustomobject]@{ Name = $name; Process = $process; IsPart = $isPart }
}

$failed = @()
foreach ($test in $running) {
    $test.Process.WaitForExit()
    Write-Host "`n===== $($test.Name) =====" -ForegroundColor Cyan
    Get-Content "$tested\$($test.Name).log", "$tested\$($test.Name).err" -Encoding UTF8 | Where-Object { $_ -and $_ -notmatch 'log4net|<configSections>' } | ForEach-Object {
        # The quick parts are only in bin\tested\*.log.
        if ($_ -match 'FAILED|Exception') { Write-Host $_ -ForegroundColor Red } elseif ($_ -notmatch '^ +0\.\d s  ') { Write-Host $_ }
    }
    if ($test.Process.ExitCode) { $failed += $test.Name }
}
# Files changed during the run have not been tested completely.
$after = Get-Fingerprints
foreach ($test in $running | Where-Object { -not $_.IsPart -and $_.Name -notin $failed -and $after[$_.Name] -eq $before[$_.Name] }) { [IO.File]::WriteAllText("$tested\$($test.Name).txt", $after[$test.Name]) }
if ($failed) { Write-Host "`nFAILED: $($failed -join ', ')" -ForegroundColor Red; exit 1 }
$missing = @($programs | Where-Object { -not (Test-Passed $_ $after) })
if ($names) { Write-Host "`nPASSED: $($names -join ', '). $(if ($missing) { "Still to run: $($missing -join ', ')." } else { 'Everything has passed with this source.' })" -ForegroundColor Yellow; exit 0 }
if ($missing) { Write-Host "`nFiles were changed during the run: $($missing -join ', ') has to run again." -ForegroundColor Red; exit 1 }
Write-Host "`nALL TESTS PASSED" -ForegroundColor Green
exit 0
