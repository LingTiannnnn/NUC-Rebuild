$ErrorActionPreference = 'Stop'

$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$staging = Join-Path $root 'staging'
$log = Join-Path $staging 'p4.log'
$installer = Join-Path $root 'src\NUCFix.Installer\bin\NUCFix.Installer.exe'
$patcher = Join-Path $root 'src\NUCFix.Patcher\bin\NUCFix.Patcher.exe'
$coreCli = Join-Path $root 'tools\core-cli\bin\CoreCli.exe'
$ui = Join-Path $root 'src\NUCFix.Ui\bin\NUCFix.Ui.exe'
$repoManifest = Join-Path $root 'baseline\manifest.json'
$specPath = Join-Path $root 'patches\uniwillservice-1.0.3.11.json'
$gateBaseline = Join-Path $staging 'p4-baseline'
$gateManifest = Join-Path $gateBaseline 'manifest.json'
$installDir = 'C:\Program Files\NUCFix'
$statePath = 'C:\ProgramData\NUCFix\installer-state.json'
$shortcut = 'C:\ProgramData\Microsoft\Windows\Start Menu\Programs\NUC控制台.lnk'
$live = 'C:\Windows\System32\UniwillService\UniwillService.exe'
$dump = Join-Path $staging 'p4-ui.json'
$stages = @('snapshot', 'vendor-stopped', 'patched', 'files', 'service', 'startup', 'vendor-started', 'core-started', 'verified')
$failures = @()
$startTime = Get-Date
$nssTaskStateAtStart = $null
$nssTaskBase = 'HKCU:\Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData'

Start-Transcript -Path $log -Force | Out-Null

function Step([string]$message) { Write-Host ("`n== " + $message) }
function Pass([string]$message) { Write-Host ("PASS: " + $message) }
function Fail([string]$message) { $script:failures += $message; Write-Host ("FAIL: " + $message) }

function Stop-Proc($process) {
    if ($process -ne $null) {
        try {
            if (-not $process.HasExited) { Stop-Process -Id $process.Id -Force -ErrorAction Stop }
        } catch {
        }
    }
}

function Wait-ServiceState([string]$name, [string]$state, [int]$seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        $svc = Get-Service -Name $name -ErrorAction SilentlyContinue
        if ($svc -ne $null -and $svc.Status.ToString() -eq $state) { return $true }
        Start-Sleep -Milliseconds 300
    }
    return $false
}

function Get-Spec {
    return (Get-Content $specPath -Raw | ConvertFrom-Json)
}

function Get-OriginalHash {
    return ([string](Get-Spec).OriginalSha256).ToUpperInvariant()
}

function Get-InstallerStatus {
    $text = @(& $installer status 2>&1)
    $code = $LASTEXITCODE
    if ($code -ne 0 -or $text.Count -lt 1) { return $null }
    try { return ($text[0] | ConvertFrom-Json) } catch { return $null }
}

function Run-Installer([string[]]$installerArgs) {
    & $installer @installerArgs 2>&1 | ForEach-Object { Write-Host $_ }
    return $LASTEXITCODE
}

function Wait-Pipe([int]$seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        try {
            $lines = @(& $coreCli status 2>$null)
            if ($LASTEXITCODE -eq 0 -and $lines.Count -ge 1) {
                $snapshot = ($lines[0] | ConvertFrom-Json).snapshot
                if ($snapshot.connected) { return $snapshot }
            }
        } catch {
        }
        Start-Sleep -Milliseconds 500
    }
    return $null
}

function Get-NssExpected([string]$manifestPath) {
    $m = Get-Content $manifestPath -Raw | ConvertFrom-Json
    $entry = @($m.Startup | Where-Object { $_.Hive -eq 'HKCU' -and $_.Name -eq 'NssStartupGuard' })
    if ($entry.Count -eq 0) {
        return @{ RunPresent = $false; RunValue = ''; ApprovedPresent = $false; ApprovedHex = '' }
    }
    return @{
        RunPresent = $true
        RunValue = [string]$entry[0].Value
        ApprovedPresent = -not [string]::IsNullOrEmpty([string]$entry[0].ApprovedHex)
        ApprovedHex = ([string]$entry[0].ApprovedHex).ToUpperInvariant()
    }
}

