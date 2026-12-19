<?php
/**
 * smt_station_pass.php — 中間站 Panel 過站
 *
 * POST JSON: { station, barcode, for_line, pcb_side?, work_order?, operator_id?, source? }
 * 一次 Panel 掃描 → 對每片 PRODUCT fan-out 一列 PASS，時間與 batch_id 相同。
 */

require_once __DIR__ . '/smt_db.php';
require_once __DIR__ . '/smt_fixture_usage.php';
require_once __DIR__ . '/smt_event_publish.php';

smt_cors();
smt_require_method('POST');

$input = smt_input();
$station = smt_normalize_station($input['station'] ?? '');
$barcode = trim(explode(',', (string) ($input['barcode'] ?? ''))[0]);
$forLine = smt_normalize_line($input['for_line'] ?? 'L1');
$workOrder = trim((string) ($input['work_order'] ?? ''));
$operatorId = trim((string) ($input['operator_id'] ?? ''));
$explicitSide = smt_normalize_side($input['pcb_side'] ?? '', true);

$source = strtoupper(trim((string) ($input['source'] ?? 'SCAN_GUN')));
$allowedSources = ['CCD', 'SCAN_GUN', 'AOI_DEVICE', 'WEB', 'ERP', 'SYSTEM'];
if (!in_array($source, $allowedSources, true)) {
    smt_fail('E_SOURCE', '來源僅接受 CCD／SCAN_GUN／AOI_DEVICE／WEB／ERP／SYSTEM', 400);
}

if ($barcode === '') {
    smt_fail('E_PARAM', '請提供條碼 barcode', 400);
}
if (smt_strlen($barcode) > 100) {
    smt_fail('E_PARAM', '條碼長度不可超過 100 字元', 400);
}

