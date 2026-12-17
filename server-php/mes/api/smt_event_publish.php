<?php
/**
 * smt_event_publish.php — Panel 過站即時推播（新架構）
 *
 * 由 smt_bind / smt_station_pass / smt_aoi_update 呼叫。
 * 推播失敗只寫 error_log，不影響交易結果。
 */

require_once __DIR__ . '/config.php';

function smt_event_station_keys()
{
    return ['st01', 'st02', 'st03', 'st04', 'st05', 'st06', 'st07', 'st08', 'st09'];
}

function smt_event_build_panel_payload(PDO $pdo, $panelId, $pcbSide, $stationKey)
{
    $stationKey = strtolower(trim((string) $stationKey));
    $pcbSide = strtoupper(trim((string) $pcbSide));
    if (!preg_match('/^st[0-9]{2}$/', $stationKey) || !in_array($pcbSide, ['B', 'T'], true)) {
        return null;
    }

    $stmt = $pdo->prepare(
        "SELECT id, work_order, operator_id, pcb_qty, fixture_qty, prod_qty,
                status, created_at
         FROM `smt_production` WHERE id = ? LIMIT 1"
    );
    $stmt->execute([(int) $panelId]);
    $panel = $stmt->fetch(PDO::FETCH_ASSOC);
    if (!$panel) {
        return null;
    }

    $line = smt_panel_side_line($pdo, (int) $panelId, $pcbSide);

    if ($line !== null) {
        $stmt = $pdo->prepare(
            "SELECT station_key, for_line, station_name, station_sort, is_reflow_station, soda_machine_id
             FROM `smt_stations` WHERE station_key = ? AND for_line = ? LIMIT 1"
        );
        $stmt->execute([$stationKey, $line]);
    } else {
        $stmt = $pdo->prepare(
            "SELECT station_key, for_line, station_name, station_sort, is_reflow_station, soda_machine_id
             FROM `smt_stations` WHERE station_key = ? LIMIT 1"
        );
        $stmt->execute([$stationKey]);
    }
    $station = $stmt->fetch(PDO::FETCH_ASSOC) ?: [];
    if ($line === null && isset($station['for_line']) && $station['for_line'] !== '') {
        $line = strtoupper((string) $station['for_line']);
    }

    $events = [];
    $stmt = $pdo->prepare(
        "SELECT station_key, event_time, event_type
         FROM `smt_station_events`
         WHERE panel_id = ? AND pcb_side = ?
         ORDER BY event_time ASC, id ASC"
    );
    $stmt->execute([(int) $panelId, $pcbSide]);
    foreach ($stmt->fetchAll(PDO::FETCH_ASSOC) as $event) {
        $events[$event['station_key']] = [
            'event_time' => $event['event_time'],
            'event_type' => $event['event_type'],
        ];
    }

    $products = [];
    $fixtures = [];
    $stmt = $pdo->prepare(
        "SELECT id, panel_id, barcode, type, coord_x, coord_y, created_at
         FROM `smt_panel_items`
         WHERE panel_id = ? AND is_void = 0
         ORDER BY id ASC"
    );
    $stmt->execute([(int) $panelId]);
    foreach ($stmt->fetchAll(PDO::FETCH_ASSOC) as $item) {
        $entry = [
            'id'         => (int) $item['id'],
            'panel_id'   => (int) $item['panel_id'],
            'barcode'    => $item['barcode'],
            'type'       => $item['type'],
            'coord_x'    => $item['coord_x'] !== null ? (int) $item['coord_x'] : null,
            'coord_y'    => $item['coord_y'] !== null ? (int) $item['coord_y'] : null,
            'created_at' => $item['created_at'],
        ];
        if ($item['type'] === 'PRODUCT') {
            $aoiStmt = $pdo->prepare(
                "SELECT result, ng_code, ng_remark, scan_time, event_seq
                 FROM `smt_aoi_events`
                 WHERE barcode = ? AND work_order = ? AND for_line = ? AND pcb_side = ?
                 ORDER BY event_seq DESC, id DESC LIMIT 1"
            );
            $aoiStmt->execute([$item['barcode'], $panel['work_order'], $line, $pcbSide]);
            $entry['aoi'] = $aoiStmt->fetch(PDO::FETCH_ASSOC) ?: null;
            $products[] = $entry;
        } else {
            $fixtures[] = $entry;
        }
    }

    return [
        'event'     => 'PANEL_STATION_PASS',
        'event_key' => 'PANEL_STATION_PASS:' . (int) $panel['id'] . ':' . $pcbSide . ':' . $stationKey,
        'station'   => [
            'key'       => $stationKey,
            'name'      => $station['station_name'] ?? null,
            'passed_at' => $events[$stationKey]['event_time'] ?? null,
        ],
        'panel'   => [
            'id'          => (int) $panel['id'],
            'work_order'  => $panel['work_order'],
            'operator_id' => $panel['operator_id'],
            'pcb_qty'     => (int) $panel['pcb_qty'],
            'fixture_qty' => (int) $panel['fixture_qty'],
            'prod_qty'    => (int) $panel['prod_qty'],
            'pcb_side'    => $pcbSide,
            'for_line'    => $line,
            'status'      => $panel['status'],
            'created_at'  => $panel['created_at'],
            'events'      => $events,
        ],
        'items'   => [
            'products' => $products,
            'fixtures' => $fixtures,
        ],
        'counts'  => [
            'products' => count($products),
            'fixtures' => count($fixtures),
        ],
    ];
}

