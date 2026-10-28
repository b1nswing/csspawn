<?php
// Steam sign-in (OpenID 2.0). Steam only tells this site your SteamID: no password, no API key.
declare(strict_types=1);
require __DIR__ . '/lib.php';

const STEAM_OPENID = 'https://steamcommunity.com/openid/login';

start_session();
$site = rtrim(setting('SITE_URL'), '/');
$returnTo = "$site/auth.php";

if (isset($_GET['logout'])) {
    session_destroy();
    redirect("$site/");
}

// PHP turns the dots in names like "openid.mode" into underscores, so read the raw query string.
$params = [];
foreach (explode('&', $_SERVER['QUERY_STRING'] ?? '') as $pair) {
    [$key, $value] = array_map('urldecode', explode('=', $pair, 2) + [1 => '']);
    if (str_starts_with($key, 'openid.')) {
        $params[$key] = $value;
    }
}

if (($params['openid.mode'] ?? '') !== 'id_res') {
    redirect(STEAM_OPENID . '?' . http_build_query([
        'openid.ns' => 'http://specs.openid.net/auth/2.0',
        'openid.mode' => 'checkid_setup',
        'openid.return_to' => $returnTo,
        'openid.realm' => $site,
        'openid.identity' => 'http://specs.openid.net/auth/2.0/identifier_select',
        'openid.claimed_id' => 'http://specs.openid.net/auth/2.0/identifier_select',
    ]));
}

// Ask Steam to confirm it really sent this answer.
$check = @file_get_contents(STEAM_OPENID, false, stream_context_create(['http' => [
    'method' => 'POST',
    'header' => 'Content-Type: application/x-www-form-urlencoded',
    'content' => http_build_query(['openid.mode' => 'check_authentication'] + $params),
    'timeout' => 10,
]]));
$valid = $check !== false && str_contains($check, 'is_valid:true')
    && ($params['openid.return_to'] ?? '') === $returnTo
    && preg_match('#^https?://steamcommunity\.com/openid/id/(\d{17})$#', $params['openid.claimed_id'] ?? '', $match);
if (!$valid) {
    http_response_code(403);
    exit("Steam sign-in didn't go through. <a href=\"$site/\">Try again</a>");
}

session_regenerate_id(true);
$_SESSION['steamid'] = $match[1];
$_SESSION['profile'] = steam_profile($match[1]);
redirect("$site/");

// Name and avatar from the public profile (needs no API key). Best effort: the SteamID is enough.
function steam_profile(string $steamid): array
{
    $xml = @file_get_contents("https://steamcommunity.com/profiles/$steamid/?xml=1", false,
        stream_context_create(['http' => ['timeout' => 5]]));
    $profile = $xml ? @simplexml_load_string($xml, options: LIBXML_NOCDATA) : false;
    return [
        'name' => $profile ? (string)$profile->steamID : '',
        'avatar' => $profile ? (string)$profile->avatarMedium : '',
    ];
}
