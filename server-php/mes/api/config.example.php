<?php
// 新建測試環境時複製為 config.php。請由 PHP 執行環境提供機密值。
// 既有站台保留原 config.php，切勿把帳密提交到 Git。
foreach (['SMT_DB_NAME', 'SMT_DB_USER', 'SMT_DB_PASS'] as $key) {
    if (getenv($key) === false || getenv($key) === '') {
        throw new RuntimeException('Missing setting ' . $key);
    }
}
define('DB_HOST', getenv('SMT_DB_HOST') ?: '127.0.0.1');
define('DB_PORT', (int) (getenv('SMT_DB_PORT') ?: '3306'));
define('DB_NAME', getenv('SMT_DB_NAME'));
define('DB_USER', getenv('SMT_DB_USER'));
define('DB_PASS', getenv('SMT_DB_PASS'));
define('DB_CHARSET', 'utf8mb4');
// smt_cors() treats an empty list as a wildcard. Omit cross-origin grants by default.
define('CORS_ALLOWED_ORIGINS', getenv('SMT_CORS_ALLOWED_ORIGINS') ?: 'same-origin');
define('EVENT_PUSH_URL', (string) getenv('SMT_EVENT_PUSH_URL'));
define('EVENT_PUSH_KEY', (string) getenv('SMT_EVENT_PUSH_KEY'));
define('EVENT_PUSH_ENABLED', getenv('SMT_EVENT_PUSH_ENABLED') === '1' && EVENT_PUSH_URL !== '');
define('EVENT_PUSH_CONNECT_TIMEOUT_MS', 300);
define('EVENT_PUSH_TIMEOUT_MS', 1000);
