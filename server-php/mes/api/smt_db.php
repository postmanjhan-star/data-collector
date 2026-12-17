<?php
/**
 * smt_db.php — SMT 新架構共用資料庫與工具層
 *
 * 所有 smt_*.php 皆應 require 本檔。僅使用 smt_* 資料表；
 * 工令與人員仍跨庫查詢 schedule.mark_work_order / schedule.users。
 */

require_once __DIR__ . '/config.php';

$dsn = 'mysql:host=' . DB_HOST;
if (defined('DB_PORT') && DB_PORT) {
    $dsn .= ';port=' . DB_PORT;
}
$dsn .= ';dbname=' . DB_NAME . ';charset=' . DB_CHARSET;

$options = [
    PDO::ATTR_ERRMODE            => PDO::ERRMODE_EXCEPTION,
    PDO::ATTR_DEFAULT_FETCH_MODE => PDO::FETCH_ASSOC,
    PDO::ATTR_EMULATE_PREPARES   => false,
];

try {
    $pdo = new PDO($dsn, DB_USER, DB_PASS, $options);
} catch (PDOException $e) {
    error_log('[smt_db] ' . $e->getMessage());
    http_response_code(500);
    header('Content-Type: application/json; charset=UTF-8');
    echo json_encode([
        'status'  => 'error',
        'code'    => 'E_DB',
        'message' => '資料庫連線失敗',
    ], JSON_UNESCAPED_UNICODE);
    exit;
}

// ---------------------------------------------------------------------------
// HTTP / JSON
// ---------------------------------------------------------------------------

function smt_json_flags()
{
    $flags = JSON_UNESCAPED_UNICODE | JSON_UNESCAPED_SLASHES | JSON_PARTIAL_OUTPUT_ON_ERROR;
    if (defined('JSON_INVALID_UTF8_SUBSTITUTE')) {
        $flags |= JSON_INVALID_UTF8_SUBSTITUTE;
    }
    return $flags;
}

function smt_response(array $body, $httpStatus = 200)
{
    http_response_code($httpStatus);
    header('Content-Type: application/json; charset=UTF-8');
    echo json_encode($body, smt_json_flags());
    exit;
}

function smt_ok($data = [], $message = 'OK', array $extra = [], $flatten = true)
{
    $body = [
        'status'  => 'success',
        'code'    => 'OK',
        'message' => $message,
        'data'    => $data,
    ];
    // 預設相容既有頁面：除保留欄位外，將 data 的鍵同步到最外層。
    // 需要單一回傳結構時，傳入 $flatten = false，只保留 data 物件。
    if ($flatten && is_array($data)) {
        foreach ($data as $key => $value) {
            if (!is_int($key) && !in_array($key, ['status', 'code', 'message', 'data', 'meta'], true)) {
                $body[$key] = $value;
            }
        }
    }
    foreach ($extra as $key => $value) {
        $body[$key] = $value;
    }
    smt_response($body, 200);
}

function smt_fail($code, $message, $httpStatus = 400, array $extra = [])
{
    $body = [
        'status'  => 'error',
        'code'    => (string) $code,
        'message' => (string) $message,
    ];
    foreach ($extra as $key => $value) {
        $body[$key] = $value;
    }
    smt_response($body, $httpStatus);
}

function smt_input()
{
    static $input = null;
    if ($input !== null) {
        return $input;
    }
    $raw = file_get_contents('php://input');
    $decoded = json_decode((string) $raw, true);
    if (is_array($decoded)) {
        $input = $decoded;
    } elseif (!empty($_POST)) {
        $input = $_POST;
    } else {
        $input = [];
    }
    return $input;
}

function smt_require_method($method)
{
    $actual = strtoupper($_SERVER['REQUEST_METHOD'] ?? 'GET');
    if ($actual === 'OPTIONS') {
        http_response_code(204);
        exit;
    }
    if ($actual !== strtoupper($method)) {
        smt_fail('E_METHOD', '此 API 僅支援 ' . strtoupper($method), 405);
    }
}

