using System.Drawing;
using System.Text.RegularExpressions;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Memory;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;

namespace InstaSmoke;

public record Spawn(CsTeam Team, int Number, float X, float Y, float Z, float Yaw, int Priority)
{
    public string Label => $"{(Team == CsTeam.Terrorist ? "T" : "CT")}{Number}";
}

public record Checkpoint(float X, float Y, float Z, float Pitch, float Yaw);

public class InstaSmokePlugin : BasePlugin
{
    public override string ModuleName => "InstaSmoke";
    public override string ModuleVersion => "0.1.0";
    public override string ModuleDescription => "Spawn teleports for instasmoke practice";

    private const int MaxSpawnCommands = 20;
    private const float PingSnapRadius = 300f;
    private static readonly string Prefix = $" {ChatColors.Green}[InstaSmoke]{ChatColors.Default}";

    private static readonly string[] PracticeSettings =
    {
        "sv_cheats 1",
        "bot_kick", "bot_quota 0",
        "mp_limitteams 0", "mp_autoteambalance 0",
        "mp_freezetime 0",
        "mp_roundtime 60", "mp_roundtime_defuse 60", "mp_roundtime_hostage 60",
        "mp_maxmoney 60000", "mp_startmoney 60000",
        "mp_buytime 9999", "mp_buy_anywhere 1",
        "mp_respawn_on_death_t 1", "mp_respawn_on_death_ct 1",
        "mp_ignore_round_win_conditions 1",
        "sv_infinite_ammo 1",
        "ammo_grenade_limit_total 5", "ammo_grenade_limit_default 1", "ammo_grenade_limit_flashbang 1",
        "sv_grenade_trajectory_prac_trailtime 8",  // game caps it at 8
        "sv_grenade_trajectory_prac_pipreview 1",
        "player_ping_token_cooldown 0",  // pings drive teleport/clear, so no 5-ping limit
        "mp_warmup_end",
        "mp_restartgame 1",
    };

    private static readonly string[] UtilityEntities =
    {
        "smokegrenade_projectile", "flashbang_projectile", "hegrenade_projectile",
        "molotov_projectile", "decoy_projectile", "inferno",
    };

    private const float MarkerHalfSize = 16f;  // player hull is 32x32
    private const float MainBeamWidth = 2.5f;
    private const float ExtraBeamWidth = 1f;
    private static readonly TraceOptions FloorTraceOptions = new()
    {
        InteractsWith = Contents.Solid | Contents.WorldGeometry | Contents.StaticLevel,
    };
    private static readonly Color TColor = Color.FromArgb(255, 255, 170, 40);
    private static readonly Color CtColor = Color.FromArgb(255, 70, 150, 255);
    private static readonly Color CurrentColor = Color.FromArgb(255, 60, 255, 90);

    // Last spawn each player teleported to, keyed by player slot (for !next / !prev).
    private readonly Dictionary<int, Spawn> _lastSpawn = new();
    private bool _pingTeleport = true;
    private readonly HashSet<int> _pingEventSlots = new();  // players whose last ping produced a ping event
    private bool _showMarkers = true;

    // One checkpoint per player (by slot); !save overwrites it. Cleared on map change.
    private readonly Dictionary<int, Checkpoint> _checkpoints = new();

    private const int DamageBufferHealth = 10000;
    private const int MaxHealth = 100;
    private static readonly Dictionary<string, string> UtilityNames = new()
    {
        ["hegrenade_projectile"] = "HE",
        ["inferno"] = "Fire",
        ["molotov_projectile"] = "Molotov hit",
        ["flashbang_projectile"] = "Flash hit",
        ["smokegrenade_projectile"] = "Smoke hit",
        ["decoy_projectile"] = "Decoy",
    };

    private record Burn(int Health, int Armor, float Started, CounterStrikeSharp.API.Modules.Timers.Timer? Timer);

    private readonly Dictionary<uint, (int Health, int Armor)> _healthBeforeHit = new();
    private readonly Dictionary<uint, Burn> _burns = new();  // ongoing fire damage per pawn

    private record Flying(CBaseCSGrenadeProjectile Projectile, float ThrownAt)
    {
        public float? BouncedAt { get; set; }
    }

    private readonly Dictionary<uint, Flying> _flying = new();  // grenades that haven't gone off yet, by entity index

