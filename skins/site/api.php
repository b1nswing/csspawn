<?php
// JSON API for the skin picker. Saves go to the WeaponPaints tables, then the server reloads
// you (wp_refresh) so the change shows in game right away.
declare(strict_types=1);
require __DIR__ . '/lib.php';

header('Content-Type: application/json');
set_exception_handler(function (Throwable $e): void {
    $badRequest = $e instanceof InvalidArgumentException || $e instanceof JsonException;
    http_response_code($badRequest ? 400 : 500);
    echo json_encode(['error' => $e->getMessage()]);
});

function reply(array $data, int $status = 200): never
{
    http_response_code($status);
    echo json_encode($data);
    exit;
}

start_session();
$steamid = $_SESSION['steamid'] ?? null;
session_write_close();  // don't hold the session lock while talking to the database
$action = $_GET['action'] ?? '';

if ($action === 'me') {
    reply($steamid ? ['steamid' => $steamid] + $_SESSION['profile'] : ['steamid' => null]);
}
if ($steamid === null) {
    reply(['error' => 'Not signed in'], 401);
}
if ($action === 'loadout') {
    reply(loadout($steamid));
}
if ($action === 'save') {
    // Other sites can't send a JSON body here without CORS approval, so this blocks forged saves.
    if ($_SERVER['REQUEST_METHOD'] !== 'POST' || !str_starts_with($_SERVER['CONTENT_TYPE'] ?? '', 'application/json')) {
        reply(['error' => 'Expected a JSON POST'], 400);
    }
    $request = json_decode(file_get_contents('php://input'), true, flags: JSON_THROW_ON_ERROR);
    foreach ($request['changes'] ?? [] as $change) {
        save($steamid, $change);
    }
    reply(['refreshed' => rcon("wp_refresh $steamid")]);
}
reply(['error' => 'Unknown action'], 404);