function smt_cors()
{
    $allowed = trim((string) (defined('CORS_ALLOWED_ORIGINS') ? CORS_ALLOWED_ORIGINS : '*'));
    if ($allowed === '*' || $allowed === '') {
        header('Access-Control-Allow-Origin: *');
    } else {
        $origin = $_SERVER['HTTP_ORIGIN'] ?? '';
        $list = array_filter(array_map('trim', explode(',', $allowed)));
        if ($origin !== '' && in_array($origin, $list, true)) {
            header('Access-Control-Allow-Origin: ' . $origin);
            header('Vary: Origin');
        }
    }
    header('Access-Control-Allow-Methods: GET, POST, OPTIONS');
    header('Access-Control-Allow-Headers: Content-Type, Authorization, X-Device-Key, X-Request-Id');
    if (($_SERVER['REQUEST_METHOD'] ?? '') === 'OPTIONS') {
        http_response_code(204);
        exit;
    }
}

// ---------------------------------------------------------------------------
// 欄位正規化
// ---------------------------------------------------------------------------

function smt_normalize_line($value)
{
    $line = strtoupper(trim((string) $value));
    if ($line === '' || !preg_match('/^[A-Z][0-9]$/', $line)) {
        smt_fail('E_LINE', '產線格式必須為 1 個英文字母加 1 位數字，例如 L1', 400);
    }
    return $line;
}

function smt_normalize_side($value, $allowEmpty = false)
{
    $side = strtoupper(trim((string) $value));
    if ($side === '') {
        if ($allowEmpty) {
            return null;
        }
        smt_fail('E_SIDE', '面別僅接受 B 或 T', 400);
    }
    if (!in_array($side, ['B', 'T'], true)) {
        smt_fail('E_SIDE', '面別僅接受 B 或 T', 400);
    }
    return $side;
}

function smt_normalize_station($value)
{
    $station = strtolower(trim((string) $value));
    if ($station === '' || !preg_match('/^st[0-9]{2}$/', $station)) {
        smt_fail('E_STATION', '站點代號格式必須為 st01、st02 … st99', 400);
    }
    return $station;
}

function smt_strlen($value)
{
    return function_exists('mb_strlen') ? mb_strlen((string) $value, 'UTF-8') : strlen((string) $value);
}

// ---------------------------------------------------------------------------
// 站點主檔
// ---------------------------------------------------------------------------

function smt_station_config(PDO $pdo, $forLine)
{
    $stmt = $pdo->prepare(
        "SELECT id, station_key, for_line, station_name, station_desc, station_sort,
                is_first_station, is_final_station, is_reflow_station,
                is_mounter, soda_machine_id, is_active
         FROM `smt_stations`
         WHERE for_line = ?
         ORDER BY station_sort ASC, station_key ASC"
    );
    $stmt->execute([$forLine]);
    $all = $stmt->fetchAll(PDO::FETCH_ASSOC);

    $byKey = [];
    foreach ($all as &$row) {
        foreach (['id', 'station_sort', 'is_first_station', 'is_final_station', 'is_reflow_station', 'is_mounter', 'is_active'] as $key) {
            if (isset($row[$key])) {
                $row[$key] = (int) $row[$key];
            }
        }
        $byKey[strtolower($row['station_key'])] = $row;
    }
    unset($row);

    $first = null;
    $final = null;
    foreach ($all as $row) {
        $key = strtolower($row['station_key']);
        if ($first === null && (int) $row['is_first_station'] === 1) {
            $first = $key;
        }
        if ($final === null && (int) $row['is_final_station'] === 1) {
            $final = $key;
        }
    }
    if ($first === null && $all) {
        $first = strtolower($all[0]['station_key']);
    }
    if ($final === null && $all) {
        $final = strtolower($all[count($all) - 1]['station_key']);
    }

    $intermediate = [];
    foreach ($all as $row) {
        $key = strtolower($row['station_key']);
        if ((int) $row['is_active'] !== 1) {
            continue;
        }
        if ($key === $first || $key === $final) {
            continue;
        }
        $intermediate[] = $key;
    }

    return [
        'all'          => $all,
        'by_key'       => $byKey,
        'first'        => $first,
        'final'        => $final,
        'intermediate' => $intermediate,
    ];
}

