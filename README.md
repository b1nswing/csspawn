# InstaSmoke practice server

Local CS2 dedicated server with a CounterStrikeSharp plugin that teleports you to any spawn
on the current map, for practicing instasmokes from every spawn.

The server lives in `cs2-server/`, built from your Steam CS2 install: `.vpk` game data is
hard-linked (no extra disk space), everything else is copied. Metamod and CounterStrikeSharp
are installed only there — your real CS2 install is never modified.

## Run

```powershell
.\scripts\setup-server.ps1           # first time, and after every CS2 update
.\scripts\start-server.ps1           # opens the server console window (optional: -Map de_inferno)
.\scripts\deploy.ps1                 # build + install the plugin (hot-reloads on a running server)
.\scripts\rcon.ps1 css_plugins list  # send a server command
```

In CS2: open the console and `connect 127.0.0.1:27015`, then join a team.
Keep FACEIT AC closed while practicing (not required, just a precaution).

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

Practice settings (infinite ammo, grenade trail + utility camera, no freezetime, buy anywhere, respawn,
no bots, no ping cooldown) are applied automatically on every map load. Players are immortal, and
utility damage is reported in chat instead (HP after armor, e.g. `HE → b1nswing: 57 HP (-13 armor)`;
fire is summed per burn).

Rethrow on a key (CS2 console, saved by CS2): `bind "j" "css_r"`. Same for checkpoints:
`bind "k" "css_save"` and `bind "l" "css_tp"`.
Binding `sv_rethrow_last_grenade` directly does not work on dedicated servers: clients aren't
allowed to run it (not FCVAR_CLIENT_CAN_EXECUTE), so the plugin runs it on the player's behalf.

## After a CS2 update

Close the server and run `.\scripts\setup-server.ps1`. It re-syncs game files and updates Metamod and
CounterStrikeSharp to their latest builds.

CS2 updates usually break CounterStrikeSharp: the server then crashes (often when you join) in
`counterstrikesharp.dll`. If setup already installed the latest release, wait for a new one that
mentions the game update (https://github.com/roflmuffin/CounterStrikeSharp/releases), usually a few
days, then run setup again. Close FACEIT before starting the server, or Windows reports "Access is denied".
