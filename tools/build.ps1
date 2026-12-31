# Builds the plugin (src\SimDaylight\bin\Release\User.SimDaylight.dll) and both test programs. Without a change, nothing is built again.
param([string]$SimHubPath = 'C:\Program Files (x86)\SimHub')

$root = Split-Path $PSScriptRoot
dotnet build "$root\SimDaylight.slnx" -c Release -v quiet -nologo "-p:SimHubPath=$SimHubPath" "-clp:ErrorsOnly;NoSummary"
exit $LASTEXITCODE