function smt_station_row(PDO $pdo, $stationKey, $forLine)
{
    $stmt = $pdo->prepare(
        "SELECT * FROM `smt_stations` WHERE station_key = ? AND for_line = ? LIMIT 1"
    );
    $stmt->execute([$stationKey, $forLine]);
    $row = $stmt->fetch(PDO::FETCH_ASSOC);
    if (!$row) {
        return null;
    }
    foreach (['id', 'station_sort', 'is_first_station', 'is_final_station', 'is_reflow_station', 'is_mounter', 'is_active'] as $key) {
        if (isset($row[$key])) {
            $row[$key] = (int) $row[$key];
        }
    }
    return $row;
}

// ---------------------------------------------------------------------------
// 面別推導（§7.0）
// ---------------------------------------------------------------------------

function smt_derive_side(PDO $pdo, $workOrder, $forLine, $explicit = null, $forBind = false, $panelId = 0)
{
    if ($explicit !== null && trim((string) $explicit) !== '') {
        return [smt_normalize_side($explicit), 'INPUT'];
    }

    $forLine = trim((string) $forLine);

    if ($forBind) {
        // 同一工令在該線已建立過面別 → 視為第二面（T），否則預設 B
        $sql = "SELECT COUNT(DISTINCT p.id)
                FROM `smt_production` p
                JOIN `smt_panel_sides` ps ON ps.panel_id = p.id
                WHERE p.work_order = ?";
        $params = [$workOrder];
        if ($forLine !== '') {
            $sql .= " AND ps.for_line = ?";
            $params[] = $forLine;
        }
        $stmt = $pdo->prepare($sql);
        $stmt->execute($params);
        $count = (int) $stmt->fetchColumn();
        return [$count > 0 ? 'T' : 'B', 'DEFAULT'];
    }

    if ($panelId > 0) {
        // 優先取「本線」已建立的面別
        if ($forLine !== '') {
            $stmt = $pdo->prepare(
                "SELECT pcb_side FROM `smt_panel_sides`
                 WHERE panel_id = ? AND for_line = ?
                 ORDER BY started_at DESC, id DESC
                 LIMIT 1"
            );
            $stmt->execute([(int) $panelId, $forLine]);
            $side = $stmt->fetchColumn();
            if ($side !== false && $side !== null && $side !== '') {
                return [strtoupper((string) $side), 'AUTO'];
            }
        }
        $stmt = $pdo->prepare(
            "SELECT pcb_side FROM `smt_panel_sides`
             WHERE panel_id = ?
             ORDER BY started_at DESC, id DESC
             LIMIT 1"
        );
        $stmt->execute([(int) $panelId]);
        $side = $stmt->fetchColumn();
        if ($side !== false && $side !== null && $side !== '') {
            return [strtoupper((string) $side), 'AUTO'];
        }
    }

    $sql = "SELECT ps.pcb_side
            FROM `smt_panel_sides` ps
            JOIN `smt_production` p ON p.id = ps.panel_id
            WHERE p.work_order = ?";
    $params = [$workOrder];
    if ($forLine !== '') {
        $sql .= " AND ps.for_line = ?";
        $params[] = $forLine;
    }
    $sql .= " ORDER BY ps.started_at DESC, ps.id DESC LIMIT 1";
    $stmt = $pdo->prepare($sql);
    $stmt->execute($params);
    $side = $stmt->fetchColumn();
    if ($side !== false && $side !== null && $side !== '') {
        return [strtoupper((string) $side), 'AUTO'];
    }

    return ['B', 'DEFAULT'];
}

/**
 * 取得 Panel 某面別的完整狀態（含該面生產線別）。
 */
