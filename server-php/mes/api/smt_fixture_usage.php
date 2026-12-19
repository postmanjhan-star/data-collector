<?php
/**
 * smt_fixture_usage.php — 治具綁定驗證、過爐計數與使用履歷
 *
 * 治具使用次數一律以 smt_fixtures.reflow_count 為準；
 * smt_fixtures.binding_count 僅供參考，不參與 use_limit 判定。
 */

require_once __DIR__ . '/smt_db.php';

class SmtFixtureException extends Exception
{
    public $errorCode;
    public $httpStatus;
    public $details;

    public function __construct($message, $errorCode = 'E_FIXTURE', $httpStatus = 409, array $details = [])
    {
        parent::__construct($message);
        $this->errorCode = $errorCode;
        $this->httpStatus = (int) $httpStatus;
        $this->details = $details;
    }
}

function smt_fixture_normalize_codes($fixtures)
{
    if (!is_array($fixtures)) {
        return [];
    }
    $codes = [];
    foreach ($fixtures as $value) {
        $code = trim((string) $value);
        if ($code !== '') {
            $codes[$code] = $code;
        }
    }
    return array_values($codes);
}

function smt_fixture_material_matches($materialCode, $materialFamily, $productCode)
{
    $product = trim((string) $productCode);
    if ($product === '') {
        return false;
    }
    $material = trim((string) $materialCode);
    if ($material !== '' && $material === $product) {
        return true;
    }
    $family = trim((string) $materialFamily);
    if ($family === '') {
        return false;
    }
    return $family === $product || strpos($product, $family . '-') === 0;
}

function smt_fixture_find_by_codes(PDO $pdo, array $codes, $forUpdate = false)
{
    $codes = smt_fixture_normalize_codes($codes);
    if (!$codes) {
        return [];
    }

    $placeholders = implode(',', array_fill(0, count($codes), '?'));
    $sql = "SELECT DISTINCT f.id, f.fixture_code, f.fixture_name,
                   f.applicable_material_code, f.applicable_material_family,
                   f.slot_count, f.use_limit, f.used_count, f.binding_count, f.reflow_count,
                   f.status, f.is_active
            FROM `smt_fixtures` f
            WHERE f.fixture_code IN ($placeholders)
               OR EXISTS (
                    SELECT 1 FROM `smt_fixture_barcodes` b
                    WHERE b.fixture_id = f.id AND b.barcode IN ($placeholders)
               )
            ORDER BY f.id ASC";
    if ($forUpdate) {
        $sql .= ' FOR UPDATE';
    }

    $params = array_merge($codes, $codes);
    $stmt = $pdo->prepare($sql);
    $stmt->execute($params);
    $rows = $stmt->fetchAll(PDO::FETCH_ASSOC);

    foreach ($rows as &$row) {
        foreach (['id', 'slot_count', 'use_limit', 'used_count', 'binding_count', 'reflow_count', 'is_active'] as $key) {
            if (isset($row[$key]) && $row[$key] !== null) {
                $row[$key] = (int) $row[$key];
            }
        }
    }
    unset($row);
    return $rows;
}

