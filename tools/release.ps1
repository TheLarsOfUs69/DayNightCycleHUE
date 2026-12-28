# Publishes the committed and pushed state as a GitHub release: runs all tests unless exactly this state has already passed them, creates the tag v<version> and
# uploads a ZIP with the plugin and the language files. The version comes from DayNightCycleHUE.csproj, the notes from CHANGELOG.md.
param([string]$SimHubPath = 'C:\Program Files (x86)\SimHub')

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
Set-Location $root
$env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')

$version = ([xml](Get-Content "$root\src\DayNightCycleHUE\DayNightCycleHUE.csproj" -Raw)).SelectSingleNode('//Version').InnerText
$tag = "v$version"
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "Invalid version: $version" }

if (git status --porcelain) { throw 'There are uncommitted changes.' }
$commit = git rev-parse HEAD
$remote = ((git ls-remote origin refs/heads/main) -split '\s')[0]
if ($commit -ne $remote) { throw 'The current commit has not been pushed to main yet.' }
if (git ls-remote --tags origin "refs/tags/$tag") { throw "Version $tag has already been released." }

# Notes: the section of this version in the changelog
$changelog = [IO.File]::ReadAllText("$root\CHANGELOG.md")
$section = [regex]::Match($changelog, '(?ms)^## \[' + [regex]::Escape($version) + '\][^\r\n]*\r?\n(.*?)(?=^## \[|\z)')
if (-not $section.Success) { throw "CHANGELOG.md has no section for $version." }

# The README shows the released version
$pictures = Get-Content "$root\docs\screenshots\version.txt" -ErrorAction SilentlyContinue
if ("$pictures".Trim() -ne $version) { throw "The screenshots do not belong to $version. Run tools\screenshots.ps1, look at the pictures and commit them." }

powershell -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot\test.ps1" -SimHubPath $SimHubPath -IfChanged
if ($LASTEXITCODE) { throw 'Tests failed. Nothing was released.' }

# ZIP with the folder structure of SimHub
$out = "$root\bin\release"
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory "$out\files\Languages" | Out-Null
Copy-Item "$root\src\DayNightCycleHUE\bin\Release\User.DayNightCycleHUE.dll" "$out\files"
Copy-Item "$root\src\DayNightCycleHUE\Localization\User.DayNightCycleHUE*.resx" "$out\files\Languages"
# With the name of the plugin, as the ZIP is extracted into the SimHub folder
Copy-Item "$root\LICENSE.md" "$out\files\User.DayNightCycleHUE.LICENSE.txt"
$built = (Get-Item "$out\files\User.DayNightCycleHUE.dll").VersionInfo.ProductVersion
if ($built -notlike "$version*") { throw "The built DLL has version $built instead of $version." }
$zip = "$out\DayNightCycleHUE-$version.zip"
Compress-Archive "$out\files\*" $zip
[IO.File]::WriteAllText("$out\notes.md", $section.Groups[1].Value.Trim(), (New-Object Text.UTF8Encoding($false)))

gh release create $tag $zip --target $commit --title "Day-Night Cycle HUE $version" --notes-file "$out\notes.md"
if ($LASTEXITCODE) { throw 'The release could not be created.' }
git fetch --quiet --tags origin
Write-Host "Released $tag" -ForegroundColor Green