function smt_panel_side_row(PDO $pdo, $panelId, $pcbSide)
{
    $stmt = $pdo->prepare(
        "SELECT id, panel_id, pcb_side, for_line, started_at, started_by, completed_at, status
         FROM `smt_panel_sides`
         WHERE panel_id = ? AND pcb_side = ?
         LIMIT 1"
    );
    $stmt->execute([(int) $panelId, smt_normalize_side($pcbSide)]);
    $row = $stmt->fetch(PDO::FETCH_ASSOC);
    return $row ?: null;
}

/**
 * 取得 Panel 某面別的生產線別（面別為權威來源）。
 */
function smt_panel_side_line(PDO $pdo, $panelId, $pcbSide)
{
    $row = smt_panel_side_row($pdo, $panelId, $pcbSide);
    if (!$row || !isset($row['for_line']) || $row['for_line'] === '') {
        return null;
    }
    return strtoupper((string) $row['for_line']);
}

/**
 * 取得 Panel 已建立的生產線別清單。
 */
function smt_panel_lines(PDO $pdo, $panelId)
{
    $stmt = $pdo->prepare(
        "SELECT DISTINCT for_line FROM `smt_panel_sides`
         WHERE panel_id = ? ORDER BY for_line ASC"
    );
    $stmt->execute([(int) $panelId]);
    return array_map('strtoupper', $stmt->fetchAll(PDO::FETCH_COLUMN));
}

// ---------------------------------------------------------------------------
// Panel / 條碼解析
// ---------------------------------------------------------------------------

function smt_find_panel_by_barcode(PDO $pdo, $barcode, $forLine, $workOrder = '', $productOnly = false)
{
    $forLine = trim((string) $forLine);
    $sql = "SELECT p.id AS panel_id, p.work_order, p.operator_id,
                   p.pcb_qty, p.fixture_qty, p.prod_qty, p.status, p.created_at,
                   i.id AS item_id, i.barcode, i.type, i.coord_x, i.coord_y
            FROM `smt_panel_items` i
            JOIN `smt_production` p ON p.id = i.panel_id
            WHERE i.barcode = ? AND i.is_void = 0 AND p.status <> 'VOID'";
    $params = [$barcode];
    if ($productOnly) {
        $sql .= " AND i.type = 'PRODUCT'";
    }
    if (trim((string) $workOrder) !== '') {
        $sql .= " AND p.work_order = ?";
        $params[] = $workOrder;
    }
    if ($forLine !== '') {
        // 線別改由面別表判斷：Panel 必須有任一面是在此線生產
        $sql .= " AND EXISTS (
                    SELECT 1 FROM `smt_panel_sides` ps
                    WHERE ps.panel_id = p.id AND ps.for_line = ?
                  )";
        $params[] = $forLine;
    }
    $sql .= " ORDER BY p.id DESC LIMIT 1";

    $stmt = $pdo->prepare($sql);
    $stmt->execute($params);
    $row = $stmt->fetch(PDO::FETCH_ASSOC);
    if (!$row) {
        return null;
    }
    foreach (['panel_id', 'item_id', 'pcb_qty', 'fixture_qty', 'prod_qty', 'coord_x', 'coord_y'] as $key) {
        if (isset($row[$key]) && $row[$key] !== null) {
            $row[$key] = (int) $row[$key];
        }
    }
    return $row;
}

function smt_panel_products(PDO $pdo, $panelId)
{
    $stmt = $pdo->prepare(
        "SELECT id, barcode, coord_x, coord_y
         FROM `smt_panel_items`
         WHERE panel_id = ? AND type = 'PRODUCT' AND is_void = 0
         ORDER BY id ASC"
    );
    $stmt->execute([(int) $panelId]);
    $rows = $stmt->fetchAll(PDO::FETCH_ASSOC);
    foreach ($rows as &$row) {
        $row['id'] = (int) $row['id'];
        $row['coord_x'] = $row['coord_x'] !== null ? (int) $row['coord_x'] : null;
        $row['coord_y'] = $row['coord_y'] !== null ? (int) $row['coord_y'] : null;
    }
    unset($row);
    return $rows;
}