function smt_event_send_payload(array $payload)
{
    if (!EVENT_PUSH_ENABLED) {
        return false;
    }

    $body = json_encode($payload, JSON_UNESCAPED_UNICODE | JSON_UNESCAPED_SLASHES);
    if ($body === false) {
        error_log('[smt_event_publish] json_encode failed');
        return false;
    }

    $headers = ['Content-Type: application/json'];
    if ((string) EVENT_PUSH_KEY !== '') {
        $headers[] = 'X-Event-Key: ' . (string) EVENT_PUSH_KEY;
    }

    if (function_exists('curl_init')) {
        $ch = curl_init((string) EVENT_PUSH_URL);
        if ($ch === false) {
            return false;
        }
        curl_setopt_array($ch, [
            CURLOPT_POST               => true,
            CURLOPT_POSTFIELDS         => $body,
            CURLOPT_HTTPHEADER         => $headers,
            CURLOPT_RETURNTRANSFER     => true,
            CURLOPT_CONNECTTIMEOUT_MS  => (int) EVENT_PUSH_CONNECT_TIMEOUT_MS,
            CURLOPT_TIMEOUT_MS         => (int) EVENT_PUSH_TIMEOUT_MS,
        ]);
        curl_exec($ch);
        $errno = curl_errno($ch);
        $error = curl_error($ch);
        $status = (int) curl_getinfo($ch, CURLINFO_HTTP_CODE);
        curl_close($ch);

        if ($errno !== 0 || $status < 200 || $status >= 300) {
            error_log('[smt_event_publish] push failed: ' . ($error ?: ('HTTP ' . $status)));
            return false;
        }
        return true;
    }

    $context = stream_context_create([
        'http' => [
            'method'        => 'POST',
            'header'        => implode("\r\n", $headers) . "\r\n",
            'content'       => $body,
            'timeout'       => max(0.1, ((int) EVENT_PUSH_TIMEOUT_MS) / 1000),
            'ignore_errors' => true,
        ],
    ]);
    $response = @file_get_contents((string) EVENT_PUSH_URL, false, $context);
    if ($response === false) {
        error_log('[smt_event_publish] push failed: stream request failed');
        return false;
    }
    return true;
}

function smt_event_publish_panel_station_pass(PDO $pdo, $panelId, $pcbSide, $stationKey)
{
    try {
        $payload = smt_event_build_panel_payload($pdo, $panelId, $pcbSide, $stationKey);
        if ($payload === null) {
            return false;
        }
        return smt_event_send_payload($payload);
    } catch (Throwable $e) {
        error_log('[smt_event_publish] ' . $e->getMessage());
        return false;
    }
}