function Get-NssCurrent {
    $run = (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'NssStartupGuard' -ErrorAction SilentlyContinue).NssStartupGuard
    $approved = (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run' -Name 'NssStartupGuard' -ErrorAction SilentlyContinue).NssStartupGuard
    $hex = ''
    $approvedPresent = $false
    if ($approved -is [byte[]]) {
        $approvedPresent = $true
        $hex = ([BitConverter]::ToString($approved)).Replace('-', '').ToUpperInvariant()
    }
    return @{
        RunPresent = ($run -ne $null)
        RunValue = [string]$run
        ApprovedPresent = $approvedPresent
        ApprovedHex = $hex
    }
}

function Test-Nss([string]$manifestPath) {
    $expected = Get-NssExpected $manifestPath
    $current = Get-NssCurrent
    if ($current.RunPresent -ne $expected.RunPresent) { return $false }
    if ($current.ApprovedPresent -ne $expected.ApprovedPresent) { return $false }
    if ($expected.RunPresent -and $current.RunValue -ne $expected.RunValue) { return $false }
    if ($expected.ApprovedPresent -and $current.ApprovedHex -ne $expected.ApprovedHex) { return $false }
    return $true
}

function Set-Nss([string]$manifestPath) {
    $expected = Get-NssExpected $manifestPath
    $runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
    $approvedKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run'
    New-Item -Path $runKey -Force | Out-Null
    New-Item -Path $approvedKey -Force | Out-Null
    if ($expected.RunPresent) {
        Set-ItemProperty -Path $runKey -Name 'NssStartupGuard' -Value $expected.RunValue -Type String -Force
    } else {
        Remove-ItemProperty -Path $runKey -Name 'NssStartupGuard' -ErrorAction SilentlyContinue
    }
    if ($expected.ApprovedPresent) {
        $hex = $expected.ApprovedHex
        $bytes = [byte[]]::new($hex.Length / 2)
        for ($i = 0; $i -lt $bytes.Length; $i++) {
            $bytes[$i] = [Convert]::ToByte($hex.Substring($i * 2, 2), 16)
        }
        Set-ItemProperty -Path $approvedKey -Name 'NssStartupGuard' -Value $bytes -Type Binary -Force
    } else {
        Remove-ItemProperty -Path $approvedKey -Name 'NssStartupGuard' -ErrorAction SilentlyContinue
    }
}

function Find-NssTaskPath {
    $family = Get-ChildItem $nssTaskBase -ErrorAction SilentlyContinue | Where-Object { $_.PSChildName -like 'AppUp.IntelNUCSoftwareStudio_*' } | Select-Object -First 1
    if ($family -eq $null) { return $null }
    return ($family.PSPath + '\NucSoftwareStudioStartupTask')
}

function Get-NssTaskState {
    $task = Find-NssTaskPath
    if ($task -eq $null -or -not (Test-Path $task)) { return $null }
    $value = (Get-ItemProperty $task -Name State -ErrorAction SilentlyContinue).State
    if ($value -eq $null) { return $null }
    return [int]$value
}

function Set-NssTaskState([int]$state) {
    $task = Find-NssTaskPath
    if ($task -eq $null) { throw 'NSS startup task key not found' }
    if (-not (Test-Path $task)) { New-Item -Path $task -Force | Out-Null }
    Set-ItemProperty -Path $task -Name State -Value $state -Type DWord -Force
    $now = Get-NssTaskState
    if ($now -ne $state) { throw ('NSS startup task state did not reach ' + $state + ' (got ' + [string]$now + ')') }
}

function Test-NssTask([int]$expected) {
    return ((Get-NssTaskState) -eq $expected)
}

function Stop-NUCFixService {
    $svc = Get-Service -Name 'NUCFixCore' -ErrorAction SilentlyContinue
    if ($svc -eq $null) { return }
    try { Stop-Service -Name 'NUCFixCore' -Force -ErrorAction SilentlyContinue } catch { }
    $null = Wait-ServiceState 'NUCFixCore' 'Stopped' 20
    & sc.exe delete NUCFixCore | Out-Null
    for ($i = 0; $i -lt 50; $i++) {
        if ((Get-Service -Name 'NUCFixCore' -ErrorAction SilentlyContinue) -eq $null) { break }
        Start-Sleep -Milliseconds 200
    }
}

function Stop-NUCFixProcesses {
    Get-Process -Name 'NUCFix.Ui', 'NUCFix.Core' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 500
}

function Remove-Shortcut {
    if (Test-Path $shortcut) { Remove-Item $shortcut -Force -ErrorAction SilentlyContinue }
}

function Test-Clean([switch]$Report) {
    $ok = $true
    if ((Get-Service -Name 'NUCFixCore' -ErrorAction SilentlyContinue) -ne $null) {
        if ($Report) { Fail 'NUCFixCore still exists' }
        $ok = $false
    }
    if (Test-Path $installDir) {
        if ($Report) { Fail ('install directory still exists: ' + $installDir) }
        $ok = $false
    }
    if (Test-Path $statePath) {
        if ($Report) { Fail 'installer state still exists' }
        $ok = $false
    }
    if (Test-Path $shortcut) {
        if ($Report) { Fail 'start menu shortcut still exists' }
        $ok = $false
    }
    $procs = @(Get-Process -Name 'NUCFix.Ui', 'NUCFix.Core' -ErrorAction SilentlyContinue)
    if ($procs.Count -gt 0) {
        if ($Report) { Fail 'NUCFix process still running' }
        $ok = $false
    }
    $oldNss = @(Get-Process -Name 'NucSoftwareStudio', 'NssStartupGuard' -ErrorAction SilentlyContinue)
    if ($oldNss.Count -gt 0) {
        if ($Report) { Fail 'old NSS console or startup guard is still running' }
        $ok = $false
    }
    $manifest = $repoManifest
    if (Test-Path $gateManifest) { $manifest = $gateManifest }
    if (-not (Test-Nss $manifest)) {
        if ($Report) {
            $expectedNss = Get-NssExpected $manifest
            $currentNss = Get-NssCurrent
            Fail ('NssStartupGuard values do not match the baseline: expectedRun=' + [string]$expectedNss.RunPresent +
                '/' + $expectedNss.RunValue + ' currentRun=' + [string]$currentNss.RunPresent +
                '/' + $currentNss.RunValue + ' expectedApproved=' + [string]$expectedNss.ApprovedPresent +
                '/' + $expectedNss.ApprovedHex + ' currentApproved=' + [string]$currentNss.ApprovedPresent +
                '/' + $currentNss.ApprovedHex)
        }
        $ok = $false
    }
    if ($script:nssTaskStateAtStart -ne $null -and -not (Test-NssTask $script:nssTaskStateAtStart)) {
        if ($Report) { Fail ('NSS native startup task state is ' + [string](Get-NssTaskState) + ', expected ' + [string]$script:nssTaskStateAtStart) }
        $ok = $false
    }
    $svc = Get-Service -Name 'UniwillService' -ErrorAction SilentlyContinue
    if ($svc -eq $null -or $svc.Status -ne 'Running') {
        if ($Report) { Fail 'UniwillService is not running' }
        $ok = $false
    }
    if (Test-Path $live) {
        $hash = (Get-FileHash $live -Algorithm SHA256).Hash.ToUpperInvariant()
        if ($hash -ne (Get-OriginalHash)) {
            if ($Report) { Fail ('vendor binary is not original: ' + $hash) }
            $ok = $false
        }
    } else {
        if ($Report) { Fail 'vendor binary is missing' }
        $ok = $false
    }
    return $ok
}

function Test-GateBaseline([switch]$Report) {
    if (-not (Test-Path $gateManifest)) {
        if ($Report) { Fail 'gate baseline manifest is missing' }
        return $false
    }
    & $patcher verify --manifest $gateManifest | ForEach-Object { Write-Host $_ }
    if ($LASTEXITCODE -ne 0) {
        if ($Report) { Fail 'baseline verify failed' }
        return $false
    }
    return $true
}

function Stop-OldNss {
    Get-Process -Name 'NssStartupGuard', 'NucSoftwareStudio' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 500
}

function Recover-Baseline {
    Write-Host 'recover: restoring baseline'
    Stop-OldNss
    if (Test-Path $statePath) {
        & $installer rollback 2>&1 | ForEach-Object { Write-Host $_ }
        Write-Host ('recover: installer rollback exit ' + $LASTEXITCODE)
    }
    Stop-NUCFixService
    Stop-NUCFixProcesses
    Remove-Shortcut
    if (Test-Path $installDir) {
        try { Remove-Item -Path $installDir -Recurse -Force -ErrorAction Stop } catch { Write-Host ('recover: install dir: ' + $_.Exception.Message) }
    }

    $manifest = $repoManifest
    if (Test-Path $gateManifest) { $manifest = $gateManifest }
    $needsRestore = $false
    if (-not (Test-Path $live)) {
        $needsRestore = $true
    } elseif ((Get-FileHash $live -Algorithm SHA256).Hash.ToUpperInvariant() -ne (Get-OriginalHash)) {
        $needsRestore = $true
    }
    if ((Get-Service -Name 'UniwillService' -ErrorAction SilentlyContinue) -eq $null) {
        $needsRestore = $true
    }
    if ($needsRestore) {
        try {
            & $patcher restore --manifest $manifest --stop-service --start-service | ForEach-Object { Write-Host $_ }
        } catch {
            Write-Host ('recover: patcher restore: ' + $_.Exception.Message)
        }
    }
    Set-Nss $manifest
    if ($script:nssTaskStateAtStart -ne $null) {
        try { Set-NssTaskState $script:nssTaskStateAtStart } catch { Write-Host ('recover: nss task: ' + $_.Exception.Message) }
    }
    $svc = Get-Service -Name 'UniwillService' -ErrorAction SilentlyContinue
    if ($svc -eq $null -or $svc.Status -ne 'Running') {
        try { Start-Service -Name 'UniwillService' } catch { }
        $null = Wait-ServiceState 'UniwillService' 'Running' 30
    }
    Write-Host ('recover: done, vendor=' + (Get-Service -Name 'UniwillService' -ErrorAction SilentlyContinue).Status)
}

function Test-Ui([string]$executable, [string]$workingDir) {
    if (Test-Path $dump) { Remove-Item $dump -Force }
    $proc = Start-Process -FilePath $executable -ArgumentList ('--dump-state "' + $dump + '" --page control') -WorkingDirectory $workingDir -PassThru
    $result = $null
    try {
        $deadline = (Get-Date).AddSeconds(30)
        while ((Get-Date) -lt $deadline) {
            if ($proc.HasExited) { break }
            if (Test-Path $dump) {
                try {
                    $state = (Get-Content $dump -Raw | ConvertFrom-Json)
                    if ($state.phase -eq 'watching' -and $state.connected -eq $true) {
                        $result = $state
                        break
                    }
                } catch {
                }
            }
            Start-Sleep -Milliseconds 200
        }
    } finally {
        if (-not $proc.HasExited) {
            try { $null = $proc.CloseMainWindow() } catch { }
            if (-not $proc.WaitForExit(5000)) { Stop-Proc $proc }
        }
    }
    return $result
}

function Test-Installed {
    $ok = $true

    $status = Get-InstallerStatus
    if ($status -eq $null -or $status.installed -ne $true -or [string]$status.state.Stage -ne 'installed') {
        Fail ('installer status is not installed: ' + ($status | ConvertTo-Json -Compress))
        return $false
    }
    $state = $status.state

    $coreSvc = Get-Service -Name 'NUCFixCore' -ErrorAction SilentlyContinue
    if ($coreSvc -ne $null -and $coreSvc.Status -eq 'Running' -and $coreSvc.StartType -eq 'Automatic') {
        Pass 'NUCFixCore is running with automatic start'
    } else {
        Fail ('NUCFixCore service state: ' + [string]$coreSvc.Status + ' start=' + [string]$coreSvc.StartType)
        $ok = $false
    }

    $img = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Services\NUCFixCore' -ErrorAction SilentlyContinue).ImagePath
    if ($img -ne $null -and $img.StartsWith('"') -and $img.IndexOf($installDir, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
        Pass ('NUCFixCore ImagePath is quoted: ' + $img)
    } else {
        Fail ('NUCFixCore ImagePath: ' + [string]$img)
        $ok = $false
    }

    $vendor = Get-Service -Name 'UniwillService' -ErrorAction SilentlyContinue
    $vendorPid = 0
    if ($vendor -ne $null -and $vendor.Status -eq 'Running') {
        $vendorProcesses = @(Get-Process -Name 'UniwillService' -ErrorAction SilentlyContinue)
        if ($vendorProcesses.Count -eq 1) { $vendorPid = $vendorProcesses[0].Id }
        Pass 'UniwillService is running after install'
    } else {
        Fail 'UniwillService is not running after install'
        $ok = $false
    }

    $hash = (Get-FileHash $live -Algorithm SHA256).Hash.ToUpperInvariant()
    if ($hash -ne (Get-OriginalHash) -and $hash -eq ([string]$state.PatchedSha256).ToUpperInvariant()) {
        Pass ('vendor binary is the patched file: ' + $hash)
    } else {
        Fail ('vendor binary hash after install: ' + $hash)
        $ok = $false
    }

    $snapshot = Wait-Pipe 45
    if ($snapshot -ne $null -and [int]$snapshot.featureCount -gt 0 -and [string]$snapshot.profile -ne 'Unknown') {
        Pass ('installed core is connected: features=' + [string]$snapshot.featureCount + ' profile=' + [string]$snapshot.profile)
    } else {
        Fail 'installed core did not report a connected snapshot'
        $ok = $false
    }
    if ($snapshot -ne $null -and $vendorPid -ne 0 -and [int]$snapshot.servicePid -eq $vendorPid) {
        Pass 'installed core is bound to the live vendor pid'
    } else {
        Fail 'installed core servicePid does not match UniwillService'
        $ok = $false
    }

    $files = @('NUCFix.Core.exe', 'NUCFix.Contracts.dll', 'NUCFix.Ui.exe', 'console-defaults.json', 'NUCFix.Patcher.exe', 'Mono.Cecil.dll', 'uniwillservice-1.0.3.11.json')
    $missing = @()
    foreach ($file in $files) {
        if (-not (Test-Path (Join-Path $installDir $file))) { $missing += $file }
    }
    if ($missing.Count -eq 0 -and (Test-Path $shortcut) -and (Test-Path $statePath)) {
        Pass 'installed files, shortcut and installer state exist'
    } else {
        Fail ('installed files missing: ' + ($missing -join ', ') + ' shortcut=' + (Test-Path $shortcut) + ' state=' + (Test-Path $statePath))
        $ok = $false
    }

    if (-not (Get-NssCurrent).RunPresent) {
        Pass 'NssStartupGuard Run value is disabled after install'
    } else {
        Fail 'NssStartupGuard Run value is still present after install'
        $ok = $false
    }

    $nativeState = Get-NssTaskState
    if ($nativeState -eq 0 -or $nativeState -eq 1 -or $nativeState -eq 3) {
        Pass ('NSS native startup task is disabled (state ' + [string]$nativeState + ')')
    } else {
        Fail ('NSS native startup task is not disabled: ' + [string]$nativeState)
        $ok = $false
    }

    $uiState = Test-Ui (Join-Path $installDir 'NUCFix.Ui.exe') $installDir
    if ($uiState -ne $null -and $uiState.page -eq 'control' -and [int]$uiState.tiles -eq 6 -and [int]$uiState.catalogItems -eq 22) {
        Pass 'installed ui reads the live console state'
    } else {
        Fail 'installed ui did not report a healthy control page'
        $ok = $false
    }

    try { Stop-Service -Name 'NUCFixCore' -Force -ErrorAction Stop } catch { }
    if (Wait-ServiceState 'NUCFixCore' 'Stopped' 20) {
        try { Start-Service -Name 'NUCFixCore' -ErrorAction Stop } catch { }
        if (Wait-ServiceState 'NUCFixCore' 'Running' 30) {
            $again = Wait-Pipe 45
            if ($again -ne $null -and $again.connected -eq $true) {
                Pass 'NUCFixCore restarts and reconnects by itself'
            } else {
                Fail 'NUCFixCore did not reconnect after restart'
                $ok = $false
            }
        } else {
            Fail 'NUCFixCore did not restart'
            $ok = $false
        }
    } else {
        Fail 'NUCFixCore did not stop cleanly'
        $ok = $false
    }

    return $ok
}

try {
    $principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'elevation required' }
    Write-Host 'elevated : True'

    Step 'recover any previous install'
    if (-not (Test-Path $installer) -or -not (Test-Path $patcher)) { throw 'installer or patcher is missing; run build.cmd first' }
    Recover-Baseline

    Step 'installer selftest'
    & $installer selftest | ForEach-Object { Write-Host $_ }
    if ($LASTEXITCODE -eq 0) { Pass 'installer selftest passed' } else { throw ('installer selftest failed: ' + $LASTEXITCODE) }

    Step 'detect NSS startup chains'
    $detectText = @(& $installer detect 2>&1)
    if ($LASTEXITCODE -ne 0 -or $detectText.Count -lt 1) { throw 'installer detect failed' }
    $detect = $detectText[0] | ConvertFrom-Json
    $nssTaskStateAtStart = Get-NssTaskState
    if ($nssTaskStateAtStart -eq $null) { throw 'NSS startup task state was not found' }
    if ($detect.nssTaskPackageInstalled -eq $true -and $detect.nssTaskFound -eq $true) {
        Pass ('detected NSS startup: guard=' + [string]$detect.nssGuardPresent + ' task=' + [string]$detect.nssTaskStateText)
    } else {
        Fail 'NSS startup task detection did not find the installed package task'
    }

    Step 'capture gate baseline'
    if (Test-Path $gateBaseline) { Remove-Item -Path $gateBaseline -Recurse -Force }
    & $patcher snapshot --out $gateBaseline | ForEach-Object { Write-Host $_ }
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $gateManifest)) { throw 'gate baseline snapshot failed' }
    $gateInfo = Get-Content $gateManifest -Raw | ConvertFrom-Json
    if ($gateInfo.Complete -ne $true) { throw 'gate baseline snapshot is incomplete' }
    Pass 'gate baseline snapshot is complete'

    if (-not (Test-Clean -Report)) { throw 'environment is not clean before the gate' }
    Pass 'environment is clean before the gate'

    Step 'fault injection at every stage'
    $env:NUCFIX_INSTALL_TEST = '1'
    foreach ($stage in $stages) {
        Step ('fault: ' + $stage)
        if (-not (Test-Clean -Report)) {
            Fail ('environment is not clean before fault ' + $stage)
            Recover-Baseline
            if (-not (Test-Clean)) { throw 'recovery failed before fault ' + $stage }
        }
        Stop-OldNss
        $code = Run-Installer @('install', '--fail-at', $stage, '--no-start-ui')
        if ($code -eq 1) {
            $baselineOk = Test-GateBaseline
            $cleanOk = Test-Clean
            if ($baselineOk -and $cleanOk) {
                Pass ('fault ' + $stage + ' rolled back to baseline')
            } else {
                Fail ('fault ' + $stage + ' did not roll back cleanly')
                Recover-Baseline
            }
        } else {
            Fail ('fault ' + $stage + ' returned ' + $code + ' instead of 1')
            Recover-Baseline
        }
    }
    Remove-Item Env:\NUCFIX_INSTALL_TEST -ErrorAction SilentlyContinue

    Step 'native NSS startup without NssStartupGuard'
    try {
        Stop-OldNss
        Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'NssStartupGuard' -ErrorAction SilentlyContinue
        Set-NssTaskState 2
        $detectText = @(& $installer detect 2>&1)
        if ($LASTEXITCODE -ne 0 -or $detectText.Count -lt 1) { throw 'installer detect failed for the native startup case' }
        $nativeDetect = $detectText[0] | ConvertFrom-Json
        if ($nativeDetect.nssGuardPresent -eq $false -and [int]$nativeDetect.nssTaskState -eq 2) {
            Pass 'detected the native NSS startup task when NssStartupGuard is absent'
        } else {
            Fail ('native startup detection: guard=' + [string]$nativeDetect.nssGuardPresent + ' task=' + [string]$nativeDetect.nssTaskState)
        }

        $code = Run-Installer @('install', '--no-start-ui')
        if ($code -eq 0) {
            $after = Get-NssTaskState
            if ($after -eq 1) { Pass 'install disabled the native NSS startup task' } else { Fail ('native task after install: ' + [string]$after) }
            if (-not (Get-NssCurrent).RunPresent) { Pass 'install left the absent NssStartupGuard value absent' } else { Fail 'install recreated the NssStartupGuard value' }

            $code = Run-Installer @('uninstall')
            if ($code -eq 0) {
                $restored = Get-NssTaskState
                if ($restored -eq 2) { Pass 'uninstall restored the native NSS startup task to state 2' } else { Fail ('native task after uninstall: ' + [string]$restored) }
                if (-not (Get-NssCurrent).RunPresent) { Pass 'uninstall left the absent NssStartupGuard value absent' } else { Fail 'uninstall recreated the NssStartupGuard value' }
            } else {
                Fail ('native startup uninstall returned ' + $code)
            }
        } else {
            Fail ('native startup install returned ' + $code)
        }
    }
    finally {
        try { Set-Nss $gateManifest } catch { Write-Host ('native test: restore guard: ' + $_.Exception.Message) }
        try { Set-NssTaskState $nssTaskStateAtStart } catch { Write-Host ('native test: restore task: ' + $_.Exception.Message) }
        try { Recover-Baseline } catch { Write-Host ('native test: recover: ' + $_.Exception.Message) }
    }
    if (-not (Test-Clean -Report)) { Fail 'native startup test did not restore the gate environment' }

    Step 'full install'
    if (-not (Test-Clean -Report)) { throw 'environment is not clean before install' }
    Stop-OldNss
    $code = Run-Installer @('install', '--no-start-ui')
    if ($code -eq 0 -and (Test-Installed)) {
        Pass 'full install verified'
    } else {
        Fail ('full install failed: exit ' + $code)
        Recover-Baseline
        throw 'full install failed'
    }

    Step 'uninstall'
    $code = Run-Installer @('uninstall')
    if ($code -eq 0) {
        if (Test-GateBaseline -Report) { Pass 'uninstall restored the gate baseline files and service' } else { Fail 'uninstall baseline verify failed' }
        if (Test-Clean -Report) { Pass 'uninstall left no NUCFix service, files, startup changes or processes' } else { Fail 'uninstall left residue' }
        if ((Get-FileHash $live -Algorithm SHA256).Hash.ToUpperInvariant() -eq (Get-OriginalHash)) {
            Pass 'uninstall restored the original vendor binary'
        } else {
            Fail 'uninstall vendor binary hash mismatch'
        }
    } else {
        Fail ('uninstall returned ' + $code)
    }

    Step 'event log'
    $crashes = 0
    $nucfixEvents = 0
    $events = Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = '.NET Runtime'; StartTime = $startTime } -ErrorAction SilentlyContinue
    if ($events -ne $null) {
        $crashes = @($events | Where-Object { $_.Id -eq 1026 -and $_.Message -match 'UniwillService' }).Count
        $nucfixEvents = @($events | Where-Object { $_.Message -match 'NUCFix' }).Count
    }
    if ($crashes -eq 0) { Pass 'no new UniwillService crash events' } else { Fail ('.NET Runtime 1026 events for UniwillService: ' + $crashes) }
    if ($nucfixEvents -eq 0) { Pass 'no .NET Runtime events for NUCFix' } else { Fail ('.NET Runtime events mentioning NUCFix: ' + $nucfixEvents) }
}
catch {
    Fail ('exception: ' + $_.Exception.Message)
}
finally {
    Remove-Item Env:\NUCFIX_INSTALL_TEST -ErrorAction SilentlyContinue
    try { Recover-Baseline } catch { Fail ('final recovery: ' + $_.Exception.Message) }
    if (-not (Test-Clean)) { Fail 'final environment is not clean' } else { Pass 'final environment is back on the baseline' }
    Write-Host "`n== summary"
    if ($failures.Count -eq 0) { Write-Host 'RESULT: PASS'; $exit = 0 }
    else { Write-Host ('RESULT: FAIL (' + $failures.Count + ')'); $failures | ForEach-Object { Write-Host ('  - ' + $_) }; $exit = 1 }
    Stop-Transcript | Out-Null
    exit $exit
}