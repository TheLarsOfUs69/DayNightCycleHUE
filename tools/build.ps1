# Builds the plugin: src\DayNightCycleHUE\bin\Release\User.DayNightCycleHUE.dll
param([string]$SimHubPath = 'C:\Program Files (x86)\SimHub')

$root = Split-Path $PSScriptRoot
dotnet build "$root\src\DayNightCycleHUE\DayNightCycleHUE.csproj" -c Release -v minimal "-p:SimHubPath=$SimHubPath"
exit $LASTEXITCODE