function smt_fixture_validate_binding(PDO $pdo, $fixtures, $expectedMaterial = null, $expectedSlotCount = null, $requireSingleFixture = false)
{
    $codes = smt_fixture_normalize_codes(is_array($fixtures) ? $fixtures : []);
    $rows = smt_fixture_find_by_codes($pdo, $codes, true);

    if ($requireSingleFixture && count($rows) !== 1) {
        $names = array_map(function ($row) {
            return $row['fixture_code'];
        }, $rows);
        throw new SmtFixtureException(
            '治具條碼必須登錄主檔，且同一盤不可混用不同治具 ID' .
            ($names ? '：' . implode('、', $names) : ''),
            'E_FIXTURE_GROUP',
            409,
            ['fixture_codes' => $names]
        );
    }

    $ids = [];
    foreach ($rows as $row) {
        if ((int) $row['is_active'] !== 1) {
            throw new SmtFixtureException(
                '治具「' . $row['fixture_code'] . '」已停用，不能綁定',
                'E_FIXTURE_INACTIVE',
                409,
                ['fixture_code' => $row['fixture_code']]
            );
        }
        if (in_array($row['status'], ['MAINTENANCE', 'RETIRED'], true)) {
            throw new SmtFixtureException(
                '治具「' . $row['fixture_code'] . '」目前狀態為 ' . $row['status'] . '，不能綁定',
                'E_FIXTURE_UNAVAILABLE',
                409,
                ['fixture_code' => $row['fixture_code'], 'status' => $row['status']]
            );
        }

        $reflowCount = (int) $row['reflow_count'];
        if ($row['use_limit'] !== null && $reflowCount >= (int) $row['use_limit']) {
            throw new SmtFixtureException(
                '治具「' . $row['fixture_code'] . '」已達過爐使用上限（' .
                $reflowCount . ' / ' . $row['use_limit'] . '）',
                'E_FIXTURE_LIMIT',
                409,
                [
                    'fixture_code' => $row['fixture_code'],
                    'reflow_count' => $reflowCount,
                    'use_limit'    => (int) $row['use_limit'],
                ]
            );
        }

        if ($expectedMaterial !== null) {
            $material = trim((string) $row['applicable_material_code']);
            $family = trim((string) ($row['applicable_material_family'] ?? ''));
            if (!smt_fixture_material_matches($material, $family, $expectedMaterial)) {
                $applies = [];
                if ($material !== '') {
                    $applies[] = '材料「' . $material . '」';
                }
                if ($family !== '') {
                    $applies[] = '家族「' . $family . '」';
                }
                throw new SmtFixtureException(
                    '治具「' . $row['fixture_code'] . '」適用' .
                    ($applies ? implode('／', $applies) : '材料未設定') .
                    '，與工單產品編號「' . trim((string) $expectedMaterial) . '」不符，不能綁定',
                    'E_FIXTURE_MATERIAL',
                    409,
                    [
                        'fixture_code'               => $row['fixture_code'],
                        'applicable_material_code'    => $material,
                        'applicable_material_family'  => $family,
                        'product_idno'                => trim((string) $expectedMaterial),
                    ]
                );
            }
        }

        if ($expectedSlotCount !== null) {
            $slotCount = (int) $row['slot_count'];
            $expectedPcbQty = (int) $expectedSlotCount;
            if ($slotCount < 1) {
                throw new SmtFixtureException(
                    '治具「' . $row['fixture_code'] . '」未設定槽位數，請先至治具主檔補登',
                    'E_FIXTURE_SLOT',
                    409,
                    ['fixture_code' => $row['fixture_code']]
                );
            }
            if ($slotCount !== $expectedPcbQty) {
                throw new SmtFixtureException(
                    '治具「' . $row['fixture_code'] . '」槽位數 (' . $slotCount .
                    ') 與連板數 (' . $expectedPcbQty . ') 不一致',
                    'E_FIXTURE_SLOT',
                    409,
                    [
                        'fixture_code' => $row['fixture_code'],
                        'slot_count'   => $slotCount,
                        'pcb_qty'      => $expectedPcbQty,
                    ]
                );
            }
        }

        $ids[] = (int) $row['id'];
    }

    if ($requireSingleFixture && count($rows) === 1) {
        $group = $rows[0];
        $stmt = $pdo->prepare(
            "SELECT barcode FROM `smt_fixture_barcodes` WHERE fixture_id = ?"
        );
        $stmt->execute([(int) $group['id']]);
        $groupCodes = array_merge(
            [(string) $group['fixture_code']],
            array_map('strval', $stmt->fetchAll(PDO::FETCH_COLUMN))
        );
        $invalidCodes = array_values(array_diff($codes, $groupCodes));
        if ($invalidCodes) {
            throw new SmtFixtureException(
                '治具條碼未登錄或不屬於治具「' . $group['fixture_code'] . '」：' .
                implode('、', $invalidCodes),
                'E_FIXTURE_UNREGISTERED',
                409,
                [
                    'fixture_code'  => $group['fixture_code'],
                    'invalid_codes' => $invalidCodes,
                ]
            );
        }
    }

    return array_values(array_unique($ids));
}

function smt_fixture_increment_binding(PDO $pdo, array $fixtureIds)
{
    $ids = array_values(array_unique(array_map('intval', $fixtureIds)));
    if (!$ids) {
        return;
    }
    $stmt = $pdo->prepare(
        "UPDATE `smt_fixtures` SET binding_count = binding_count + 1 WHERE id = ?"
    );
    foreach ($ids as $id) {
        if ($id > 0) {
            $stmt->execute([$id]);
        }
    }
}