function smt_panel_fixtures(PDO $pdo, $panelId)
{
    $stmt = $pdo->prepare(
        "SELECT DISTINCT i.id AS item_id, i.barcode, f.id AS fixture_id,
                f.fixture_code, f.fixture_name, f.slot_count, f.use_limit,
                f.reflow_count, f.binding_count, f.status, f.is_active,
                fb.slot_no
         FROM `smt_panel_items` i
         LEFT JOIN `smt_fixture_barcodes` fb ON fb.barcode = i.barcode
         LEFT JOIN `smt_fixtures` f ON f.id = fb.fixture_id OR f.fixture_code = i.barcode
         WHERE i.panel_id = ? AND i.type = 'FIXTURE' AND i.is_void = 0
         ORDER BY i.id ASC"
    );
    $stmt->execute([(int) $panelId]);
    $rows = $stmt->fetchAll(PDO::FETCH_ASSOC);
    foreach ($rows as &$row) {
        foreach (['item_id', 'fixture_id', 'slot_count', 'use_limit', 'reflow_count', 'binding_count', 'status', 'is_active', 'slot_no'] as $key) {
            if (isset($row[$key]) && $row[$key] !== null && $key !== 'status') {
                $row[$key] = (int) $row[$key];
            }
        }
    }
    unset($row);
    return $rows;
}

function smt_panel_fixture_groups(PDO $pdo, $panelId)
{
    $stmt = $pdo->prepare(
        "SELECT DISTINCT f.id AS fixture_id, f.fixture_code, MIN(i.barcode) AS barcode
         FROM `smt_panel_items` i
         LEFT JOIN `smt_fixture_barcodes` fb ON fb.barcode = i.barcode
         LEFT JOIN `smt_fixtures` f ON f.id = fb.fixture_id OR f.fixture_code = i.barcode
         WHERE i.panel_id = ? AND i.type = 'FIXTURE' AND i.is_void = 0
           AND f.id IS NOT NULL
         GROUP BY f.id, f.fixture_code
         ORDER BY f.id ASC"
    );
    $stmt->execute([(int) $panelId]);
    $rows = $stmt->fetchAll(PDO::FETCH_ASSOC);
    foreach ($rows as &$row) {
        $row['fixture_id'] = (int) $row['fixture_id'];
    }
    unset($row);
    return $rows;
}

// ---------------------------------------------------------------------------
// 事件寫入
// ---------------------------------------------------------------------------

function smt_db_now(PDO $pdo)
{
    try {
        $value = $pdo->query('SELECT NOW()')->fetchColumn();
        if ($value !== false && $value !== null && $value !== '') {
            return (string) $value;
        }
    } catch (PDOException $e) {
        error_log('[smt_db] DB NOW failed: ' . $e->getMessage());
    }
    return date('Y-m-d H:i:s');
}

function smt_new_batch_id($prefix = 'SMT')
{
    try {
        $random = bin2hex(random_bytes(4));
    } catch (Exception $e) {
        $random = (string) mt_rand(1000, 9999);
    }
    return $prefix . '-' . date('YmdHis') . '-' . $random;
}

function smt_insert_station_pass(
    PDO $pdo,
    $panelId,
    $itemId,
    $barcode,
    $workOrder,
    $forLine,
    $pcbSide,
    $stationKey,
    $stationSeq,
    $eventTime,
    $operatorId,
    $source,
    $batchId
) {
    $sql = "INSERT INTO `smt_station_events`
                (panel_id, item_id, barcode, work_order, for_line, pcb_side,
                 station_key, station_seq, event_type, event_time, operator_id, source, batch_id)
            VALUES (?, ?, ?, ?, ?, ?, ?, ?, 'PASS', ?, ?, ?, ?)
            ON DUPLICATE KEY UPDATE
                event_time = VALUES(event_time),
                operator_id = VALUES(operator_id),
                source = VALUES(source),
                batch_id = VALUES(batch_id),
                station_seq = VALUES(station_seq)";
    $stmt = $pdo->prepare($sql);
    $stmt->execute([
        (int) $panelId,
        $itemId !== null ? (int) $itemId : null,
        $barcode,
        $workOrder,
        $forLine,
        $pcbSide,
        $stationKey,
        $stationSeq !== null ? (int) $stationSeq : null,
        $eventTime,
        $operatorId !== null && $operatorId !== '' ? $operatorId : null,
        $source,
        $batchId,
    ]);
    return $stmt->rowCount() === 1;
}

