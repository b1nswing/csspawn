# This PC's paths, saved by setup-server.ps1 in .env at the repo root. docker compose reads the
# same file, so its bind mounts follow the server folder. The other scripts dot-source this one.
$SettingsFile = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\.env'))
$DefaultServerDir = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\cs2-server'))

function Get-Setting([string]$Name) {
    if (-not (Test-Path -LiteralPath $SettingsFile)) { return $null }
    foreach ($line in [IO.File]::ReadAllLines($SettingsFile)) {
        if ($line -match "^\s*$Name\s*=(.*)$") { return $Matches[1].Trim().Trim([char[]]'"''') }
    }
}

# Saves a path with forward slashes, which both compose and PowerShell read. Empty removes it.
function Set-Setting([string]$Name, [string]$Value) {
    $lines = @(if (Test-Path -LiteralPath $SettingsFile) {
        [IO.File]::ReadAllLines($SettingsFile) | Where-Object { $_ -notmatch "^\s*$Name\s*=" }
    } else { '# This PC''s paths, saved by scripts/setup-server.ps1.' })
    if ($Value) { $lines += "$Name=`"$($Value -replace '\\', '/')`"" }
    [IO.File]::WriteAllLines($SettingsFile, [string[]]$lines, (New-Object Text.UTF8Encoding $false))
}

# The server folder: cs2-server in this repo, unless setup put it on CS2's drive.
function Get-ServerDir {
    $dir = Get-Setting CS2_SERVER_DIR
    if (-not $dir) { return $DefaultServerDir }
    [IO.Path]::GetFullPath($dir).TrimEnd('\')
}
