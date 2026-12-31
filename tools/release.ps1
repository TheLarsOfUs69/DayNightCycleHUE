# Publishes the committed state: checks everything first, then pushes it and creates a GitHub release with the tag v<version> and a ZIP with the plugin and the
# language files. Nothing leaves this PC if one of the checks fails. The tests only run if exactly this state has not passed them yet, and the ZIP contains
# the tested DLL; nothing is built again. The version comes from SimDaylight.csproj, the notes from CHANGELOG.md.
#   tools\release.ps1 -CheckOnly    only the checks and the ZIP
param([string]$SimHubPath = 'C:\Program Files (x86)\SimHub', [switch]$CheckOnly)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
Set-Location $root
$env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')

$version = ([xml](Get-Content "$root\src\SimDaylight\SimDaylight.csproj" -Raw)).SelectSingleNode('//Version').InnerText
$tag = "v$version"
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "Invalid version: $version" }

if (git status --porcelain) { throw 'There are uncommitted changes.' }
if ((git branch --show-current) -ne 'main') { throw 'The current branch is not main.' }
$commit = git rev-parse HEAD
git fetch --quiet origin main
if ($LASTEXITCODE) { throw 'GitHub cannot be reached.' }
git merge-base --is-ancestor origin/main HEAD
if ($LASTEXITCODE) { throw 'main on GitHub contains commits that are missing here.' }
if (git ls-remote --tags origin "refs/tags/$tag") { throw "Version $tag has already been released." }
gh auth status 2>&1 | Out-Null
if ($LASTEXITCODE) { throw 'GitHub CLI is not logged in.' }

# Notes: the section of this version in the changelog
$changelog = [IO.File]::ReadAllText("$root\CHANGELOG.md")
$section = [regex]::Match($changelog, '(?ms)^## \[' + [regex]::Escape($version) + '\][^\r\n]*\r?\n(.*?)(?=^## \[|\z)')
if (-not $section.Success) { throw "CHANGELOG.md has no section for $version." }

# The README shows the released version
$pictures = Get-Content "$root\docs\screenshots\version.txt" -ErrorAction SilentlyContinue
if ("$pictures".Trim() -ne $version) { throw "The screenshots do not belong to $version. Run tools\screenshots.ps1, look at the pictures and commit them." }

powershell -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot\test.ps1" -SimHubPath $SimHubPath
if ($LASTEXITCODE) { throw 'Tests failed. Nothing was published.' }

# ZIP with the folder structure of SimHub
$dll = "$root\src\SimDaylight\bin\Release\User.SimDaylight.dll"
$out = "$root\bin\release"
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory "$out\files\Languages" | Out-Null
Copy-Item $dll "$out\files"
Copy-Item "$root\src\SimDaylight\Localization\User.SimDaylight*.resx" "$out\files\Languages"
# With the name of the plugin, as the ZIP is extracted into the SimHub folder
Copy-Item "$root\LICENSE.md" "$out\files\User.SimDaylight.LICENSE.txt"
$built = (Get-Item "$out\files\User.SimDaylight.dll").VersionInfo.ProductVersion
if ($built -ne $version) { throw "The built DLL has version $built instead of $version." }
$installed = "$SimHubPath\User.SimDaylight.dll"
if ((Test-Path $installed) -and (Get-FileHash $installed).Hash -eq (Get-FileHash $dll).Hash) { Write-Host 'The tested DLL is also the installed one.' }
else { Write-Warning 'The plugin installed in SimHub is not this DLL. Run tools\install.ps1 to use the same one.' }
$zip = "$out\SimDaylight-$version.zip"
Compress-Archive "$out\files\*" $zip
[IO.File]::WriteAllText("$out\notes.md", $section.Groups[1].Value.Trim(), (New-Object Text.UTF8Encoding($false)))
if ($CheckOnly) { Write-Host "$tag is ready. Nothing was published." -ForegroundColor Green; exit 0 }

git push --quiet origin main
if ($LASTEXITCODE) { throw 'The commits could not be pushed. Nothing was released.' }
gh release create $tag $zip --target $commit --title "SimDaylight $version" --notes-file "$out\notes.md"
if ($LASTEXITCODE) { throw 'The commits were pushed, but the release could not be created.' }
git fetch --quiet --tags origin
Write-Host "Released $tag" -ForegroundColor Green