function smt_insert_station_event(
    PDO $pdo,
    $panelId,
    $itemId,
    $barcode,
    $workOrder,
    $forLine,
    $pcbSide,
    $stationKey,
    $stationSeq,
    $eventType,
    $eventTime,
    $operatorId,
    $source,
    $batchId,
    $remark = null,
    $isInferred = 0
) {
    $stmt = $pdo->prepare(
        "INSERT INTO `smt_station_events`
            (panel_id, item_id, barcode, work_order, for_line, pcb_side,
             station_key, station_seq, event_type, event_time, operator_id, source,
             batch_id, remark, is_inferred)
         VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)"
    );
    $stmt->execute([
        (int) $panelId,
        $itemId !== null ? (int) $itemId : null,
        $barcode,
        $workOrder,
        $forLine,
        $pcbSide,
        $stationKey,
        $stationSeq !== null ? (int) $stationSeq : null,
        $eventType,
        $eventTime,
        $operatorId !== null && $operatorId !== '' ? $operatorId : null,
        $source,
        $batchId,
        $remark,
        (int) $isInferred,
    ]);
    return (int) $pdo->lastInsertId();
}

/**
 * 將最終站 AOI 判定同步寫入 smt_station_events。
 *
 * - PASS：upsert 一筆 PASS（pass_key 唯一鍵避免重複）。
 * - FAIL：把既有 PASS 轉為 REJECT（使其不再計入 PASS）；
 *         若沒有 PASS，更新最近一筆同站 REJECT，否則新增一筆。
 */
function smt_sync_final_station_event(
    PDO $pdo,
    $panelId,
    $itemId,
    $barcode,
    $workOrder,
    $forLine,
    $pcbSide,
    $stationKey,
    $stationSeq,
    $eventTime,
    $operatorId,
    $source,
    $batchId,
    $result,
    $remark = null
) {
    if (strtoupper((string) $result) === 'PASS') {
        return smt_insert_station_pass(
            $pdo,
            $panelId,
            $itemId,
            $barcode,
            $workOrder,
            $forLine,
            $pcbSide,
            $stationKey,
            $stationSeq,
            $eventTime,
            $operatorId,
            $source,
            $batchId
        );
    }

    $operatorValue = $operatorId !== null && $operatorId !== '' ? $operatorId : null;

    // 既有 PASS -> REJECT：pass_key 隨 event_type 變為 NULL，不再計入 PASS 統計。
    $stmt = $pdo->prepare(
        "UPDATE `smt_station_events`
         SET event_type = 'REJECT', event_time = ?, operator_id = ?, source = ?,
             batch_id = ?, remark = ?, is_inferred = 0, item_id = ?
         WHERE barcode = ? AND work_order = ? AND for_line = ? AND pcb_side = ?
           AND station_key = ? AND event_type = 'PASS'"
    );
    $stmt->execute([
        $eventTime,
        $operatorValue,
        $source,
        $batchId,
        $remark,
        $itemId !== null ? (int) $itemId : null,
        $barcode,
        $workOrder,
        $forLine,
        $pcbSide,
        $stationKey,
    ]);
    if ($stmt->rowCount() > 0) {
        return false;
    }

    // 沒有 PASS：沿用最近一筆同站 REJECT，避免同一片重複 FAIL 產生多列。
    $stmt = $pdo->prepare(
        "SELECT id FROM `smt_station_events`
         WHERE barcode = ? AND work_order = ? AND for_line = ? AND pcb_side = ?
           AND station_key = ? AND event_type = 'REJECT'
         ORDER BY id DESC LIMIT 1"
    );
    $stmt->execute([$barcode, $workOrder, $forLine, $pcbSide, $stationKey]);
    $existingId = $stmt->fetchColumn();
    if ($existingId !== false && $existingId !== null) {
        $stmt = $pdo->prepare(
            "UPDATE `smt_station_events`
             SET event_time = ?, operator_id = ?, source = ?, batch_id = ?,
                 remark = ?, is_inferred = 0, item_id = ?
             WHERE id = ?"
        );
        $stmt->execute([
            $eventTime,
            $operatorValue,
            $source,
            $batchId,
            $remark,
            $itemId !== null ? (int) $itemId : null,
            (int) $existingId,
        ]);
        return false;
    }

    smt_insert_station_event(
        $pdo,
        $panelId,
        $itemId,
        $barcode,
        $workOrder,
        $forLine,
        $pcbSide,
        $stationKey,
        $stationSeq,
        'REJECT',
        $eventTime,
        $operatorId,
        $source,
        $batchId,
        $remark,
        0
    );
    return false;
}