    private static readonly string[] NotGuns = { "knife", "bayonet", "grenade", "flashbang", "molotov", "decoy", "c4" };
    private readonly Dictionary<int, float?> _firstMove = new();  // per slot: set at a spawn, null until they move

    // Ring beams per spawn label (e.g. "T3"), plus every marker entity for cleanup.
    private readonly Dictionary<string, List<CBeam>> _rings = new();
    private readonly List<CBaseEntity> _markerEntities = new();

    public override void Load(bool hotReload)
    {
        RegisterListener<Listeners.OnMapStart>(_ =>
        {
            _lastSpawn.Clear();
            _checkpoints.Clear();
            _rings.Clear();
            _markerEntities.Clear();
            _flying.Clear();
            _firstMove.Clear();
            AddTimer(2.0f, ApplyPracticeSettings);
        });

        AddCommandListener("player_ping", OnPingCommand);
        RegisterListener<Listeners.OnPlayerTakeDamagePre>(OnPlayerTakeDamagePre);
        RegisterListener<Listeners.OnPlayerTakeDamagePost>(OnPlayerTakeDamagePost);
        RegisterListener<Listeners.OnEntitySpawned>(OnEntitySpawned);
        RegisterListener<Listeners.OnEntityDeleted>(entity => _flying.Remove(entity.Index));
        RegisterListener<Listeners.OnTick>(OnTick);

        if (hotReload)
        {
            Server.NextFrame(DrawMarkers);
            // Undo leftovers from older builds: TakesDamage=false, or health stuck at the buffer value.
            Server.NextFrame(() =>
            {
                foreach (var pawn in Utilities.GetPlayers().Select(p => p.PlayerPawn.Value).OfType<CCSPlayerPawn>())
                {
                    pawn.TakesDamage = true;
                    if (pawn.Health > MaxHealth)
                    {
                        pawn.Health = MaxHealth;
                        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iHealth");
                    }
                }
            });
        }

        // !t1..!t20 and !ct1..!ct20
        foreach (var n in Enumerable.Range(1, MaxSpawnCommands))
        {
            AddCommand($"css_t{n}", $"Teleport to T spawn {n}", (p, info) => TeleportToNumber(p, info, CsTeam.Terrorist, n));
            AddCommand($"css_ct{n}", $"Teleport to CT spawn {n}", (p, info) => TeleportToNumber(p, info, CsTeam.CounterTerrorist, n));
        }
    }

    public override void Unload(bool hotReload) => ClearMarkers();

    [ConsoleCommand("css_spawns", "List spawns on this map")]
    public void OnSpawns(CCSPlayerController? player, CommandInfo info)
    {
        foreach (var team in new[] { CsTeam.Terrorist, CsTeam.CounterTerrorist })
        {
            var spawns = GetSpawns(team);
            var groups = spawns
                .GroupBy(s => s.Priority)
                .Select(g => $"[p{g.Key}] " + string.Join(" ", g.Select(s => s.Number)));
            var name = team == CsTeam.Terrorist ? "T" : "CT";
            info.ReplyToCommand($"{Prefix} {name} ({spawns.Count}): {string.Join("  ", groups)}");
        }
        info.ReplyToCommand($"{Prefix} Use !t<n> / !ct<n>, !next, !prev, or ping near a spawn.");
    }

    [ConsoleCommand("css_next", "Teleport to the next spawn")]
    public void OnNext(CCSPlayerController? player, CommandInfo info) => Step(player, +1);

    [ConsoleCommand("css_prev", "Teleport to the previous spawn")]
    public void OnPrev(CCSPlayerController? player, CommandInfo info) => Step(player, -1);

    [ConsoleCommand("css_ping", "Toggle ping-to-teleport: !ping [on|off]")]
    public void OnPing(CCSPlayerController? player, CommandInfo info)
    {
        var arg = info.GetArg(1).ToLowerInvariant();
        _pingTeleport = arg switch
        {
            "on" or "1" => true,
            "off" or "0" => false,
            _ => !_pingTeleport,
        };
        info.ReplyToCommand($"{Prefix} Ping teleport {(_pingTeleport ? "ON" : "OFF")}");
    }

