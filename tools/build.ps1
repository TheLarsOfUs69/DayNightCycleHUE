# Builds the plugin: src\SimDaylight\bin\Release\User.SimDaylight.dll
param([string]$SimHubPath = 'C:\Program Files (x86)\SimHub')

$root = Split-Path $PSScriptRoot
dotnet build "$root\src\SimDaylight\SimDaylight.csproj" -c Release -v minimal "-p:SimHubPath=$SimHubPath"
exit $LASTEXITCODE
