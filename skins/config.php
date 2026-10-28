<?php
// Mounted over the website's class/config.php by docker-compose.yml.
define('SKIN_LANGUAGE', 'skins_en');

// Same database as the server plugin (see docker-compose.yml and scripts/setup-server.ps1).
define('DB_HOST', 'db');
define('DB_PORT', '3306');
define('DB_NAME', 'weaponpaints');
define('DB_USER', 'weaponpaints');
define('DB_PASS', 'weaponpaints');

define('WEB_STYLE_DARK', true);

// Login is Steam OpenID, which needs no API key. The key is only used by steamauth/userInfo.php
// (profile name and avatar), which this site never loads, but steamauth refuses an empty one.
define('STEAM_API_KEY', 'unused');
// The address the browser uses: Steam sends you back here after login.
define('STEAM_DOMAIN_NAME', 'localhost:8080');
define('STEAM_LOGOUT_PAGE', '');
define('STEAM_LOGIN_PAGE', '');
