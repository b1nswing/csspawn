<?php
// Serves the plugin's item lists to the page; they live outside the web root.
declare(strict_types=1);
require __DIR__ . '/lib.php';

$set = $_GET['set'] ?? '';
if (!in_array($set, DATA_SETS, true)) {
    http_response_code(404);
    exit;
}
header('Content-Type: application/json');
header('Cache-Control: max-age=3600');
readfile(DATA_DIR . "/{$set}_en.json");
