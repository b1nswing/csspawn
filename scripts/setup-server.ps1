# Creates or updates a separate CS2 dedicated-server folder from your Steam install, then
# installs/updates Metamod, CounterStrikeSharp and the skin plugins (WeaponPaints) to their
# latest builds. Re-run after every CS2 update (CS2 updates break CounterStrikeSharp
# until a matching release is out). Stop the server first.
#
# Safety: only .vpk game data is hard-linked (shared with your install, never written to).
# Everything else is copied as a new file, so modding the server's gameinfo.gi and addons
# can never change your real game install.
#
# Hard links only work within one drive, so the server goes on CS2's drive: cs2-server in this
# repo when the repo is there too, else csspawn-server at the root of CS2's drive. Both paths are
# saved in .env, so later runs and the other scripts find them.
param(
    [string]$ClientDir = '',  # your CS2 install; asked for on the first run, then remembered
    [string]$ServerDir = '',  # a folder on CS2's drive; see above for the default
    [string]$CssVersion = 'latest'  # or pin one, e.g. 1.0.378
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'settings.ps1')

# CS2's folder in whichever Steam library holds it.
function Find-Cs2 {
    $steam = (Get-ItemProperty HKCU:\Software\Valve\Steam -ErrorAction SilentlyContinue).SteamPath
    if (-not $steam) { return $null }
    $vdf = Join-Path $steam 'steamapps\libraryfolders.vdf'
    $libraries = @($steam) + @(if (Test-Path $vdf) {
        Select-String -LiteralPath $vdf -Pattern '"path"\s+"(.+)"' |
            ForEach-Object { $_.Matches[0].Groups[1].Value -replace '\\\\', '\' }
    })
    # Path.Combine, not Join-Path: a library on a removed drive must not stop the search.
    $libraries | ForEach-Object { [IO.Path]::Combine($_, 'steamapps\common\Counter-Strike Global Offensive') } |
        Where-Object { Test-Path ([IO.Path]::Combine($_, 'game\bin\win64\cs2.exe')) } | Select-Object -First 1
}

# The CS2 install that holds $Path. Takes the install folder, anything inside it (Explorer's
# "Copy as path" on cs2.exe gives a quoted path) or a Steam library folder.
function Resolve-Cs2([string]$Path) {
    $Path = $Path.Trim().Trim('"')
    if (-not $Path) { return $null }
    try { $dir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path) } catch { return $null }
    for (; $dir; $dir = [IO.Path]::GetDirectoryName($dir)) {
        foreach ($candidate in $dir, [IO.Path]::Combine($dir, 'steamapps\common\Counter-Strike Global Offensive')) {
            if (Test-Path -LiteralPath ([IO.Path]::Combine($candidate, 'game\bin\win64\cs2.exe'))) { return $candidate.TrimEnd('\') }
        }
    }
}

# --- 0. Find CS2 and pick the server folder -------------------------------------------------
# CS2: -ClientDir, else the folder saved by an earlier run, else ask.
if ($ClientDir) {
    $cs2 = Resolve-Cs2 $ClientDir
    if (-not $cs2) { throw "CS2 not found at $ClientDir (no game\bin\win64\cs2.exe)" }
} elseif ($saved = Get-Setting CS2_DIR) {
    $cs2 = Resolve-Cs2 $saved
    if (-not $cs2) { Write-Warning "CS2 is no longer at $saved." }
}
if (-not $cs2) {
    $found = Find-Cs2
    Write-Host 'Paste the path to your CS2 folder, e.g. E:\SteamLibrary\steamapps\common\Counter-Strike Global Offensive'
    if ($found) { Write-Host "or press Enter to use the one in your Steam libraries: $found" }
    while (-not $cs2) {
        try { $answer = Read-Host 'CS2 folder' }
        catch { if ($found) { $answer = '' } else { throw "CS2 not found in your Steam libraries. Pass its folder with -ClientDir." } }
        if (-not $answer.Trim() -and $found) { $cs2 = $found }
        elseif ($answer.Trim()) {
            $cs2 = Resolve-Cs2 $answer
            if (-not $cs2) { Write-Host "No CS2 in $($answer.Trim().Trim('"')) (looked for game\bin\win64\cs2.exe). Try again." -ForegroundColor Yellow }
        }
    }
}
$ClientDir = $cs2
$drive = Split-Path -Qualifier $ClientDir

# Server: -ServerDir, else the saved one (or cs2-server here) if it's on CS2's drive, else
# csspawn-server at the root of CS2's drive.
if ($ServerDir) {
    $ServerDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ServerDir)
} else {
    $ServerDir = Get-ServerDir
    if ((Split-Path -Qualifier $ServerDir) -ne $drive) {
        if (Test-Path -LiteralPath "$ServerDir\game\bin\win64\cs2.exe") {
            Write-Warning "The server in $ServerDir isn't on CS2's drive ($drive), so setup builds a new one there. Afterwards run deploy.ps1, then delete the old folder."
        }
        $ServerDir = "$drive\csspawn-server"
    }
}
$ServerDir = [IO.Path]::GetFullPath($ServerDir).TrimEnd('\')

if ($ServerDir.StartsWith($ClientDir, [StringComparison]::OrdinalIgnoreCase)) { throw "Server folder must be outside the CS2 install." }
if ((Split-Path -Qualifier $ServerDir) -ne $drive) {
    throw "The server folder $ServerDir isn't on CS2's drive ($drive), and hard links only work within one drive. Pass -ServerDir with a folder on $drive."
}
Set-Setting CS2_DIR $ClientDir
Set-Setting CS2_SERVER_DIR $(if ($ServerDir -ne $DefaultServerDir) { $ServerDir })
Write-Host "CS2:    $ClientDir"
Write-Host "Server: $ServerDir"

function Get-LinkCount([string]$Path) {
    (fsutil hardlink list $Path | Measure-Object).Count
}

# The releases/latest redirect names the tag and, unlike the GitHub API, isn't rate-limited.
function Get-LatestTag([string]$Repo) {
    $url = curl.exe -fsSLI -o NUL -w '%{url_effective}' "https://github.com/$Repo/releases/latest"
    if ($LASTEXITCODE -ne 0 -or $url -notmatch '/tag/([^/]+)$') { throw "Could not resolve the latest $Repo release" }
    $Matches[1]
}

# Extracts a release zip into $Dest, unless $Marker says that release is already installed.
function Install-Release([string]$Repo, [string]$Asset, [string]$Dest, [string]$Marker) {
    $tag = Get-LatestTag $Repo
    if ((Test-Path $Marker) -and (Get-Content $Marker) -eq $tag) { return }
    Write-Host "Installing $Repo $tag"
    curl.exe -fsSL -o "$tmp\$Asset" "https://github.com/$Repo/releases/download/$tag/$Asset"
    if ($LASTEXITCODE -ne 0) { throw "$Repo download failed" }
    New-Item -ItemType Directory -Force -Path $Dest | Out-Null
    tar.exe -xf "$tmp\$Asset" -C $Dest
    if ($LASTEXITCODE -ne 0) { throw "Could not extract $Asset" }
    Set-Content -LiteralPath $Marker -Value $tag
}

function Write-Utf8([string]$Path, [string]$Text) {
    [IO.File]::WriteAllText($Path, $Text, (New-Object Text.UTF8Encoding $false))
}

# --- 1. Sync game files -------------------------------------------------------------------
Write-Host "Syncing $ClientDir -> $ServerDir"
$linked = 0; $copied = 0
foreach ($f in Get-ChildItem -LiteralPath $ClientDir -Recurse -File) {
    if ($f.Extension -eq '.mdmp') { continue }  # crash dumps
    $dest = Join-Path $ServerDir $f.FullName.Substring($ClientDir.Length + 1)
    $existing = Get-Item -LiteralPath $dest -ErrorAction SilentlyContinue
    if ($existing -and $existing.Length -eq $f.Length -and $existing.LastWriteTimeUtc -eq $f.LastWriteTimeUtc) { continue }

    New-Item -ItemType Directory -Force -Path (Split-Path $dest) | Out-Null
    # Always remove first: writing over an existing hard link would write into the shared file.
    if ($existing) { Remove-Item -LiteralPath $dest -Force }
    if ($f.Extension -eq '.vpk') {
        New-Item -ItemType HardLink -Path $dest -Value $f.FullName | Out-Null
        $linked++
    } else {
        Copy-Item -LiteralPath $f.FullName -Destination $dest
        $copied++
    }
}
Write-Host "  $linked hard-linked, $copied copied (unchanged files skipped)"

$csgo = Join-Path $ServerDir 'game\csgo'
$tmp = Join-Path $env:TEMP 'csspawn-setup'
New-Item -ItemType Directory -Force -Path $tmp | Out-Null

# --- 2. Metamod ---------------------------------------------------------------------------
$file = (curl.exe -fsSL https://mms.alliedmods.net/mmsdrop/2.0/mmsource-latest-windows).Trim()
if ($LASTEXITCODE -ne 0) { throw "Could not resolve the latest Metamod build" }
$marker = "$csgo\addons\metamod\.installed-version"
if (-not (Test-Path "$csgo\addons\metamod\bin\win64\metamod.2.cs2.dll") -or
    -not (Test-Path $marker) -or (Get-Content $marker) -ne $file) {
    Write-Host "Installing Metamod $file"
    curl.exe -fsSL -o "$tmp\mms.zip" "https://mms.alliedmods.net/mmsdrop/2.0/$file"
    if ($LASTEXITCODE -ne 0) { throw "Metamod download failed" }
    tar.exe -xf "$tmp\mms.zip" -C $csgo
    Set-Content -LiteralPath $marker -Value $file
}

# --- 3. CounterStrikeSharp ----------------------------------------------------------------
if ($CssVersion -eq 'latest') { $CssVersion = (Get-LatestTag roflmuffin/CounterStrikeSharp).TrimStart('v') }
$css = "$csgo\addons\counterstrikesharp"
$marker = "$css\.installed-version"
if (-not (Test-Path $marker) -or (Get-Content $marker) -ne $CssVersion) {
    Write-Host "Installing CounterStrikeSharp $CssVersion"
    $url = "https://github.com/roflmuffin/CounterStrikeSharp/releases/download/v$CssVersion/counterstrikesharp-with-runtime-windows-$CssVersion.zip"
    curl.exe -fsSL -o "$tmp\css.zip" $url
    if ($LASTEXITCODE -ne 0) { throw "CounterStrikeSharp download failed" }
    tar.exe -xf "$tmp\css.zip" -C $csgo
    Set-Content -LiteralPath $marker -Value $CssVersion
}

# --- 4. Skins: WeaponPaints and its menu dependencies -------------------------------------
Install-Release NickFox007/AnyBaseLibCS2 AnyBaseLib.zip $csgo "$css\shared\AnyBaseLib\.installed-version"
Install-Release NickFox007/PlayerSettingsCS2 PlayerSettings.zip $csgo "$css\plugins\PlayerSettings\.installed-version"
Install-Release NickFox007/MenuManagerCS2 MenuManager.zip $csgo "$css\plugins\MenuManagerCore\.installed-version"
Install-Release Nereziel/cs2-WeaponPaints WeaponPaints.zip $csgo "$css\plugins\WeaponPaints\.installed-version"
Remove-Item -Recurse -Force $tmp

# CounterStrikeSharp blocks skin changes unless this is off. The CSS zip may reset it, so always set it.
$core = "$css\configs\core.json"
if (-not (Test-Path $core)) { Copy-Item "$css\configs\core.example.json" $core }
Write-Utf8 $core ((Get-Content -Raw $core) -replace '("FollowCS2ServerGuidelines"\s*:\s*)true', '$1false')

# Database settings must match the db service in docker-compose.yml. Other settings keep their
# defaults, or whatever you changed in this file.
$wpConfig = "$css\configs\plugins\WeaponPaints\WeaponPaints.json"
$wp = if (Test-Path $wpConfig) { Get-Content -Raw $wpConfig | ConvertFrom-Json } else { New-Object PSObject }
$settings = [ordered]@{
    DatabaseHost = '127.0.0.1'; DatabasePort = 3306; DatabaseName = 'weaponpaints'
    DatabaseUser = 'weaponpaints'; DatabasePassword = 'weaponpaints'; Website = 'http://localhost:8081'
}
foreach ($key in $settings.Keys) { $wp | Add-Member -NotePropertyName $key -NotePropertyValue $settings[$key] -Force }
New-Item -ItemType Directory -Force -Path (Split-Path $wpConfig) | Out-Null
Write-Utf8 $wpConfig ($wp | ConvertTo-Json -Depth 10)

# --- 5. Add Metamod to the server's gameinfo.gi -------------------------------------------
$gi = "$csgo\gameinfo.gi"
if ((Get-LinkCount $gi) -ne 1) { throw "$gi is hard-linked to another file; refusing to modify it." }
$lines = [IO.File]::ReadAllLines($gi)
if (-not ($lines -match 'csgo/addons/metamod')) {
    $i = 0
    while ($i -lt $lines.Count -and $lines[$i] -notmatch '^\s*Game\s+csgo(\s|$)') { $i++ }
    if ($i -eq $lines.Count) { throw "Could not find the 'Game csgo' search path in $gi" }
    $patched = @($lines[0..($i - 1)]) + "`t`t`tGame`tcsgo/addons/metamod" + @($lines[$i..($lines.Count - 1)])
    [IO.File]::WriteAllLines($gi, $patched, (New-Object Text.UTF8Encoding $false))
    Write-Host "Added Metamod to server gameinfo.gi"
}

# --- 6. Verify the real install is untouched ----------------------------------------------
if (Select-String -LiteralPath "$ClientDir\game\csgo\gameinfo.gi" -Pattern 'metamod' -Quiet) {
    throw "WARNING: your CS2 install's gameinfo.gi mentions Metamod. Verify game files in Steam before playing!"
}
Write-Host "OK: your CS2 install is unmodified. Server ready at $ServerDir"