try {
    $stationRow = smt_station_row($pdo, $station, $forLine);
    if (!$stationRow) {
        smt_fail('E_STATION_NOT_FOUND', '找不到站點 ' . $station . '（' . $forLine . '）', 404);
    }
    if ((int) $stationRow['is_active'] !== 1) {
        smt_fail('E_STATION_INACTIVE', '站點 ' . $station . ' 已停用', 409);
    }

    $panel = smt_find_panel_by_barcode($pdo, $barcode, $forLine, $workOrder);
    if (!$panel) {
        smt_log_unregistered($pdo, $barcode, $station);
        smt_fail('E_BARCODE_NOT_FOUND', '查無此條碼的首站綁定紀錄，已列入異常名單', 404, [
            'barcode'  => $barcode,
            'station'  => $station,
            'for_line' => $forLine,
        ]);
    }

    list($pcbSide, $sideSource) = smt_derive_side(
        $pdo,
        $panel['work_order'],
        $forLine,
        $explicitSide,
        false,
        (int) $panel['panel_id']
    );

    $stmt = $pdo->prepare(
        "SELECT id, panel_id, pcb_side, for_line, status
         FROM `smt_panel_sides` WHERE panel_id = ? AND pcb_side = ? LIMIT 1"
    );
    $stmt->execute([(int) $panel['panel_id'], $pcbSide]);
    $sideRow = $stmt->fetch(PDO::FETCH_ASSOC);
    if (!$sideRow) {
        smt_fail('E_SIDE_NOT_STARTED', '此 Panel 尚未開始 ' . $pcbSide . ' 面，請先按「開始／切換面別」', 409, [
            'panel_id' => (int) $panel['panel_id'],
            'pcb_side' => $pcbSide,
        ]);
    }
    $sideLine = strtoupper((string) $sideRow['for_line']);
    if ($sideLine !== $forLine) {
        smt_fail(
            'E_SIDE_LINE_MISMATCH',
            $pcbSide . ' 面在 ' . $sideLine . ' 線生產，請改用該線別的站點過站',
            409,
            [
                'panel_id' => (int) $panel['panel_id'],
                'pcb_side' => $pcbSide,
                'for_line' => $sideLine,
                'requested_for_line' => $forLine,
            ]
        );
    }

    $products = smt_panel_products($pdo, (int) $panel['panel_id']);
    if (!$products) {
        smt_fail('E_PANEL_NO_PRODUCT', '此 Panel 沒有有效的 PRODUCT 條碼', 409);
    }

    $pdo->beginTransaction();

    $batchId = smt_new_batch_id('PASS');
    $eventTime = smt_db_now($pdo);
    $stationSeq = (int) $stationRow['station_sort'];
    $firstPassCount = 0;

    foreach ($products as $product) {
        if (smt_insert_station_pass(
            $pdo,
            (int) $panel['panel_id'],
            $product['id'],
            $product['barcode'],
            $panel['work_order'],
            $sideLine,
            $pcbSide,
            $station,
            $stationSeq,
            $eventTime,
            $operatorId,
            $source,
            $batchId
        )) {
            $firstPassCount++;
        }
    }

    $firstPass = $firstPassCount > 0;
    $reflowIncremented = false;
    $reflowCount = 0;
    if ($firstPass && (int) $stationRow['is_reflow_station'] === 1) {
        $reflowCount = smt_fixture_apply_reflow(
            $pdo,
            (int) $panel['panel_id'],
            $pcbSide,
            $station,
            $panel['work_order'],
            $sideLine,
            $operatorId
        );
        $reflowIncremented = $reflowCount > 0;
    }

    $stmt = $pdo->prepare(
        "SELECT
            COUNT(DISTINCT barcode) AS total_output,
            COUNT(DISTINCT CASE WHEN DATE(event_time) = CURDATE() THEN barcode END) AS today_output,
            COUNT(DISTINCT CASE WHEN DATE(event_time) < CURDATE() THEN barcode END) AS past_output
         FROM `smt_station_events`
         WHERE work_order = ? AND for_line = ? AND pcb_side = ?
           AND station_key = ? AND event_type = 'PASS'"
    );
    $stmt->execute([$panel['work_order'], $sideLine, $pcbSide, $station]);
    $stats = $stmt->fetch(PDO::FETCH_ASSOC) ?: [];

    $target = smt_erp_order_quantity($pdo, $panel['work_order']);

    $pdo->commit();

    smt_event_publish_panel_station_pass($pdo, (int) $panel['panel_id'], $pcbSide, $station);

    smt_ok([
        'panel_id'          => (int) $panel['panel_id'],
        'work_order'        => $panel['work_order'],
        'for_line'          => $sideLine,
        'pcb_side'          => $pcbSide,
        'side_source'       => $sideSource,
        'station'           => $station,
        'station_name'      => $stationRow['station_name'],
        'pcb_total'         => count($products),
        'pcb_passed'        => $firstPassCount,
        'first_pass'        => $firstPass,
        'reflow_incremented'=> $reflowIncremented,
        'reflow_count_delta'=> $reflowCount,
        'batch_id'          => $batchId,
        'event_time'        => $eventTime,
        'today_output'      => (int) ($stats['today_output'] ?? 0),
        'past_output'       => (int) ($stats['past_output'] ?? 0),
        'total_output'      => (int) ($stats['total_output'] ?? 0),
        'target'            => $target,
    ], $station . ' 過站成功');
} catch (PDOException $e) {
    if ($pdo->inTransaction()) {
        $pdo->rollBack();
    }
    error_log('[smt_station_pass] ' . $e->getMessage());
    smt_fail('E_DB', '資料庫錯誤：' . $e->getMessage(), 500);
} catch (Exception $e) {
    if ($pdo->inTransaction()) {
        $pdo->rollBack();
    }
    error_log('[smt_station_pass] ' . $e->getMessage());
    smt_fail('E_UNKNOWN', '系統錯誤：' . $e->getMessage(), 500);
}
