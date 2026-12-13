[CmdletBinding()]
param(
    [ValidateSet('CurrentUser', 'AllUsers')]
    [string]$InstallMode = 'CurrentUser',
    [string]$PriorSetup = '',
    [string]$InstallerPath = (Join-Path $PSScriptRoot '..\dist\installer\HF811Collector-win-x64-Setup.exe')
)
$ErrorActionPreference = 'Stop'

# The test installs and uninstalls real programs. Never execute it on production laptops.
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'Installer smoke tests are restricted to disposable GitHub Actions runners.'
}

$installer = (Resolve-Path -LiteralPath $InstallerPath -ErrorAction Stop).Path
$dataDir = Join-Path $env:LOCALAPPDATA 'HF811Collector'
$configPath = Join-Path $dataDir 'config.json'
$identityPath = Join-Path $dataDir 'installation-id.txt'
$dbPath = Join-Path $dataDir 'data\scans.sqlite3.v3-managed-test.sqlite3'
$commonStartMenu = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\HF811 Collector'
$userStartMenu = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\HF811 Collector'
if ($InstallMode -eq 'AllUsers') {
    $appDir = Join-Path $env:ProgramFiles 'HF811Collector'
    $groupDir = $commonStartMenu
    $scope = '/ALLUSERS'
    $startup = Join-Path ([Environment]::GetFolderPath('CommonStartup', 'DoNotVerify')) 'HF811 Collector.lnk'
    $initialTask = '/TASKS=!startup'
}
else {
    $appDir = Join-Path $env:LOCALAPPDATA 'Programs\HF811Collector'
    $groupDir = $userStartMenu
    $scope = '/CURRENTUSER'
    $startup = Join-Path ([Environment]::GetFolderPath('Startup', 'DoNotVerify')) 'HF811 Collector.lnk'
    $initialTask = '/TASKS=startup'
}
$logFile = Join-Path $env:RUNNER_TEMP "HF811Collector-install-smoke-$InstallMode.log"
$exe = Join-Path $appDir 'HF811Collector.exe'
$desktopExe = Join-Path $appDir 'HF811Collector.Desktop.exe'
$uninstaller = Join-Path $appDir 'unins000.exe'
$template = Join-Path $appDir 'config.default.json'

function Invoke-UpgradeSmoke([string]$Case) {
    # Deliberately omit /TASKS. Unattended upgrades must inherit the last choice.
    $log = Join-Path $env:RUNNER_TEMP "HF811Collector-install-smoke-$InstallMode-$Case.log"
    $process = Start-Process -FilePath $installer -PassThru -ArgumentList @(
        $scope, '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/NOCLOSEAPPLICATIONS',
        ('/DIR="{0}"' -f $appDir), ('/LOG="{0}"' -f $log)
    )
    if (-not $process.WaitForExit(120000)) {
        $process.Kill($true)
        throw "Upgrade timed out during $Case. Review $log"
    }
    return $process.ExitCode
}

function Assert-StartupTask {
    if ((Test-Path -LiteralPath $startup -PathType Leaf) -ne ($initialTask -eq '/TASKS=startup')) {
        throw "Unexpected startup preference for $InstallMode at $startup"
    }
}

function Assert-PreservedData([hashtable]$Hashes) {
    foreach ($path in $Hashes.Keys) {
        if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $Hashes[$path]) {
            throw "Upgrade or uninstall modified per-user data: $path"
        }
    }
}

if (Test-Path -LiteralPath $appDir) {
    throw "Refusing to overwrite an existing installation: $appDir"
}
# The prior test mode intentionally leaves its user configuration behind.
$oldHash = if (Test-Path -LiteralPath $configPath -PathType Leaf) {
    (Get-FileHash -LiteralPath $configPath -Algorithm SHA256).Hash
} else { $null }