function smt_fixture_apply_reflow(PDO $pdo, $panelId, $pcbSide, $stationKey, $workOrder, $forLine, $operatorId = null)
{
    $groups = smt_panel_fixture_groups($pdo, $panelId);
    if (!$groups) {
        return 0;
    }

    $insert = $pdo->prepare(
        "INSERT INTO `smt_fixture_usage`
            (fixture_id, fixture_code, barcode, panel_id, work_order, for_line,
             pcb_side, station_key, event_type, event_time, operator_id,
             reflow_count_delta, is_inferred, is_void)
         VALUES (?, ?, ?, ?, ?, ?, ?, ?, 'REFLOW', NOW(), ?, 1, 0, 0)
         ON DUPLICATE KEY UPDATE id = id"
    );
    $update = $pdo->prepare(
        "UPDATE `smt_fixtures` SET reflow_count = reflow_count + 1 WHERE id = ?"
    );

    $incremented = 0;
    foreach ($groups as $group) {
        $insert->execute([
            (int) $group['fixture_id'],
            $group['fixture_code'],
            $group['barcode'],
            (int) $panelId,
            $workOrder,
            $forLine,
            $pcbSide,
            $stationKey,
            $operatorId !== null && $operatorId !== '' ? $operatorId : null,
        ]);
        if ($insert->rowCount() === 1) {
            $update->execute([(int) $group['fixture_id']]);
            $incremented++;
        }
    }
    return $incremented;
}

// ---------------------------------------------------------------------------
// 直接開啟本檔時提供簡易使用履歷查詢
// ---------------------------------------------------------------------------
if (isset($_SERVER['SCRIPT_FILENAME']) && basename($_SERVER['SCRIPT_FILENAME']) === basename(__FILE__)) {
    smt_cors();

    $code = trim((string) ($_GET['fixture_code'] ?? $_GET['barcode'] ?? ''));
    if ($code === '') {
        smt_fail('E_PARAM', '請提供 fixture_code 或 barcode', 400);
    }

    try {
        $stmt = $pdo->prepare(
            "SELECT DISTINCT f.*
             FROM `smt_fixtures` f
             LEFT JOIN `smt_fixture_barcodes` b ON b.fixture_id = f.id
             WHERE f.fixture_code = ? OR b.barcode = ?
             ORDER BY f.id ASC LIMIT 1"
        );
        $stmt->execute([$code, $code]);
        $fixture = $stmt->fetch(PDO::FETCH_ASSOC);
        if (!$fixture) {
            smt_fail('E_NOT_FOUND', '找不到治具主檔', 404);
        }
        foreach (['id', 'slot_count', 'use_limit', 'used_count', 'binding_count', 'reflow_count', 'is_active'] as $key) {
            if (isset($fixture[$key]) && $fixture[$key] !== null) {
                $fixture[$key] = (int) $fixture[$key];
            }
        }

        $stmt = $pdo->prepare(
            "SELECT id, fixture_id, fixture_code, barcode, panel_id, work_order,
                    for_line, pcb_side, station_key, event_type, event_time,
                    operator_id, reflow_count_delta, is_inferred, is_void, created_at
             FROM `smt_fixture_usage`
             WHERE fixture_id = ?
             ORDER BY event_time DESC, id DESC
             LIMIT 200"
        );
        $stmt->execute([(int) $fixture['id']]);
        $usage = $stmt->fetchAll(PDO::FETCH_ASSOC);
        foreach ($usage as &$row) {
            foreach (['id', 'fixture_id', 'panel_id', 'reflow_count_delta', 'is_inferred', 'is_void'] as $key) {
                if (isset($row[$key]) && $row[$key] !== null) {
                    $row[$key] = (int) $row[$key];
                }
            }
        }
        unset($row);

        $summary = [
            'reflow_count'     => (int) $fixture['reflow_count'],
            'binding_count'    => (int) $fixture['binding_count'],
            'use_limit'        => $fixture['use_limit'],
            'remaining'        => $fixture['use_limit'] === null ? null : max(0, (int) $fixture['use_limit'] - (int) $fixture['reflow_count']),
            'at_limit'         => $fixture['use_limit'] !== null && (int) $fixture['reflow_count'] >= (int) $fixture['use_limit'],
            'usage_event_count'=> count($usage),
        ];

        smt_ok([
            'fixture'       => $fixture,
            'summary'       => $summary,
            'usage_history' => $usage,
        ], 'OK');
    } catch (PDOException $e) {
        error_log('[smt_fixture_usage] ' . $e->getMessage());
        smt_fail('E_DB', '資料庫錯誤', 500);
    }
}