    [ConsoleCommand("css_show", "Toggle spawn markers: !show [on|off]")]
    public void OnShow(CCSPlayerController? player, CommandInfo info)
    {
        var arg = info.GetArg(1).ToLowerInvariant();
        _showMarkers = arg switch
        {
            "on" or "1" => true,
            "off" or "0" => false,
            _ => !_showMarkers,
        };
        DrawMarkers();
        info.ReplyToCommand($"{Prefix} Spawn markers {(_showMarkers ? "ON" : "OFF")}");
    }

    [ConsoleCommand("css_save", "Save your position as the checkpoint (replaces the old one)")]
    public void OnSaveCheckpoint(CCSPlayerController? player, CommandInfo info)
    {
        var pawn = player?.PlayerPawn.Value;
        if (player == null || !player.PawnIsAlive || pawn?.AbsOrigin == null)
            return;

        var origin = pawn.AbsOrigin;
        var angles = pawn.EyeAngles;
        _checkpoints[player.Slot] = new Checkpoint(origin.X, origin.Y, origin.Z, angles.X, angles.Y);
        info.ReplyToCommand($"{Prefix} Checkpoint saved. !tp to return.");
    }

    [ConsoleCommand("css_tp", "Teleport to your checkpoint")]
    public void OnTeleportCheckpoint(CCSPlayerController? player, CommandInfo info)
    {
        var pawn = player?.PlayerPawn.Value;
        if (player == null || pawn == null)
            return;
        if (!player.PawnIsAlive)
        {
            info.ReplyToCommand($"{Prefix} Join a team and be alive to teleport.");
            return;
        }
        if (!_checkpoints.TryGetValue(player.Slot, out var checkpoint))
        {
            info.ReplyToCommand($"{Prefix} No checkpoint yet. Use !save first.");
            return;
        }

        pawn.Teleport(new Vector(checkpoint.X, checkpoint.Y, checkpoint.Z),
            new QAngle(checkpoint.Pitch, checkpoint.Yaw, 0), new Vector(0, 0, 0));
        _firstMove.Remove(player.Slot);  // not a run from a spawn
    }

    [ConsoleCommand("css_smoke", "Give yourself a smoke grenade")]
    public void OnSmoke(CCSPlayerController? player, CommandInfo info)
    {
        if (player is { PawnIsAlive: true })
            player.GiveNamedItem("weapon_smokegrenade");
    }

    [ConsoleCommand("css_practice", "Re-apply practice settings (restarts the round)")]
    public void OnPractice(CCSPlayerController? player, CommandInfo info) => ApplyPracticeSettings();

    [ConsoleCommand("css_map", "Change map: !map mirage")]
    [CommandHelper(minArgs: 1, usage: "<map>")]
    public void OnMap(CCSPlayerController? player, CommandInfo info)
    {
        var map = info.GetArg(1).ToLowerInvariant();
        if (!Regex.IsMatch(map, "^[a-z0-9_]+$"))
        {
            info.ReplyToCommand($"{Prefix} Invalid map name.");
            return;
        }
        if (!map.Contains('_'))
            map = "de_" + map;
        if (!Server.IsMapValid(map))
        {
            info.ReplyToCommand($"{Prefix} Map {map} not found.");
            return;
        }
        Server.ExecuteCommand($"changelevel {map}");
    }

    [ConsoleCommand("css_rcon", "Run a server command: !rcon mp_restartgame 1")]
    [CommandHelper(minArgs: 1, usage: "<command>")]
    public void OnRcon(CCSPlayerController? player, CommandInfo info)
    {
        // Only players on this PC; the server is LAN-visible and has no password.
        if (player != null && player.IpAddress?.StartsWith("127.0.0.1") != true)
        {
            info.ReplyToCommand($"{Prefix} !rcon only works from the server's own PC.");
            return;
        }
        Server.ExecuteCommand(info.ArgString);
        info.ReplyToCommand($"{Prefix} Ran: {info.ArgString}");
    }

    [ConsoleCommand("css_commands", "List InstaSmoke commands")]
    public void OnCommands(CCSPlayerController? player, CommandInfo info)
    {
        info.ReplyToCommand($"{Prefix} !spawns  !t<n>  !ct<n>  !next  !prev  !ping [on|off]  !show [on|off]  !clear  !r(ethrow)  !save  !tp  !smoke  !practice  !map <name>  !rcon <command>");
    }