function smt_has_backfill_event(PDO $pdo, $panelId, $barcode, $workOrder, $forLine, $pcbSide, $stationKey)
{
    $stmt = $pdo->prepare(
        "SELECT 1 FROM `smt_station_events`
         WHERE panel_id = ? AND barcode = ? AND work_order = ? AND for_line = ?
           AND pcb_side = ? AND station_key = ? AND event_type = 'BACKFILL'
         LIMIT 1"
    );
    $stmt->execute([(int) $panelId, $barcode, $workOrder, $forLine, $pcbSide, $stationKey]);
    return (bool) $stmt->fetchColumn();
}

function smt_first_station_event_time(PDO $pdo, $panelId, $pcbSide, $workOrder, $forLine, $firstStation)
{
    $stmt = $pdo->prepare(
        "SELECT MIN(event_time) FROM `smt_station_events`
         WHERE panel_id = ? AND pcb_side = ? AND work_order = ? AND for_line = ?
           AND station_key = ? AND event_type = 'PASS'"
    );
    $stmt->execute([(int) $panelId, $pcbSide, $workOrder, $forLine, $firstStation]);
    $value = $stmt->fetchColumn();
    return $value !== false && $value !== null ? $value : null;
}

function smt_complete_side_if_done(PDO $pdo, $panelId, $pcbSide, $forLine)
{
    $products = smt_panel_products($pdo, $panelId);
    $total = count($products);
    if ($total === 0) {
        return false;
    }

    $stmt = $pdo->prepare(
        "SELECT COUNT(DISTINCT barcode) FROM `smt_aoi_events`
         WHERE panel_id = ? AND pcb_side = ? AND for_line = ?"
    );
    $stmt->execute([(int) $panelId, $pcbSide, $forLine]);
    $judged = (int) $stmt->fetchColumn();

    if ($judged < $total) {
        return false;
    }

    $stmt = $pdo->prepare(
        "UPDATE `smt_panel_sides`
         SET completed_at = NOW(), status = 'COMPLETED'
         WHERE panel_id = ? AND pcb_side = ? AND completed_at IS NULL"
    );
    $stmt->execute([(int) $panelId, $pcbSide]);
    return $stmt->rowCount() > 0;
}

// ---------------------------------------------------------------------------
// ERP / 異常
// ---------------------------------------------------------------------------