try {
    Write-Host "Installing $InstallMode scope: $installer" -ForegroundColor Cyan
    $first = if ($PriorSetup) { (Resolve-Path $PriorSetup).Path } else { $installer }
    $setup = Start-Process -FilePath $first -ArgumentList @(
        $scope, '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART',
        $initialTask, ('/LOG="{0}"' -f $logFile)
    ) -Wait -PassThru
    if ($setup.ExitCode -ne 0) {
        throw "Installer exited $($setup.ExitCode). Review $logFile"
    }

    if ($PriorSetup -and (Get-Item $desktopExe).VersionInfo.FileVersion -notlike '2.4.1*') { throw 'Wrong starting release' }
    $required = @(
        $exe,
        $desktopExe,
        (Join-Path $appDir 'config.default.json'),
        (Join-Path $groupDir 'HF811 Collector.lnk'),
        (Join-Path $groupDir '02 本機模擬掃描器（CLI）.lnk'),
        (Join-Path $groupDir '03 編輯 HF811 設定.lnk'),
        (Join-Path $groupDir '04 掃描資料與日誌資料夾.lnk')
    )
    foreach ($file in $required) {
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) {
            throw "Required installed file or shortcut missing: $file"
        }
        Write-Host "Verified $file"
    }
    # HTTP destinations are written as Internet shortcut .url files by Inno Setup.
    $apiShortcut = @(
        (Join-Path $groupDir '05 Collector 狀態 API.url'),
        (Join-Path $groupDir '05 Collector 狀態 API.lnk')
    ) | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } |
        Select-Object -First 1
    if (-not $apiShortcut) { throw "API shortcut missing under $groupDir" }
    Write-Host "Verified $apiShortcut"

    if (-not (Test-Path -LiteralPath $uninstaller -PathType Leaf)) {
        throw "Uninstaller missing: $uninstaller"
    }
    Write-Host "Testing first-run per-user configuration ($InstallMode)..." -ForegroundColor Cyan
    & $exe init-config
    if ($LASTEXITCODE -ne 0) { throw "init-config exited $LASTEXITCODE" }
    if (-not (Test-Path -LiteralPath $configPath -PathType Leaf)) {
        throw "Per-user config not initialized: $configPath"
    }
    if ($oldHash -and (Get-FileHash -LiteralPath $configPath -Algorithm SHA256).Hash -ne $oldHash) {
        throw 'An existing user configuration was overwritten.'
    }
    Write-Host "Verified per-user config: $configPath"
    Assert-StartupTask

    # The two scope tests share the same disposable Windows account. Never
    # overwrite an existing scan database or identity to prepare these fixtures.
    if (-not $oldHash) {
        $settings = Get-Content -Raw -LiteralPath $configPath | ConvertFrom-Json
        $settings.CollectorId = 'CI-PRESERVE-CUSTOM-SETTINGS'
        $settings | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $configPath -Encoding utf8
    }
    if (-not (Test-Path -LiteralPath $identityPath)) {
        [IO.File]::WriteAllText($identityPath, [guid]::NewGuid().ToString('D'))
    }
    if (-not (Test-Path -LiteralPath $dbPath)) {
        # Python is used only on the hosted runner to seed a pending event.
        @'
import pathlib, sqlite3, sys, uuid
db = pathlib.Path(sys.argv[1])
db.parent.mkdir(parents=True, exist_ok=True)
db.touch(exist_ok=False)
with sqlite3.connect(db) as conn:
    conn.execute("CREATE TABLE scans(event_id TEXT PRIMARY KEY, barcode TEXT, sync_status TEXT)")
    conn.execute("INSERT INTO scans VALUES (?, 'CI-PENDING-PCB', 'pending')", (str(uuid.uuid4()),))
'@ | python - $dbPath
        if ($LASTEXITCODE -ne 0) { throw 'Could not create pending SQLite test record' }
    }
    $hashes = @{}
    foreach ($path in @($configPath, $identityPath, $dbPath)) {
        $hashes[$path] = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
    }
    # A missing bundled template proves that the successful upgrade actually
    # repaired the install, while neither of the refused attempts touched it.
    Remove-Item -LiteralPath $template
    foreach ($mutexName in @('HF811Collector-Collector', 'HF811Collector-Desktop-GUI')) {
        $guard = [Threading.Mutex]::new($false, $mutexName)
        try {
            $code = Invoke-UpgradeSmoke $mutexName
            if ($code -eq 0 -or (Test-Path -LiteralPath $template)) {
                throw "Installer ignored active application mutex: $mutexName"
            }
            Write-Host "Installer blocked while $mutexName was in use (code $code)."
        }
        finally { $guard.Dispose() }
    }
    $code = Invoke-UpgradeSmoke 'in-place'
    if ($code -ne 0 -or -not (Test-Path -LiteralPath $template -PathType Leaf)) {
        throw "In-place installation failed for $InstallMode (code $code)."
    }
    & $exe init-config
    if ($LASTEXITCODE -ne 0) { throw "Post-upgrade init-config exited $LASTEXITCODE" }
    Assert-PreservedData $hashes
    if ($PriorSetup -and (Get-Item $desktopExe).VersionInfo.FileVersion -notlike '2.5.0*') { throw 'Wrong upgraded release' }
    Assert-StartupTask
    Write-Host "UPGRADE PASS: $InstallMode kept startup preference, config, identity and pending SQLite data."

    & $exe selftest
    if ($LASTEXITCODE -ne 0) { throw "Installed executable self-test exited $LASTEXITCODE" }
    Write-Host "Testing desktop executable and embedded icon..." -ForegroundColor Cyan
    $desktopCheck = Start-Process -FilePath $desktopExe -ArgumentList '--selftest' -Wait -PassThru
    if ($desktopCheck.ExitCode -ne 0) { throw "Desktop smoke-test exited $($desktopCheck.ExitCode)" }
    Write-Host "INSTALLER SMOKE TEST PASS: $InstallMode installation, shortcuts, config, CLI and GUI self-tests." -ForegroundColor Green
}
finally {
    if (Test-Path -LiteralPath $uninstaller -PathType Leaf) {
        Write-Host "Uninstalling $InstallMode smoke-test installation..." -ForegroundColor Cyan
        $uninstall = Start-Process -FilePath $uninstaller -ArgumentList @(
            '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART'
        ) -Wait -PassThru
        if ($uninstall.ExitCode -ne 0) {
            Write-Warning "Uninstaller exit code $($uninstall.ExitCode)"
        }
        if (Test-Path -LiteralPath $exe -PathType Leaf) {
            throw "Uninstall did not remove $exe"
        }
        if ($hashes) { Assert-PreservedData $hashes }
    }
}
