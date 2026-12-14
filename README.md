# InstaSmoke practice server

Local CS2 dedicated server with a CounterStrikeSharp plugin that teleports you to any spawn
on the current map, for practicing instasmokes from every spawn.

The server is a separate folder built from your Steam CS2 install: `.vpk` game data is
hard-linked (no extra disk space), everything else is copied (about 2 GB). Metamod,
CounterStrikeSharp and the skin plugins are installed only there — your real CS2 install is never
modified. Hard links only work within one drive, so the server folder is on CS2's drive:
`cs2-server/` in this repo if the repo is there too, otherwise `csspawn-server` at the root of that
drive (e.g. `E:\csspawn-server`).

## First-time setup

You need Windows 10 or 11 with CS2 installed through Steam. Then:

1. **Install [Git](https://git-scm.com/download/win) and [Docker Desktop](https://www.docker.com/products/docker-desktop/)**,
   and start Docker Desktop. It may ask to turn on WSL 2 and restart. Docker builds the plugin
   and runs the skins database and website, so you don't need .NET or PHP on Windows.
2. **Clone the repo** onto any drive:
   ```powershell
   cd D:\
   git clone https://github.com/b1nswing/csspawn.git
   cd csspawn
   ```
3. **Allow PowerShell scripts** (once per Windows user):
   `Set-ExecutionPolicy -Scope CurrentUser RemoteSigned`
4. **Build the server:** `.\scripts\setup-server.ps1`. The first run asks for your CS2 folder:
   paste its path (`...\steamapps\common\Counter-Strike Global Offensive`, or the path of `cs2.exe`
   inside it), or press Enter to use the one it found in your Steam libraries. It then builds the
   server folder on CS2's drive (about 2 GB there) and installs Metamod, CounterStrikeSharp and the
   skin plugins. Both paths are saved in `.env`, so later runs and the other scripts don't ask again.
   To change them, pass `-ClientDir "<CS2 folder>"` or `-ServerDir "<folder on CS2's drive>"`.
5. **Build the InstaSmoke plugin:** `.\scripts\deploy.ps1`. The first run downloads the .NET SDK
   image.
6. **Start:** `.\scripts\start-server.ps1`. The first run downloads the database and website
   images. Quit FACEIT first, or Windows refuses with "Access is denied".
7. **Join:** in CS2, open the console, type `connect 127.0.0.1:27015` and join a team. Pick
   skins at http://localhost:8081.

## Everyday use

```powershell
.\scripts\start-server.ps1           # skins database + website, then the server console window (optional: -Map de_inferno)
.\scripts\deploy.ps1                 # rebuild + install the plugin after code changes (hot-reloads on a running server)
.\scripts\rcon.ps1 css_plugins list  # send a server command
```

Stop the server by closing its console window. The skins database and website keep running:
`docker compose stop db web`. start-server starts Docker Desktop if it isn't running, because
skins only load when the database is up before the server (the practice features work without it).
Keep FACEIT AC closed while practicing. A competitive matchmaking cooldown doesn't stop you joining:
start-server sets `sv_kick_players_with_cooldown 0`.

## Commands (chat)

| Command | What it does |
|---|---|
| `!spawns` | List T/CT spawns on this map, grouped by spawn priority |
| `!t3`, `!ct2` | Teleport to that spawn, facing the spawn's direction |
| `!next` / `!prev` | Cycle through spawns of the current side |
| ping near a spawn | Snap to the nearest spawn (within ~300 units) |
| ping anywhere else | Clear all utility (flying, smoking, burning) |
| `!clear` | Clear all utility |
| `!ping [on\|off]` | Toggle both ping actions |
| `!show [on\|off]` | Toggle spawn markers: squares on the floor + labels. Orange T, blue CT; priority-0 spawns are bright with a double outline, extra spawns are dim and thin; green = the spawn you're on |
| `!r` / `!rethrow` | Rethrow your last grenade (same spot, same velocity) |
| `!save` | Save your position + view angle as your checkpoint (overwrites the previous one) |
| `!tp` | Teleport back to your checkpoint |
| `!smoke` | Give yourself a smoke |
| `!practice` | Re-apply practice settings (restarts the round) |
| `!map mirage` | Change map (`de_` is added if no prefix) |
| `!rcon <command>` | Run any server command, e.g. `!rcon mp_roundtime 5` (only from this PC) |
| `!commands` | Show this list in game |

Practice settings (infinite ammo, one of each grenade, grenade trail + utility camera, no freezetime,
buy anywhere, respawn, no bots, no ping cooldown) are applied automatically on every map load. Players are immortal, and
utility damage is reported in chat instead (HP after armor, e.g. `HE → b1nswing: 57 HP (-13 armor)`;
fire is summed per burn).

Two timers report in your chat:

- **Utility:** each grenade you throw or rethrow reports its time in the air, from release to first
  bounce, and when it went off, e.g. `Smoke: 1.92s in the air, went off at 2.70s`. A grenade that goes
  off without bouncing only shows the first number.
- **Spawn run:** after a spawn or spawn teleport, the time from your first move to your first gun shot,
  e.g. `First move → first shot: 3.42s`. Knives and grenades don't stop it, and `!tp` cancels it.

Rethrow on a key (CS2 console, saved by CS2): `bind "j" "css_r"`. Same for checkpoints:
`bind "k" "css_save"` and `bind "l" "css_tp"`.
Binding `sv_rethrow_last_grenade` directly does not work on dedicated servers: clients aren't
allowed to run it (not FCVAR_CLIENT_CAN_EXECUTE), so the plugin runs it on the player's behalf.

## Skins

Server-side skins with [WeaponPaints](https://github.com/Nereziel/cs2-WeaponPaints): you see them
on this server only, and your real inventory doesn't change. Choices are stored in a MariaDB
database in Docker, so Docker Desktop must be running when you start the server.

- **Website**: http://localhost:8081 ([skins/site](skins/site)).
  - **Sign in** through Steam: the official steamcommunity.com page, and the site only gets your SteamID.
  - **Layout:** like the buy menu, one side at a time. Equipment (knife, gloves, agent, music kit, pin), then pistols, SMGs, rifles and heavy.
  - **Picking:** click an item to search its finishes and set wear, pattern seed, name tag and StatTrak.
  - **Sides:** "Save to both sides" (on by default) applies a change to T and CT.
  - **In game:** saves show up straight away, because the site runs `wp_refresh` on the server over RCON.
- **In game**:
  - `!skins`: paint only, Factory New.
  - `!knife`, `!gloves`, `!agents`, `!music`, `!pin`.
  - `!st`: toggle StatTrak on the held weapon.
  - `!wp`: reload your choices.

WeaponPaints marks your weapons as items from your own inventory. Your CS2 client can't find them
there, so it won't let you switch to them with the scroll wheel; number keys still work. InstaSmoke
clears that owner mark on each weapon WeaponPaints touches, and the skins still show.

Valve's server guidelines forbid giving players items they don't own. That's why setup turns off
CounterStrikeSharp's `FollowCS2ServerGuidelines`. Valve enforces the guidelines by banning
server login tokens (GSLT), and this LAN server doesn't use one. Never use a client-side skin
changer: it modifies your game, and VAC bans for it.

## After a CS2 update

Close the server and run `.\scripts\setup-server.ps1`. It re-syncs game files and updates Metamod,
CounterStrikeSharp and WeaponPaints to their latest builds.

WeaponPaints can break after an update too: skins stop applying, or the crash is in WeaponPaints.
Wait for a new WeaponPaints build. Until then, practice without it by moving
`game\csgo\addons\counterstrikesharp\plugins\WeaponPaints` in the server folder out of the plugins
folder.

If Steam moves CS2 to another drive, run setup again: it asks for the new CS2 folder and builds a
new server folder on that drive. Then run `.\scripts\deploy.ps1` to put the InstaSmoke plugin in
the new server, and delete the old server folder.

CS2 updates usually break CounterStrikeSharp: the server then crashes (often when you join) in
`counterstrikesharp.dll`. If setup already installed the latest release, wait for a new one that
mentions the game update (https://github.com/roflmuffin/CounterStrikeSharp/releases), usually a few
days, then run setup again. Close FACEIT before starting the server, or Windows reports "Access is denied".
