# Creates or updates a separate CS2 dedicated-server folder from your Steam install, then
# installs/updates Metamod + CounterStrikeSharp to their latest builds. Re-run after every CS2
# update (CS2 updates break CounterStrikeSharp until a matching release is out). Stop the server first.
#
# Safety: only .vpk game data is hard-linked (shared with your install, never written to).
# Everything else is copied as a new file, so modding the server's gameinfo.gi and addons
# can never change your real game install.
param(
    [string]$ClientDir = 'E:\SteamLibrary\steamapps\common\Counter-Strike Global Offensive',
    [string]$ServerDir = (Join-Path $PSScriptRoot '..\cs2-server'),
    [string]$CssVersion = 'latest'  # or pin one, e.g. 1.0.378
)
$ErrorActionPreference = 'Stop'
$ClientDir = [IO.Path]::GetFullPath($ClientDir).TrimEnd('\')
$ServerDir = [IO.Path]::GetFullPath($ServerDir).TrimEnd('\')

if (-not (Test-Path "$ClientDir\game\bin\win64\cs2.exe")) { throw "CS2 not found at $ClientDir" }
if ($ServerDir.StartsWith($ClientDir, [StringComparison]::OrdinalIgnoreCase)) { throw "Server folder must be outside the CS2 install." }
if ((Split-Path -Qualifier $ClientDir) -ne (Split-Path -Qualifier $ServerDir)) { throw "Server folder must be on the same drive as CS2 (hard links)." }

function Get-LinkCount([string]$Path) {
    (fsutil hardlink list $Path | Measure-Object).Count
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
if ($CssVersion -eq 'latest') {
    $release = curl.exe -fsSL https://api.github.com/repos/roflmuffin/CounterStrikeSharp/releases/latest | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0) { throw "Could not resolve the latest CounterStrikeSharp release" }
    $CssVersion = $release.tag_name.TrimStart('v')
}
$marker = "$csgo\addons\counterstrikesharp\.installed-version"
if (-not (Test-Path $marker) -or (Get-Content $marker) -ne $CssVersion) {
    Write-Host "Installing CounterStrikeSharp $CssVersion"
    $url = "https://github.com/roflmuffin/CounterStrikeSharp/releases/download/v$CssVersion/counterstrikesharp-with-runtime-windows-$CssVersion.zip"
    curl.exe -fsSL -o "$tmp\css.zip" $url
    if ($LASTEXITCODE -ne 0) { throw "CounterStrikeSharp download failed" }
    tar.exe -xf "$tmp\css.zip" -C $csgo
    Set-Content -LiteralPath $marker -Value $CssVersion
}
Remove-Item -Recurse -Force $tmp

# --- 4. Add Metamod to the server's gameinfo.gi -------------------------------------------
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

# --- 5. Verify the real install is untouched ----------------------------------------------
if (Select-String -LiteralPath "$ClientDir\game\csgo\gameinfo.gi" -Pattern 'metamod' -Quiet) {
    throw "WARNING: your CS2 install's gameinfo.gi mentions Metamod. Verify game files in Steam before playing!"
}
Write-Host "OK: your CS2 install is unmodified. Server ready at $ServerDir"