// Everything you have equipped. Per-side values are keyed by team (2 = T, 3 = CT).
function loadout(string $steamid): array
{
    $rows = function (string $sql) use ($steamid): array {
        $query = db()->prepare($sql);
        $query->execute([$steamid]);
        return $query->fetchAll();
    };
    $perTeam = fn (string $sql): array => array_column($rows($sql), 'value', 'team');
    $agents = $rows('SELECT agent_t, agent_ct FROM wp_player_agents WHERE steamid = ?')[0] ?? [];

    return [
        'skins' => array_map(fn (array $row): array => [
            'team' => (int)$row['team'],
            'defindex' => (int)$row['defindex'],
            'paint' => (int)$row['paint'],
            'wear' => round((float)$row['wear'], 3),
            'seed' => (int)$row['seed'],
            'nametag' => $row['nametag'] ?? '',
            'stattrak' => (bool)$row['stattrak'],
        ], $rows('SELECT weapon_team AS team, weapon_defindex AS defindex, weapon_paint_id AS paint,
                         weapon_wear AS wear, weapon_seed AS seed, weapon_nametag AS nametag,
                         weapon_stattrak AS stattrak
                  FROM wp_player_skins WHERE steamid = ?')),
        'knife' => (object)$perTeam('SELECT weapon_team AS team, knife AS value FROM wp_player_knife WHERE steamid = ?'),
        'gloves' => (object)$perTeam('SELECT weapon_team AS team, weapon_defindex AS value FROM wp_player_gloves WHERE steamid = ?'),
        'music' => (object)$perTeam('SELECT weapon_team AS team, music_id AS value FROM wp_player_music WHERE steamid = ?'),
        'pin' => (object)$perTeam('SELECT weapon_team AS team, id AS value FROM wp_player_pins WHERE steamid = ?'),
        'agent' => ['2' => $agents['agent_t'] ?? null, '3' => $agents['agent_ct'] ?? null],
    ];
}

// Applies one change from the page. Item IDs are checked against the plugin's item lists, so
// the server is never handed something it can't show.
function save(string $steamid, array $change): void
{
    $teams = array_values(array_intersect(TEAMS, array_map('intval', (array)($change['teams'] ?? []))));
    $type = $change['type'] ?? '';
    if ($teams === [] && $type !== 'agent') {
        throw new InvalidArgumentException('No side chosen');
    }

    switch ($type) {
        case 'skin':
            $defindex = (int)($change['defindex'] ?? 0);
            $paint = (int)($change['paint'] ?? 0);
            if (!has_item('skins', fn ($s) => (int)$s['weapon_defindex'] === $defindex && (int)$s['paint'] === $paint)) {
                throw new InvalidArgumentException('Unknown weapon finish');
            }
            save_finish($steamid, $teams, $defindex, $paint, $change);
            return;

        case 'knife':
            $knife = (string)($change['knife'] ?? '');
            if ($knife === 'weapon_knife') {  // the default knife
                foreach ($teams as $team) {
                    run('DELETE FROM wp_player_knife WHERE steamid = ? AND weapon_team = ?', [$steamid, $team]);
                }
                return;
            }
            if (!has_item('skins', fn ($s) => $s['weapon_name'] === $knife && is_knife($knife))) {
                throw new InvalidArgumentException('Unknown knife');
            }
            foreach ($teams as $team) {
                run('INSERT INTO wp_player_knife (steamid, weapon_team, knife) VALUES (?, ?, ?)
                     ON DUPLICATE KEY UPDATE knife = VALUES(knife)', [$steamid, $team, $knife]);
            }
            return;

        case 'gloves':
            $defindex = (int)($change['defindex'] ?? 0);
            if ($defindex === 0) {  // the agent's own gloves
                foreach ($teams as $team) {
                    run('DELETE FROM wp_player_gloves WHERE steamid = ? AND weapon_team = ?', [$steamid, $team]);
                }
                return;
            }
            $paint = (int)($change['paint'] ?? 0);
            if (!has_item('gloves', fn ($g) => (int)$g['weapon_defindex'] === $defindex && (int)$g['paint'] === $paint)) {
                throw new InvalidArgumentException('Unknown gloves');
            }
            foreach ($teams as $team) {
                run('INSERT INTO wp_player_gloves (steamid, weapon_team, weapon_defindex) VALUES (?, ?, ?)
                     ON DUPLICATE KEY UPDATE weapon_defindex = VALUES(weapon_defindex)', [$steamid, $team, $defindex]);
            }
            save_finish($steamid, $teams, $defindex, $paint, $change);  // the glove finish is a skin row
            return;

        case 'agent':
            $team = (int)($change['team'] ?? 0);
            $model = $change['model'] ?? null;
            if (!in_array($team, TEAMS, true)
                || ($model !== null && !has_item('agents', fn ($a) => (int)$a['team'] === $team && $a['model'] === $model))) {
                throw new InvalidArgumentException('Unknown agent');
            }
            $column = $team === 2 ? 'agent_t' : 'agent_ct';
            run("INSERT INTO wp_player_agents (steamid, $column) VALUES (?, ?)
                 ON DUPLICATE KEY UPDATE $column = VALUES($column)", [$steamid, $model]);
            return;

        case 'music':
        case 'pin':
            [$set, $table, $column] = $type === 'music'
                ? ['music', 'wp_player_music', 'music_id']
                : ['collectibles', 'wp_player_pins', 'id'];
            $id = (int)($change['id'] ?? 0);
            if ($id !== 0 && !has_item($set, fn ($item) => (int)$item['id'] === $id)) {
                throw new InvalidArgumentException("Unknown $type");
            }
            foreach ($teams as $team) {
                if ($id === 0) {
                    run("DELETE FROM $table WHERE steamid = ? AND weapon_team = ?", [$steamid, $team]);
                } else {
                    run("INSERT INTO $table (steamid, weapon_team, $column) VALUES (?, ?, ?)
                         ON DUPLICATE KEY UPDATE $column = VALUES($column)", [$steamid, $team, $id]);
                }
            }
            return;
    }
    throw new InvalidArgumentException("Unknown change type $type");
}

// Paint, wear, seed, name tag and StatTrak for one weapon, knife or glove. Paint 0 = default look.
function save_finish(string $steamid, array $teams, int $defindex, int $paint, array $change): void
{
    $wear = (float)($change['wear'] ?? 0.01);
    $seed = (int)($change['seed'] ?? 0);
    $nametag = trim((string)($change['nametag'] ?? ''));
    if ($wear < 0 || $wear > 1 || $seed < 0 || $seed > 1000 || mb_strlen($nametag) > 20) {
        throw new InvalidArgumentException('Wear must be 0-1, seed 0-1000, name tag up to 20 characters');
    }

    foreach ($teams as $team) {
        if ($paint === 0) {
            run('DELETE FROM wp_player_skins WHERE steamid = ? AND weapon_team = ? AND weapon_defindex = ?',
                [$steamid, $team, $defindex]);
            continue;
        }
        // Keeps the StatTrak count and any stickers/keychain set in game.
        run('INSERT INTO wp_player_skins (steamid, weapon_team, weapon_defindex, weapon_paint_id, weapon_wear,
                                          weapon_seed, weapon_nametag, weapon_stattrak)
             VALUES (?, ?, ?, ?, ?, ?, ?, ?)
             ON DUPLICATE KEY UPDATE weapon_paint_id = VALUES(weapon_paint_id), weapon_wear = VALUES(weapon_wear),
                 weapon_seed = VALUES(weapon_seed), weapon_nametag = VALUES(weapon_nametag),
                 weapon_stattrak = VALUES(weapon_stattrak)',
            [$steamid, $team, $defindex, $paint, $wear, $seed, $nametag === '' ? null : $nametag,
             empty($change['stattrak']) ? 0 : 1]);
    }
}

function has_item(string $set, callable $matches): bool
{
    foreach (item_data($set) as $item) {
        if ($matches($item)) {
            return true;
        }
    }
    return false;
}

function is_knife(string $name): bool
{
    return $name === 'weapon_bayonet' || str_starts_with($name, 'weapon_knife');
}
