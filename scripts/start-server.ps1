# Starts the practice server in its own console window. Connect in CS2 with: connect 127.0.0.1:27015
param([string]$Map = 'de_mirage')
$ErrorActionPreference = 'Stop'

$exe = Join-Path $PSScriptRoot '..\cs2-server\game\bin\win64\cs2.exe'
if (-not (Test-Path $exe)) { throw "Server not set up yet. Run scripts\setup-server.ps1 first." }
$exe = (Resolve-Path $exe).Path

# Skins database + website (WeaponPaints). The practice server works without them.
docker compose -f (Join-Path $PSScriptRoot '..\docker-compose.yml') up -d --wait db web
if ($LASTEXITCODE -ne 0) { Write-Warning "Skins database didn't start (is Docker Desktop running?). Skins won't load." }
else { Write-Host "Skin picker: http://localhost:8080" }

Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe) -ArgumentList @(
    '-dedicated', '-insecure', '-usercon', '-condebug',
    # Without -ip the server binds RCON to whichever adapter it finds first (e.g. WSL's).
    '-ip', '0.0.0.0', '-port', '27015', '-maxplayers', '4',
    '+sv_lan', '1', '+sv_hibernate_when_empty', '0',
    '+game_type', '0', '+game_mode', '1', '+mapgroup', 'mg_active',
    '+rcon_password', 'instasmoke',
    '+map', $Map
)