    // A round restart cleans up plugin-created entities, so markers are redrawn every round.
    [GameEventHandler]
    public HookResult OnRoundStart(EventRoundStart @event, GameEventInfo info)
    {
        Server.NextFrame(DrawMarkers);
        return HookResult.Continue;
    }

    // Pinging the sky or out of range sends the command but creates no ping (no player_ping event).
    // If no event follows shortly, treat it as a ping to nowhere and clear utility.
    private HookResult OnPingCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (!_pingTeleport || player is not { IsValid: true })
            return HookResult.Continue;
        var slot = player.Slot;
        _pingEventSlots.Remove(slot);
        AddTimer(0.1f, () =>
        {
            if (!_pingEventSlots.Contains(slot) && player.IsValid)
                player.PrintToChat($"{Prefix} Cleared {ClearUtility()} utility");
        });
        return HookResult.Continue;
    }

    [GameEventHandler]
    public HookResult OnPlayerPing(EventPlayerPing @event, GameEventInfo info)
    {
        var player = @event.Userid;
        if (player != null)
            _pingEventSlots.Add(player.Slot);
        if (!_pingTeleport || player is not { IsValid: true, PawnIsAlive: true })
            return HookResult.Continue;

        var nearest = GetSpawns(CsTeam.Terrorist)
            .Concat(GetSpawns(CsTeam.CounterTerrorist))
            .MinBy(s => DistanceSquared(s, @event.X, @event.Y, @event.Z));
        if (nearest != null && DistanceSquared(nearest, @event.X, @event.Y, @event.Z) <= PingSnapRadius * PingSnapRadius)
            TeleportTo(player, nearest);
        else
            player.PrintToChat($"{Prefix} Cleared {ClearUtility()} utility");

        return HookResult.Continue;
    }

    [ConsoleCommand("css_rethrow", "Rethrow the last grenade")]
    [ConsoleCommand("css_r", "Rethrow the last grenade")]
    public void OnRethrow(CCSPlayerController? player, CommandInfo info)
    {
        // The game command needs a player as the thrower, and clients may not run it themselves
        // on a dedicated server, so run it on their behalf.
        player ??= Utilities.GetPlayers().FirstOrDefault(p => !p.IsBot);
        player?.ExecuteClientCommandFromServer("sv_rethrow_last_grenade");
    }

    // WeaponPaints (skins) gives weapons a made-up item ID plus your account ID, so they look like items
    // from your own inventory. Your CS2 client can't find them there and skips them when you scroll to
    // switch weapons (number keys still work); without the account ID they scroll normally.
    // WeaponPaints applies skins when a weapon is given and again a frame later, and re-applies them to
    // all your weapons when you pick up a knife. All of these come with item_pickup, so clean up after it.
    [GameEventHandler]
    public HookResult OnItemPickup(EventItemPickup @event, GameEventInfo info)
    {
        var player = @event.Userid;
        if (player is not { IsValid: true, IsBot: false })
            return HookResult.Continue;
        AddTimer(0.1f, () =>
        {
            var weapons = player.IsValid ? player.PlayerPawn.Value?.WeaponServices?.MyWeapons : null;
            if (weapons == null)
                return;
            foreach (var weapon in weapons.Select(h => h.Value).OfType<CBasePlayerWeapon>().Where(w => w.IsValid))
                ClearMadeUpOwner(weapon);
        });
        return HookResult.Continue;
    }

    private const ulong FirstMadeUpItemId = 65578;  // WeaponPaints counts up from here each map
    private const ulong LastMadeUpItemId = FirstMadeUpItemId + 10_000_000;  // real item IDs are far larger

    private static void ClearMadeUpOwner(CBasePlayerWeapon weapon)
    {
        var item = weapon.AttributeManager.Item;
        if (item.AccountID == 0 || item.ItemID < FirstMadeUpItemId || item.ItemID > LastMadeUpItemId)
            return;
        item.AccountID = 0;
        var itemOffset = Schema.GetSchemaOffset("CEconEntity", "m_AttributeManager")
                       + Schema.GetSchemaOffset("CAttributeContainer", "m_Item");
        Utilities.SetStateChanged(weapon, "CEconItemView", "m_iAccountID", itemOffset);
    }

    // The game counts what you buy each round and refuses a grenade once you've bought as many as
    // ammo_grenade_limit_* lets you carry, even if you dropped them; mp_weapons_allow_typecount doesn't
    // change that. Forgetting each purchase leaves only the carry limit, so dropping lets you buy again.
    [GameEventHandler]
    public HookResult OnItemPurchase(EventItemPurchase @event, GameEventInfo info)
    {
        var player = @event.Userid;
        if (player is not { IsValid: true, IsBot: false })
            return HookResult.Continue;
        Server.NextFrame(() =>
        {
            var pawn = player.IsValid ? player.PlayerPawn.Value : null;
            if (pawn?.ActionTrackingServices == null)
                return;
            pawn.ActionTrackingServices.WeaponPurchasesThisRound.WeaponPurchases.RemoveAll();
            Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_pActionTrackingServices");
        });
        return HookResult.Continue;
    }

    // Utility air time starts when the projectile appears, so it skips the time you hold the grenade
    // and also works for rethrows, which don't send grenade_thrown.
    private void OnEntitySpawned(CEntityInstance entity)
    {
        if (entity.DesignerName.EndsWith("_projectile"))
            _flying[entity.Index] = new Flying(entity.As<CBaseCSGrenadeProjectile>(), Server.CurrentTime);
    }

    private void OnTick()
    {
        foreach (var grenade in _flying.Values.Where(g => g.BouncedAt == null && g.Projectile.IsValid && g.Projectile.Bounces > 0))
            grenade.BouncedAt = Server.CurrentTime;

        foreach (var slot in _firstMove.Where(m => m.Value == null).Select(m => m.Key).ToList())
        {
            if (Utilities.GetPlayerFromSlot(slot)?.PlayerPawn.Value?.AbsVelocity.Length2D() > 1f)
                _firstMove[slot] = Server.CurrentTime;
        }
    }

    [GameEventHandler]
    public HookResult OnSmokeDetonate(EventSmokegrenadeDetonate @event, GameEventInfo info) => ReportAirTime((uint)@event.Entityid, @event.Userid, "Smoke");

    [GameEventHandler]
    public HookResult OnFlashDetonate(EventFlashbangDetonate @event, GameEventInfo info) => ReportAirTime((uint)@event.Entityid, @event.Userid, "Flash");

    [GameEventHandler]
    public HookResult OnHeDetonate(EventHegrenadeDetonate @event, GameEventInfo info) => ReportAirTime((uint)@event.Entityid, @event.Userid, "HE");

    [GameEventHandler]
    public HookResult OnDecoyStarted(EventDecoyStarted @event, GameEventInfo info) => ReportAirTime((uint)@event.Entityid, @event.Userid, "Decoy");

    // molotov_detonate doesn't say which grenade it was, so take the thrower's oldest flying molotov.
    [GameEventHandler]
    public HookResult OnMolotovDetonate(EventMolotovDetonate @event, GameEventInfo info)
    {
        var thrower = @event.Userid?.PlayerPawn.Value?.Index;
        var molotov = _flying.Values
            .Where(g => g.Projectile.IsValid && g.Projectile.DesignerName == "molotov_projectile" && g.Projectile.Thrower.Value?.Index == thrower)
            .MinBy(g => g.ThrownAt);
        return molotov == null ? HookResult.Continue : ReportAirTime(molotov.Projectile.Index, @event.Userid, "Molotov");
    }

    private HookResult ReportAirTime(uint index, CCSPlayerController? player, string name)
    {
        if (!_flying.Remove(index, out var grenade) || player is not { IsValid: true })
            return HookResult.Continue;
        var wentOff = Server.CurrentTime - grenade.ThrownAt;
        var bounce = grenade.BouncedAt - grenade.ThrownAt;
        var text = bounce == null
            ? $"{ChatColors.Yellow}{wentOff:F2}s{ChatColors.Default} in the air"
            : $"{ChatColors.Yellow}{bounce:F2}s{ChatColors.Default} in the air, went off at {wentOff:F2}s";
        player.PrintToChat($"{Prefix} {name}: {text}");
        Logger.LogInformation("{Name} went off at {WentOff:F2}s, first bounce: {Bounce}", name, wentOff, bounce?.ToString("F2") ?? "none");
        return HookResult.Continue;
    }

    // The next frame, because a respawning player can still have the speed they died or restarted with.
    [GameEventHandler]
    public HookResult OnPlayerSpawn(EventPlayerSpawn @event, GameEventInfo info)
    {
        var player = @event.Userid;
        if (player is { IsValid: true, IsBot: false })
            Server.NextFrame(() => _firstMove[player.Slot] = null);
        return HookResult.Continue;
    }

    [GameEventHandler]
    public HookResult OnWeaponFire(EventWeaponFire @event, GameEventInfo info)
    {
        var player = @event.Userid;
        if (player is not { IsValid: true } || !_firstMove.TryGetValue(player.Slot, out var movedAt) || movedAt == null
            || NotGuns.Any(name => @event.Weapon.Contains(name)))
            return HookResult.Continue;
        _firstMove.Remove(player.Slot);
        var seconds = Server.CurrentTime - movedAt.Value;
        player.PrintToChat($"{Prefix} First move → first shot: {ChatColors.Yellow}{seconds:F2}s");
        Logger.LogInformation("First move to first shot: {Seconds:F2}s ({Weapon})", seconds, @event.Weapon);
        return HookResult.Continue;
    }

    // Immortality + damage report: before each hit, lift health so nothing can kill or cap the
    // damage; after it, report what the hit took (armor already applied) and restore health/armor.
    private HookResult OnPlayerTakeDamagePre(CCSPlayerPawn pawn, CTakeDamageInfo info)
    {
        _healthBeforeHit[pawn.Index] = (Math.Min(pawn.Health, MaxHealth), pawn.ArmorValue);
        pawn.Health = DamageBufferHealth;
        return HookResult.Continue;
    }

    // Note: `result` arrives as a null pointer in this CSS build, so damage is measured from the
    // health buffer instead.
    private void OnPlayerTakeDamagePost(CCSPlayerPawn pawn, CTakeDamageInfo info, CTakeDamageResult result)
    {
        if (!_healthBeforeHit.Remove(pawn.Index, out var before))
            return;
        var healthLost = DamageBufferHealth - pawn.Health;
        var armorLost = before.Armor - pawn.ArmorValue;
        pawn.Health = before.Health;
        pawn.ArmorValue = before.Armor;
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iHealth");
        Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_ArmorValue");

        var inflictor = info.Inflictor.Value?.DesignerName ?? "";
        if (!UtilityNames.TryGetValue(inflictor, out var utility))
            return;
        var victim = pawn.OriginalController.Value?.PlayerName ?? "player";
        Logger.LogInformation("{Utility} -> {Victim}: {Hp} HP, {Armor} armor", utility, victim, healthLost, armorLost);

        if (inflictor != "inferno")
        {
            Server.PrintToChatAll($"{Prefix} {utility} → {victim}: {ChatColors.Red}{healthLost} HP{ChatColors.Default}{ArmorText(armorLost)}");
            return;
        }

        // Fire hurts in small ticks; add them up and report once the player stops burning.
        var key = pawn.Index;
        var burn = _burns.TryGetValue(key, out var b) ? b : new Burn(0, 0, Server.CurrentTime, null);
        burn.Timer?.Kill();
        var hp = burn.Health + healthLost;
        var armor = burn.Armor + armorLost;
        var started = burn.Started;
        var timer = AddTimer(0.6f, () =>
        {
            _burns.Remove(key);
            var seconds = Server.CurrentTime - started;
            Server.PrintToChatAll($"{Prefix} {utility} → {victim}: {ChatColors.Red}{hp} HP{ChatColors.Default}{ArmorText(armor)} over {seconds:F1}s");
        });
        _burns[key] = new Burn(hp, armor, started, timer);
    }

    private static string ArmorText(int armorLost) => armorLost > 0 ? $" (-{armorLost} armor)" : "";

    [ConsoleCommand("css_clear", "Remove all thrown utility (flying, smoking, burning)")]
    public void OnClear(CCSPlayerController? player, CommandInfo info)
    {
        info.ReplyToCommand($"{Prefix} Cleared {ClearUtility()} utility");
    }

    // Projectiles stay alive while their effect lasts (a smoke cloud is its projectile),
    // so removing them clears both flying and active utility.
    private static int ClearUtility()
    {
        var count = 0;
        foreach (var name in UtilityEntities)
        {
            foreach (var entity in Utilities.FindAllEntitiesByDesignerName<CBaseEntity>(name).Where(e => e.IsValid))
            {
                entity.Remove();
                count++;
            }
        }
        return count;
    }

    private void TeleportToNumber(CCSPlayerController? player, CommandInfo info, CsTeam team, int number)
    {
        if (player == null)
            return;
        var spawns = GetSpawns(team);
        if (number > spawns.Count)
        {
            info.ReplyToCommand($"{Prefix} This map only has {spawns.Count} {(team == CsTeam.Terrorist ? "T" : "CT")} spawns.");
            return;
        }
        TeleportTo(player, spawns[number - 1]);
    }

    private void Step(CCSPlayerController? player, int delta)
    {
        if (player == null)
            return;

        if (!_lastSpawn.TryGetValue(player.Slot, out var last))
        {
            var team = player.Team == CsTeam.CounterTerrorist ? CsTeam.CounterTerrorist : CsTeam.Terrorist;
            var first = GetSpawns(team).FirstOrDefault();
            if (first != null)
                TeleportTo(player, first);
            return;
        }

        var spawns = GetSpawns(last.Team);
        if (spawns.Count == 0)
            return;
        var index = ((last.Number - 1 + delta) % spawns.Count + spawns.Count) % spawns.Count;
        TeleportTo(player, spawns[index]);
    }

    private void TeleportTo(CCSPlayerController player, Spawn spawn)
    {
        var pawn = player.PlayerPawn.Value;
        if (!player.PawnIsAlive || pawn == null)
        {
            player.PrintToChat($"{Prefix} Join a team and be alive to teleport.");
            return;
        }

        // Land on the floor directly: in a real round you've already dropped during freezetime.
        pawn.Teleport(new Vector(spawn.X, spawn.Y, FloorZ(spawn) + 1f), new QAngle(0, spawn.Yaw, 0), new Vector(0, 0, 0));
        if (_lastSpawn.TryGetValue(player.Slot, out var previous))
            SetRingColor(previous.Label, MarkerColor(previous));
        SetRingColor(spawn.Label, CurrentColor);
        _lastSpawn[player.Slot] = spawn;
        _firstMove[player.Slot] = null;
        player.PrintToChat($"{Prefix} {ChatColors.Yellow}{spawn.Label}{ChatColors.Default} (priority {spawn.Priority})");
    }

    // Spawns are re-read from the map every call so numbering always matches the loaded map.
    // Order (priority, then X, then Y) is stable across sessions, so T3 is always the same spot.
    private static List<Spawn> GetSpawns(CsTeam team)
    {
        var designerName = team == CsTeam.Terrorist ? "info_player_terrorist" : "info_player_counterterrorist";
        return Utilities.FindAllEntitiesByDesignerName<SpawnPoint>(designerName)
            .Where(s => s.IsValid && s.Enabled && s.AbsOrigin != null)
            .Select(s => (Origin: s.AbsOrigin!, Yaw: s.AbsRotation?.Y ?? 0f, s.Priority))
            .OrderBy(s => s.Priority).ThenBy(s => s.Origin.X).ThenBy(s => s.Origin.Y)
            .Select((s, i) => new Spawn(team, i + 1, s.Origin.X, s.Origin.Y, s.Origin.Z, s.Yaw, s.Priority))
            .ToList();
    }

    private static float DistanceSquared(Spawn s, float x, float y, float z)
    {
        float dx = s.X - x, dy = s.Y - y, dz = s.Z - z;
        return dx * dx + dy * dy + dz * dz;
    }

    private void DrawMarkers()
    {
        ClearMarkers();
        if (!_showMarkers)
            return;

        var current = _lastSpawn.Values.Select(s => s.Label).ToHashSet();
        var drops = new List<float>();
        foreach (var spawn in GetSpawns(CsTeam.Terrorist).Concat(GetSpawns(CsTeam.CounterTerrorist)))
        {
            var main = spawn.Priority == 0;
            var color = current.Contains(spawn.Label) ? CurrentColor : MarkerColor(spawn);
            var floorZ = FloorZ(spawn);
            drops.Add(spawn.Z - floorZ);
            var floor = floorZ + 0.5f;  // just above the floor to avoid z-fighting
            var width = main ? MainBeamWidth : ExtraBeamWidth;

            // Main spawns get a double outline so they stand out from the extra ones.
            var beams = new List<CBeam>();
            beams.AddRange(DrawSquare(spawn.X, spawn.Y, floor, MarkerHalfSize, width, color));
            if (main)
                beams.AddRange(DrawSquare(spawn.X, spawn.Y, floor, MarkerHalfSize - 4f, width, color));
            _rings[spawn.Label] = beams;

            CreateLabel(spawn, floor, main);
        }
        if (drops.Count > 0)
            Logger.LogInformation("Drew {Count} spawn markers; spawn height above floor {Min:F1}..{Max:F1}",
                drops.Count, drops.Min(), drops.Max());
    }

    // Axis-aligned like the player's hull, so the square is exactly where your feet fit.
    private IEnumerable<CBeam> DrawSquare(float x, float y, float z, float half, float width, Color color)
    {
        var corners = new[]
        {
            new Vector(x - half, y - half, z), new Vector(x + half, y - half, z),
            new Vector(x + half, y + half, z), new Vector(x - half, y + half, z),
        };
        for (var i = 0; i < corners.Length; i++)
        {
            var beam = CreateBeam(corners[i], corners[(i + 1) % corners.Length], width, color);
            if (beam != null)
                yield return beam;
        }
    }

    // Spawn origins can float above the floor; trace straight down to find the real ground.
    private static float FloorZ(Spawn spawn)
    {
        var result = Trace.TraceEndShape(
            new Vector(spawn.X, spawn.Y, spawn.Z + 8f),
            new Vector(spawn.X, spawn.Y, spawn.Z - 128f),
            null,
            FloorTraceOptions);
        return result.DidHit() ? result.EndPos.Z : spawn.Z;
    }

    private void ClearMarkers()
    {
        foreach (var entity in _markerEntities.Where(e => e.IsValid))
            entity.Remove();
        _markerEntities.Clear();
        _rings.Clear();
    }

    private CBeam? CreateBeam(Vector start, Vector end, float width, Color color)
    {
        var beam = Utilities.CreateEntityByName<CBeam>("beam");
        if (beam == null)
            return null;
        beam.Render = color;
        beam.Width = width;
        beam.EndPos.X = end.X;
        beam.EndPos.Y = end.Y;
        beam.EndPos.Z = end.Z;
        beam.Teleport(start, new QAngle(0, 0, 0), new Vector(0, 0, 0));
        beam.DispatchSpawn();
        _markerEntities.Add(beam);
        return beam;
    }

    private void CreateLabel(Spawn spawn, float floor, bool main)
    {
        var text = Utilities.CreateEntityByName<CPointWorldText>("point_worldtext");
        if (text == null)
            return;
        text.MessageText = spawn.Label;
        text.Enabled = true;
        text.Fullbright = true;
        text.Color = MarkerColor(spawn);
        text.FontSize = main ? 48 : 28;
        text.WorldUnitsPerPx = 0.25f;
        text.JustifyHorizontal = PointWorldTextJustifyHorizontal_t.POINT_WORLD_TEXT_JUSTIFY_HORIZONTAL_CENTER;
        text.JustifyVertical = PointWorldTextJustifyVertical_t.POINT_WORLD_TEXT_JUSTIFY_VERTICAL_CENTER;
        text.ReorientMode = PointWorldTextReorientMode_t.POINT_WORLD_TEXT_REORIENT_AROUND_UP;
        text.Teleport(new Vector(spawn.X, spawn.Y, floor + (main ? 16f : 12f)), new QAngle(0, 0, 90), new Vector(0, 0, 0));
        text.DispatchSpawn();
        _markerEntities.Add(text);
    }

    private void SetRingColor(string label, Color color)
    {
        if (!_rings.TryGetValue(label, out var ring))
            return;
        foreach (var beam in ring.Where(b => b.IsValid))
        {
            beam.Render = color;
            Utilities.SetStateChanged(beam, "CBaseModelEntity", "m_clrRender");
        }
    }

    // Extra (lower-priority) spawns are drawn much dimmer than the main ones.
    private static Color MarkerColor(Spawn spawn)
    {
        var baseColor = spawn.Team == CsTeam.Terrorist ? TColor : CtColor;
        return spawn.Priority == 0 ? baseColor : Color.FromArgb(255, baseColor.R / 3, baseColor.G / 3, baseColor.B / 3);
    }

    private void ApplyPracticeSettings()
    {
        foreach (var command in PracticeSettings)
            Server.ExecuteCommand(command);
    }
}
