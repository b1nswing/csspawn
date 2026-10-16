# Builds the plugin in a .NET container and copies it into the server's plugins folder.
# CounterStrikeSharp hot-reloads it, so a running server picks it up within a few seconds.
$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')

docker compose run --rm build
exit $LASTEXITCODE
