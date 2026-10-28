<?php
// Shared by the skin picker's endpoints: settings, session, database, item lists and RCON.
declare(strict_types=1);

const TEAMS = [2, 3];  // WeaponPaints team numbers: 2 = T, 3 = CT
const DATA_DIR = '/srv/weaponpaints-data';  // the plugin's item lists, mounted by docker-compose.yml
const DATA_SETS = ['skins', 'gloves', 'agents', 'music', 'collectibles'];

// Settings come from the web service's environment in docker-compose.yml.
function setting(string $name): string
{
    $value = getenv($name);
    if ($value === false || $value === '') {
        throw new RuntimeException("Missing setting $name");
    }
    return $value;
}

function start_session(): void
{
    session_set_cookie_params(['httponly' => true, 'samesite' => 'Lax']);
    session_start();
}

function redirect(string $url): never
{
    header("Location: $url");
    exit;
}

function db(): PDO
{
    static $pdo = null;
    return $pdo ??= new PDO(
        sprintf('mysql:host=%s;dbname=%s;charset=utf8mb4', setting('DB_HOST'), setting('DB_NAME')),
        setting('DB_USER'),
        setting('DB_PASSWORD'),
        [
            PDO::ATTR_ERRMODE => PDO::ERRMODE_EXCEPTION,
            PDO::ATTR_DEFAULT_FETCH_MODE => PDO::FETCH_ASSOC,
            PDO::ATTR_EMULATE_PREPARES => false,  // return numbers as numbers
        ],
    );
}

function run(string $sql, array $params): void
{
    db()->prepare($sql)->execute($params);
}

// One of the plugin's item lists, e.g. item_data('skins') is data/skins_en.json.
function item_data(string $set): array
{
    static $cache = [];
    if (!in_array($set, DATA_SETS, true)) {
        throw new InvalidArgumentException("Unknown item list $set");
    }
    return $cache[$set] ??= json_decode(file_get_contents(DATA_DIR . "/{$set}_en.json"), true, flags: JSON_THROW_ON_ERROR);
}

// Runs a server console command over Source RCON. False if the server isn't reachable.
function rcon(string $command): bool
{
    $socket = @fsockopen(setting('RCON_HOST'), (int)setting('RCON_PORT'), $errno, $error, 1.0);
    if ($socket === false) {
        return false;
    }
    stream_set_timeout($socket, 2);

    $send = function (int $id, int $type, string $body) use ($socket): void {
        $packet = pack('VV', $id, $type) . $body . "\0\0";
        fwrite($socket, pack('V', strlen($packet)) . $packet);
    };
    $receive = function () use ($socket): ?array {
        $header = fread($socket, 4);
        if ($header === false || strlen($header) < 4) {
            return null;
        }
        $size = unpack('V', $header)[1];
        $packet = '';
        while (strlen($packet) < $size) {
            $chunk = fread($socket, $size - strlen($packet));
            if ($chunk === false || $chunk === '') {
                return null;
            }
            $packet .= $chunk;
        }
        return unpack('Vid/Vtype', $packet);
    };

    $send(1, 3, setting('RCON_PASSWORD'));  // SERVERDATA_AUTH
    do {  // an empty response may come before the auth result
        $reply = $receive();
    } while ($reply !== null && $reply['type'] !== 2);
    $ok = $reply !== null && $reply['id'] === 1;  // a wrong password answers with id -1
    if ($ok) {
        $send(2, 2, $command);  // SERVERDATA_EXECCOMMAND
        $receive();
    }
    fclose($socket);
    return $ok;
}