function smt_erp_work_order(PDO $pdo, $workOrder)
{
    try {
        $stmt = $pdo->prepare(
            "SELECT work_order_idno, customer_name, production_department, product_idno,
                    part_name, order_quantity, due_date, product_lifecycle, spec_1,
                    remark, create_time, end_time
             FROM `schedule`.`mark_work_order`
             WHERE work_order_idno = ?
             LIMIT 1"
        );
        $stmt->execute([$workOrder]);
        $row = $stmt->fetch(PDO::FETCH_ASSOC);
        if ($row && isset($row['order_quantity'])) {
            $row['order_quantity'] = (int) $row['order_quantity'];
        }
        return $row ?: null;
    } catch (PDOException $e) {
        error_log('[smt_db] ERP work order load failed: ' . $e->getMessage());
        return null;
    }
}

function smt_erp_order_quantity(PDO $pdo, $workOrder)
{
    try {
        $stmt = $pdo->prepare(
            "SELECT order_quantity FROM `schedule`.`mark_work_order`
             WHERE work_order_idno = ? LIMIT 1"
        );
        $stmt->execute([$workOrder]);
        $value = $stmt->fetchColumn();
        return $value === false || $value === null ? null : (int) $value;
    } catch (PDOException $e) {
        error_log('[smt_db] ERP order quantity load failed: ' . $e->getMessage());
        return null;
    }
}

function smt_log_unregistered(PDO $pdo, $barcode, $station)
{
    try {
        $stmt = $pdo->prepare(
            "INSERT INTO `smt_unregistered_pcb_log` (barcode, station) VALUES (?, ?)"
        );
        $stmt->execute([$barcode, $station]);
    } catch (PDOException $e) {
        error_log('[smt_db] unregistered log failed: ' . $e->getMessage());
    }
}

// ---------------------------------------------------------------------------
// 半成品生產面別／順序
// ---------------------------------------------------------------------------

function smt_material_production_label($mode, $firstSide, $secondSide = null)
{
    $mode = strtoupper(trim((string) $mode));
    $firstSide = strtoupper(trim((string) $firstSide));
    $secondSide = strtoupper(trim((string) $secondSide));

    if ($mode === 'SINGLE' && in_array($firstSide, ['T', 'B'], true)) {
        return '單面 ' . $firstSide;
    }
    if ($mode === 'DOUBLE'
        && in_array($firstSide, ['T', 'B'], true)
        && in_array($secondSide, ['T', 'B'], true)
        && $firstSide !== $secondSide) {
        return '雙面 ' . $firstSide . ' → ' . $secondSide;
    }
    return '未設定';
}

function smt_material_production_sequence($mode, $firstSide, $secondSide = null)
{
    $mode = strtoupper(trim((string) $mode));
    $firstSide = strtoupper(trim((string) $firstSide));
    $secondSide = strtoupper(trim((string) $secondSide));

    if ($mode === 'SINGLE' && in_array($firstSide, ['T', 'B'], true)) {
        return $firstSide;
    }
    if ($mode === 'DOUBLE'
        && in_array($firstSide, ['T', 'B'], true)
        && in_array($secondSide, ['T', 'B'], true)
        && $firstSide !== $secondSide) {
        return $firstSide . '>' . $secondSide;
    }
    return null;
}

function smt_material_production_complete($category, $mode, $firstSide, $secondSide = null)
{
    if ((int) $category !== 2) {
        return true;
    }

    $mode = strtoupper(trim((string) $mode));
    $firstSide = strtoupper(trim((string) $firstSide));
    $secondSide = strtoupper(trim((string) $secondSide));

    if ($mode === 'SINGLE') {
        return in_array($firstSide, ['T', 'B'], true)
            && $secondSide === '';
    }
    if ($mode === 'DOUBLE') {
        return in_array($firstSide, ['T', 'B'], true)
            && in_array($secondSide, ['T', 'B'], true)
            && $firstSide !== $secondSide;
    }
    return false;
}

// ---------------------------------------------------------------------------
// 直接開啟本檔時作為健康檢查
// ---------------------------------------------------------------------------
if (isset($_SERVER['SCRIPT_FILENAME']) && basename($_SERVER['SCRIPT_FILENAME']) === basename(__FILE__)) {
    smt_cors();
    smt_ok(['database' => DB_NAME], 'smt_db ready');
}
