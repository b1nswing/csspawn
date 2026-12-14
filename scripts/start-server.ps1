# Starts the practice server in its own console window. Connect in CS2 with: connect 127.0.0.1:27015
param([string]$Map = 'de_mirage')
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'settings.ps1')

$exe = Join-Path (Get-ServerDir) 'game\bin\win64\cs2.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw "Server not set up yet. Run scripts\setup-server.ps1 first." }

function Test-Docker {
    $ErrorActionPreference = 'Continue'  # docker writes to stderr while it isn't running
    docker version --format '{{.Server.Version}}' 2>$null | Out-Null
    $LASTEXITCODE -eq 0
}

# Skins database + website (WeaponPaints). WeaponPaints loads your skins when you join, so the
# database must be up before the server; start Docker Desktop if needed. Practice works without it.
$desktop = 'C:\Program Files\Docker\Docker\Docker Desktop.exe'
if (-not (Test-Docker) -and (Test-Path $desktop)) {
    Write-Host 'Starting Docker Desktop...'
    Start-Process $desktop
    $deadline = (Get-Date).AddMinutes(3)
    while (-not (Test-Docker) -and (Get-Date) -lt $deadline) { Start-Sleep -Seconds 3 }
}
docker compose -f (Join-Path $PSScriptRoot '..\docker-compose.yml') up -d --wait db web
if ($LASTEXITCODE -ne 0) { Write-Warning "Skins database didn't start (is Docker Desktop running?). Skins won't load." }
else { Write-Host "Skin picker: http://localhost:8081" }

Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe) -ArgumentList @(
    '-dedicated', '-insecure', '-usercon', '-condebug',
    # Without -ip the server binds RCON to whichever adapter it finds first (e.g. WSL's).
    '-ip', '0.0.0.0', '-port', '27015', '-maxplayers', '4',
    '+sv_lan', '1', '+sv_hibernate_when_empty', '0',
    # Don't kick players with a matchmaking cooldown. 0 only works on -insecure servers.
    '+sv_kick_players_with_cooldown', '0',
    '+game_type', '0', '+game_mode', '1', '+mapgroup', 'mg_active',
    '+rcon_password', 'instasmoke',
    '+map', $Map
)
