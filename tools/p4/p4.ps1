$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)

$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$staging = Join-Path $root 'staging'
$log = Join-Path $staging 'p4.log'
$installer = Join-Path $root 'src\NUCFix.Installer\bin\NUCFix.Installer.exe'
$setupExe = Join-Path $root 'src\NUCFix.Setup\bin\NUCFix.Setup.exe'
$patcher = Join-Path $root 'src\NUCFix.Patcher\bin\NUCFix.Patcher.exe'
$coreCli = Join-Path $root 'tools\core-cli\bin\CoreCli.exe'
$ui = Join-Path $root 'src\NUCFix.Ui\bin\NUCFix.Ui.exe'
$repoManifest = Join-Path $root 'baseline\manifest.json'
$specPath = Join-Path $root 'patches\uniwillservice-1.0.3.11.json'
$gateBaseline = Join-Path $staging 'p4-baseline'
$gateManifest = Join-Path $gateBaseline 'manifest.json'
$installDir = 'C:\Program Files\NUCFix'
$statePath = 'C:\ProgramData\NUCFix\installer-state.json'
$desiredPath = 'C:\ProgramData\NUCFix\desired.json'
$arpKey = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\NUCFix'
$shortcut = 'C:\ProgramData\Microsoft\Windows\Start Menu\Programs\NUC控制台.lnk'
$live = 'C:\Windows\System32\UniwillService\UniwillService.exe'
$managedBak = $live + '.bak'
$driverStore = 'C:\Windows\System32\DriverStore\FileRepository\uniwillservice.inf_amd64_98f8981abf71cc43\UniwillService.exe'
$dump = Join-Path $staging 'p4-ui.json'
$stages = @('snapshot', 'vendor-stopped', 'patched', 'files', 'service', 'startup', 'vendor-started', 'core-started', 'verified')
$failures = @()
$startTime = Get-Date
$driverHashAtStart = $null
$nssTaskStateAtStart = $null
$consoleBlockedAtStart = $null
$fanCurveFixtureSet = $false
$fanCurveKeyExistedAtStart = $false
$fanCurveBaselinePresentAtStart = $false
$fanCurveBaselineAtStart = $null
$nssTaskBase = 'HKCU:\Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData'

Start-Transcript -Path $log -Force | Out-Null

# A previous round's gate baseline must not steer this round's recovery or clean check;
# the gate snapshot is captured again after recovery.
if (Test-Path $gateBaseline) { Remove-Item -Path $gateBaseline -Recurse -Force }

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

function Get-Hash([string]$path) {
    if (-not (Test-Path $path)) { return '' }
    return (Get-FileHash -Path $path -Algorithm SHA256).Hash.ToUpperInvariant()
}

function Remove-ManagedBak {
    if (-not (Test-Path $managedBak)) { return }
    if ((Get-Hash $managedBak) -eq (Get-OriginalHash)) {
        try { Remove-Item $managedBak -Force -ErrorAction Stop } catch { Write-Host ('recover: .bak: ' + $_.Exception.Message) }
    } else {
        Write-Host ('recover: kept .bak that does not match the original: ' + $managedBak)
    }
}

function Get-ConsolePair {
    $dir = Join-Path $env:SystemRoot 'System32\UniwillService'
    return [pscustomobject]@{
        Enabled = (Join-Path $dir 'UniwillConsole.exe')
        Blocked = (Join-Path $dir '1UniwillConsole.bak')
    }
}

# 门禁自己布置启用态：Core 的写路径由 p3 覆盖，这里只关心 restore 能否在任意开关态下归一。
function Set-ConsoleEnabled([bool]$enabled) {
    $pair = Get-ConsolePair
    $from = $pair.Blocked
    $to = $pair.Enabled
    if (-not $enabled) { $from = $pair.Enabled; $to = $pair.Blocked }
    if (-not (Test-Path -LiteralPath $from)) { throw ('console rename source missing: ' + $from) }
    if (Test-Path -LiteralPath $to) { throw ('console rename target already exists: ' + $to) }
    $before = (Get-FileHash -LiteralPath $from -Algorithm SHA256).Hash
    Move-Item -LiteralPath $from -Destination $to
    $after = (Get-FileHash -LiteralPath $to -Algorithm SHA256).Hash
    if ($before -ne $after) { throw 'console rename changed the bytes' }
    return $after
}

function Get-ConsoleOriginalHash {
    if (-not (Test-Path $gateManifest)) { return '' }
    $m = Get-Content $gateManifest -Raw | ConvertFrom-Json
    $pair = Get-ConsolePair
    foreach ($entry in @($m.files)) {
        if ($entry.Path -eq $pair.Blocked -or $entry.Path -eq $pair.Enabled) {
            return ([string]$entry.Sha256).ToUpperInvariant()
        }
    }
    return ''
}

function Test-PowerWallKey {
    return (Test-Path 'HKLM:\SOFTWARE\NUCFix\PowerWall')
}

function Set-PowerWallFixture {
    $key = 'HKLM:\SOFTWARE\NUCFix\PowerWall'
    if (-not (Test-Path $key)) { New-Item -Path $key -Force | Out-Null }
    Set-ItemProperty -LiteralPath $key -Name 'Walls' -Value ([byte[]]@(55, 85, 40, 70, 25, 55, 90, 100)) -Type Binary
    Set-ItemProperty -LiteralPath $key -Name 'GpuWalls' -Value ([byte[]]@(30, 15, 20, 10, 10, 0, 40, 20)) -Type Binary
}

function Remove-PowerWallFixture {
    Remove-Item -LiteralPath 'HKLM:\SOFTWARE\NUCFix\PowerWall' -Recurse -Force -ErrorAction SilentlyContinue
}

function Test-FanCurveValue([string]$name) {
    $key = 'HKLM:\SOFTWARE\NUCFix\FanCurve'
    if (-not (Test-Path $key)) { return $false }
    return ((Get-Item -LiteralPath $key).GetValueNames() -contains $name)
}

function Get-FanCurveValue([string]$name) {
    $key = 'HKLM:\SOFTWARE\NUCFix\FanCurve'
    if (-not (Test-Path $key)) { return $null }
    return (Get-ItemProperty -LiteralPath $key -Name $name -ErrorAction SilentlyContinue).$name
}

function Set-FanCurveFixture {
    $key = 'HKLM:\SOFTWARE\NUCFix\FanCurve'
    if (-not $script:fanCurveFixtureSet) {
        $script:fanCurveKeyExistedAtStart = Test-Path $key
        $script:fanCurveBaselinePresentAtStart = Test-FanCurveValue 'Baseline'
        $script:fanCurveBaselineAtStart = $null
        if ($script:fanCurveBaselinePresentAtStart) { $script:fanCurveBaselineAtStart = Get-FanCurveValue 'Baseline' }
        $script:fanCurveFixtureSet = $true
    }
    if (-not (Test-Path $key)) { New-Item -Path $key -Force | Out-Null }
    $curves = New-Object byte[] 290
    $curves[0] = 1
    $curves[1] = 63
    $baseline = New-Object byte[] 288
    for ($i = 0; $i -lt 288; $i++) { $baseline[$i] = 55 }
    Set-ItemProperty -LiteralPath $key -Name 'Curves' -Value $curves -Type Binary
    if (-not $script:fanCurveBaselinePresentAtStart) {
        Set-ItemProperty -LiteralPath $key -Name 'Baseline' -Value $baseline -Type Binary
    }
}

# Removes the planted Curves value and puts Baseline (and the key itself) back to the state
# seen before the first fixture call.
function Restore-FanCurveFixture {
    $key = 'HKLM:\SOFTWARE\NUCFix\FanCurve'
    if (-not (Test-Path $key)) { return }
    Remove-ItemProperty -LiteralPath $key -Name 'Curves' -ErrorAction SilentlyContinue
    if (-not $script:fanCurveFixtureSet) { return }
    if ($script:fanCurveBaselinePresentAtStart) {
        Set-ItemProperty -LiteralPath $key -Name 'Baseline' -Value ([byte[]]$script:fanCurveBaselineAtStart) -Type Binary
    }
    else {
        Remove-ItemProperty -LiteralPath $key -Name 'Baseline' -ErrorAction SilentlyContinue
    }
    $script:fanCurveFixtureSet = $false
    $script:fanCurveBaselineAtStart = $null
    if (-not $script:fanCurveKeyExistedAtStart) {
        $item = Get-Item -LiteralPath $key -ErrorAction SilentlyContinue
        if ($item -ne $null -and $item.ValueCount -eq 0 -and $item.SubKeyCount -eq 0) {
            Remove-Item -LiteralPath $key -Force -ErrorAction SilentlyContinue
        }
    }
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
    if (-not (Test-Path $runKey)) { New-Item -Path $runKey | Out-Null }
    if (-not (Test-Path $approvedKey)) { New-Item -Path $approvedKey | Out-Null }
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
    Get-Process -Name 'NUCFix.Ui', 'NUCFix.Core', 'NUCFix.Tray' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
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
    if (Test-Path $arpKey) {
        if ($Report) { Fail 'ARP uninstall registry key still exists' }
        $ok = $false
    }
    $procs = @(Get-Process -Name 'NUCFix.Ui', 'NUCFix.Core', 'NUCFix.Tray' -ErrorAction SilentlyContinue)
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
    if (Test-Path $managedBak) {
        if ($Report) { Fail ('managed .bak is still present: ' + $managedBak) }
        $ok = $false
    }
    if ($script:driverHashAtStart -ne $null -and (Get-Hash $driverStore) -ne $script:driverHashAtStart) {
        if ($Report) { Fail ('driver store copy changed: ' + (Get-Hash $driverStore)) }
        $ok = $false
    }
    if (Test-PowerWallKey) {
        if ($Report) { Fail 'the power wall registry key survived' }
        $ok = $false
    }
    if (Test-FanCurveValue 'Curves') {
        if ($Report) { Fail 'the custom fan curve blob survived' }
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
    if (Test-Path $arpKey) {
        try { Remove-Item -Path $arpKey -Recurse -Force -ErrorAction Stop } catch { Write-Host ('recover: arp key: ' + $_.Exception.Message) }
    }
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
    $restoreFailed = $false
    if ($needsRestore) {
        $restoreCode = 1
        try {
            & $patcher restore --manifest $manifest --stop-service --start-service | ForEach-Object { Write-Host $_ }
            $restoreCode = $LASTEXITCODE
        } catch {
            Write-Host ('recover: patcher restore: ' + $_.Exception.Message)
        }
        if ($restoreCode -ne 0) {
            $restoreFailed = $true
            Fail ('recover: restore failed (exit ' + [string]$restoreCode + '); the managed .bak is kept for the next attempt')
        }
    }
    if (-not $restoreFailed) { Remove-ManagedBak }
    Remove-PowerWallFixture
    Restore-FanCurveFixture
    Set-Nss $manifest
    if ($script:nssTaskStateAtStart -ne $null) {
        try { Set-NssTaskState $script:nssTaskStateAtStart } catch { Write-Host ('recover: nss task: ' + $_.Exception.Message) }
    }
    $svc = Get-Service -Name 'UniwillService' -ErrorAction SilentlyContinue
    if ($svc -eq $null -or $svc.Status -ne 'Running') {
        try { Start-Service -Name 'UniwillService' } catch { }
        $null = Wait-ServiceState 'UniwillService' 'Running' 30
    }

    # 改名对不在 restore 的触发条件里：厂商二进制完好时上面根本不会 restore，所以这里
    # 无条件把组件归一到门禁开始的方向，启用态 T0 夹具才不会把机器留在启用态。
    if ($script:consoleBlockedAtStart -ne $null) {
        try {
            $pair = Get-ConsolePair
            $wantBlocked = [bool]$script:consoleBlockedAtStart
            $from = $pair.Enabled
            $to = $pair.Blocked
            if (-not $wantBlocked) { $from = $pair.Blocked; $to = $pair.Enabled }
            $expected = Get-ConsoleOriginalHash
            if ($expected -ne '' -and (Test-Path -LiteralPath $from) -and -not (Test-Path -LiteralPath $to)) {
                if ((Get-Hash $from) -eq $expected) {
                    $null = Set-ConsoleEnabled (-not $wantBlocked)
                    Write-Host ('recover: console pair normalized to ' + (Split-Path $to -Leaf))
                } else {
                    Fail 'recover: console name is not the vendor original; left untouched'
                }
            }
        } catch { Write-Host ('recover: console pair: ' + $_.Exception.Message) }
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

function Test-Tray([string]$executable, [string]$statusPipe) {
    $ok = $true

    $statusText = ''
    $statusDeadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $statusDeadline) {
        $statusText = (@(& $coreCli status $statusPipe) -join "`n")
        if ($statusText -match '"ok":true' -and $statusText -match '"profile"') { break }
        Start-Sleep -Milliseconds 500
    }
    if ($statusText -match '"ok":true' -and $statusText -match '"profile"') {
        Pass 'installed core serves the status pipe'
    } else {
        Fail ('installed core status pipe: ' + $statusText)
        $ok = $false
    }

    $trayProcess = $null
    for ($i = 0; $i -lt 40; $i++) {
        foreach ($candidate in @(Get-Process -Name 'NUCFix.Tray' -ErrorAction SilentlyContinue)) {
            try {
                if ($candidate.SessionId -ne 0) { $trayProcess = $candidate; break }
            } catch {
            }
        }
        if ($trayProcess -ne $null) { break }
        Start-Sleep -Milliseconds 500
    }

    if ($trayProcess -eq $null) {
        Write-Host 'note: no tray host in an interactive session; skipping the process assertion'
    } else {
        $path = $null
        try { $path = $trayProcess.MainModule.FileName } catch { }
        if ($path -eq $null) {
            Write-Host 'note: tray image path is not readable; skipping the path assertion'
        } elseif ($path.Equals($executable, [StringComparison]::OrdinalIgnoreCase)) {
            Pass ('tray host runs in session ' + $trayProcess.SessionId)
        } else {
            Fail ('tray host image path: ' + [string]$path)
            $ok = $false
        }
        $count = @(Get-Process -Name 'NUCFix.Tray' -ErrorAction SilentlyContinue |
            Where-Object { $_.SessionId -ne 0 }).Count
        if ($count -eq 1) { Pass 'exactly one tray host per session' }
        else { Fail ('tray host count: ' + $count); $ok = $false }

        # The tray now owns a dedicated watch pipe, so the diagnostic pipe must stay readable for
        # tools while the tray is resident.
        $resident = (@(& $coreCli status $statusPipe) -join "`n")
        if ($resident -match '"ok":true' -and $resident -match '"profile"') {
            Pass 'diagnostic status pipe stays readable while the tray is resident'
        } else {
            Fail ('diagnostic status pipe blocked by the resident tray: ' + $resident)
            $ok = $false
        }

        # 互斥证据在 Core 日志的 idle clock 行：屏蔽态 self、放行态 vendor。安装态走同一条
        # 判据（改名对），翻一次再翻回来，确认时钟交接和收回都落地。
        $coreLog = Join-Path $env:ProgramData 'NUCFix\logs\core.log'
        if (-not (Test-Path -LiteralPath $coreLog)) {
            Write-Host 'note: core.log is not readable; skipping the takeover assertion'
        } elseif ($resident -notmatch '"vendorConsoleEnabled":false') {
            Write-Host 'note: the vendor console is not blocked; skipping the takeover assertion'
        } else {
            $selfBefore = @(Select-String -LiteralPath $coreLog -SimpleMatch 'takeover=self' -ErrorAction SilentlyContinue).Count
            if ($selfBefore -eq 0) {
                $deadline = (Get-Date).AddSeconds(20)
                while ((Get-Date) -lt $deadline -and $selfBefore -eq 0) {
                    Start-Sleep -Milliseconds 500
                    $selfBefore = @(Select-String -LiteralPath $coreLog -SimpleMatch 'takeover=self' -ErrorAction SilentlyContinue).Count
                }
            }
            if ($selfBefore -gt 0) {
                Pass 'takeover: the installed idle clock serves while the vendor console is blocked'
            } else {
                Fail 'the installed idle clock never reported takeover=self'
                $ok = $false
            }

            $enable = (@(& $coreCli set vendorConsole true) -join '')
            if ($enable -match '"confirmed":true') {
                $seen = $false
                $deadline = (Get-Date).AddSeconds(20)
                while ((Get-Date) -lt $deadline) {
                    if (@(Select-String -LiteralPath $coreLog -SimpleMatch 'takeover=vendor' -ErrorAction SilentlyContinue).Count -gt 0) { $seen = $true; break }
                    Start-Sleep -Milliseconds 500
                }
                if ($seen) {
                    Pass 'takeover: the installed idle clock hands back to the vendor console'
                } else {
                    Fail 'the installed idle clock did not hand back to the vendor'
                    $ok = $false
                }
            } else {
                Fail ('could not enable the vendor console for the takeover assertion: ' + $enable)
                $ok = $false
            }

            $restore = (@(& $coreCli set vendorConsole false) -join '')
            $seen = $false
            $deadline = (Get-Date).AddSeconds(20)
            while ((Get-Date) -lt $deadline) {
                if (@(Select-String -LiteralPath $coreLog -SimpleMatch 'takeover=self' -ErrorAction SilentlyContinue).Count -gt $selfBefore) { $seen = $true; break }
                Start-Sleep -Milliseconds 500
            }
            if ($restore -match '"confirmed":true' -and $seen) {
                Pass 'takeover: blocking the component again returns the idle clock to this project'
            } else {
                Fail ('the idle clock did not return after re-blocking: ' + $restore)
                $ok = $false
            }
        }
    }
    return $ok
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

    $files = @('NUCFix.Core.exe', 'NUCFix.Contracts.dll', 'NUCFix.Ui.exe', 'NUCFix.Tray.exe', 'console-defaults.json', 'NUCFix.Patcher.exe', 'Mono.Cecil.dll', 'uniwillservice-1.0.3.11.json', 'NUCFix.Installer.exe')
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

    $arp = Get-ItemProperty -LiteralPath $arpKey -ErrorAction SilentlyContinue
    if ($arp -ne $null -and [string]$arp.InstallLocation -eq $installDir -and -not [string]::IsNullOrEmpty([string]$arp.DisplayVersion) -and -not [string]::IsNullOrEmpty([string]$arp.UninstallString)) {
        Pass ('ARP uninstall entry is registered: version=' + [string]$arp.DisplayVersion)
    } else {
        Fail 'ARP uninstall entry is missing or incomplete'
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
    if ($uiState -ne $null -and $uiState.page -eq 'control' -and [int]$uiState.tiles -eq 6 -and [int]$uiState.catalogItems -eq 24) {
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

    if (-not (Test-Tray (Join-Path $installDir 'NUCFix.Tray.exe') 'NUCFix.Status.v1')) { $ok = $false }

    return $ok
}

try {
    $principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'elevation required' }
    Write-Host 'elevated : True'
    $driverHashAtStart = Get-Hash $driverStore
    Write-Host ('driver    : ' + $driverHashAtStart + ' ' + $driverStore)
    if ($driverHashAtStart -ne (Get-OriginalHash)) { throw ('driver store copy is not the original: ' + $driverHashAtStart) }
    $pairAtStart = Get-ConsolePair
    $consoleBlockedAtStart = (Test-Path -LiteralPath $pairAtStart.Blocked) -and -not (Test-Path -LiteralPath $pairAtStart.Enabled)
    Write-Host ('console   : blockedAtStart=' + $consoleBlockedAtStart)

    Step 'recover any previous install'
    if (-not (Test-Path $installer) -or -not (Test-Path $patcher)) { throw 'installer or patcher is missing; run build.cmd first' }
    Recover-Baseline

    Step 'installer selftest'
    & $installer selftest | ForEach-Object { Write-Host $_ }
    if ($LASTEXITCODE -eq 0) { Pass 'installer selftest passed' } else { throw ('installer selftest failed: ' + $LASTEXITCODE) }

    Step 'tray selftest'
    $trayExe = Join-Path $root 'src\NUCFix.Tray\bin\NUCFix.Tray.exe'
    $traySelftestText = Join-Path $env:TEMP 'nucfix-tray-selftest.txt'
    if (Test-Path $traySelftestText) { Remove-Item $traySelftestText -Force }
    $traySelftest = Start-Process -FilePath $trayExe -ArgumentList '--selftest' -Wait -PassThru
    if ($traySelftest.ExitCode -eq 0) {
        Pass 'tray selftest passed'
    } else {
        if (Test-Path $traySelftestText) {
            Get-Content $traySelftestText | Where-Object { $_ -match '^fail' } | ForEach-Object { Write-Host $_ }
        }
        Fail ('tray selftest failed: ' + $traySelftest.ExitCode)
    }

    Step 'setup selftest'
    $setupSelftestLog = Join-Path $staging 'p4-setup-selftest.log'
    if (Test-Path $setupSelftestLog) { Remove-Item $setupSelftestLog -Force }
    $setupSelftest = Start-Process -FilePath $setupExe -ArgumentList '--selftest' -RedirectStandardOutput $setupSelftestLog -Wait -PassThru
    $setupSelftestText = if (Test-Path $setupSelftestLog) { Get-Content $setupSelftestLog -Raw } else { '' }
    if ($setupSelftest.ExitCode -eq 0 -and $setupSelftestText -match 'setup selftest: PASS') {
        Pass 'setup selftest passed'
    } else {
        if ($setupSelftestText) { Write-Host $setupSelftestText }
        Fail ('setup selftest failed: exit ' + $setupSelftest.ExitCode)
    }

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
    if ($detect.nssPackageInstalled -eq $true -and [string]$detect.nssPackageVersion -eq '1.44.25758.0' -and $detect.nssBinaryBackedUp -eq $false) {
        Pass ('detected NSS package identity: ' + [string]$detect.nssPackageFullName + ' binaryBackedUp=' + [string]$detect.nssBinaryBackedUp)
    } else {
        Fail ('NSS package detection: installed=' + [string]$detect.nssPackageInstalled + ' version=' + [string]$detect.nssPackageVersion + ' backedUp=' + [string]$detect.nssBinaryBackedUp)
    }
    if ([string]$detect.nssPackageBoundary -match 'does not recover the NSS program itself') {
        Pass 'detect reports the NSS backup boundary'
    } else {
        Fail ('detect NSS boundary: ' + [string]$detect.nssPackageBoundary)
    }

    Step 'capture gate baseline'
    if (Test-Path $gateBaseline) { Remove-Item -Path $gateBaseline -Recurse -Force }
    & $patcher snapshot --out $gateBaseline | ForEach-Object { Write-Host $_ }
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $gateManifest)) { throw 'gate baseline snapshot failed' }
    $gateInfo = Get-Content $gateManifest -Raw | ConvertFrom-Json
    if ($gateInfo.Complete -ne $true) { throw 'gate baseline snapshot is incomplete' }
    Pass 'gate baseline snapshot is complete'
    if ($gateInfo.Nss -ne $null -and $gateInfo.Nss.Installed -eq $true -and $gateInfo.Nss.BinaryBackedUp -eq $false -and [string]$gateInfo.Nss.Version -eq '1.44.25758.0') {
        Pass ('gate baseline records the NSS identity and backup boundary: ' + [string]$gateInfo.Nss.PackageFullName)
    } else {
        Fail ('gate baseline NSS block: ' + ($gateInfo.Nss | ConvertTo-Json -Compress))
    }

    Step 'managed .bak placement (fixture)'
    $fixture = Join-Path $staging 'p4-bak-fixture'
    if (Test-Path $fixture) { Remove-Item $fixture -Recurse -Force }
    New-Item -ItemType Directory -Path $fixture | Out-Null
    try {
        $fixtureLive = Join-Path $fixture 'live.exe'
        $fixtureStaged = Join-Path $fixture 'staged.exe'
        $fixtureStaged2 = Join-Path $fixture 'staged2.exe'
        $fixtureForeign = Join-Path $fixture 'foreign.exe'
        Copy-Item $live $fixtureLive -Force

        $fixturePatchText = @(& $patcher patch --in $fixtureLive --to $fixtureStaged --spec $specPath 2>&1)
        $fixturePatchCode = $LASTEXITCODE
        $fixturePatchJoined = $fixturePatchText -join "`n"
        if ($fixturePatchCode -eq 0 -and $fixturePatchJoined -match '(?m)^sites\s*:\s*29\s*$' -and
            $fixturePatchJoined -match '(?m)^wallSites\s*:\s*8\s*$' -and
            $fixturePatchJoined -match '(?m)^gpuSites\s*:\s*19\s*$' -and
            $fixturePatchJoined -match '(?m)^fanSites\s*:\s*3\s*$') {
            Pass 'patch reports all four passes separately: 29 catch, 8 cpu wall, 19 gpu wall, 3 fan curve sites'
        } else {
            Fail ('patch pass counts: exit ' + $fixturePatchCode + ' output=' + $fixturePatchJoined)
        }

        # The wall count is its own gate: a spec that disagrees with the binary must refuse
        # rather than ship a service that still writes factory walls.
        $wallSpecObject = Get-Content $specPath -Raw | ConvertFrom-Json
        $wallSpecObject.PowerWall.ExpectedSites = 9
        $badWallSpec = Join-Path $fixture 'bad-wall-spec.json'
        [IO.File]::WriteAllText($badWallSpec, ($wallSpecObject | ConvertTo-Json -Depth 12))
        $badWallText = @(& $patcher patch --in $fixtureLive --to (Join-Path $fixture 'bad-wall.exe') --spec $badWallSpec 2>&1)
        $badWallCode = $LASTEXITCODE
        if ($badWallCode -eq 2 -and (($badWallText -join "`n") -match 'wall site count mismatch') -and
            -not (Test-Path (Join-Path $fixture 'bad-wall.exe'))) {
            Pass 'patch refuses a power wall site count that disagrees with the spec'
        } else {
            Fail ('wall count gate: exit ' + $badWallCode + ' output=' + ($badWallText -join "`n"))
        }

        # The GPU pass has the same independent gate: its 19 sites include the two computation
        # reads that feed the "CTGP - 10" branch, so a short count means a half-overridden knob.
        $gpuSpecObject = Get-Content $specPath -Raw | ConvertFrom-Json
        $gpuSpecObject.GpuPowerWall.ExpectedSites = 20
        $badGpuSpec = Join-Path $fixture 'bad-gpu-spec.json'
        [IO.File]::WriteAllText($badGpuSpec, ($gpuSpecObject | ConvertTo-Json -Depth 12))
        $badGpuText = @(& $patcher patch --in $fixtureLive --to (Join-Path $fixture 'bad-gpu.exe') --spec $badGpuSpec 2>&1)
        $badGpuCode = $LASTEXITCODE
        if ($badGpuCode -eq 2 -and (($badGpuText -join "`n") -match 'GPU wall site count mismatch') -and
            -not (Test-Path (Join-Path $fixture 'bad-gpu.exe'))) {
            Pass 'patch refuses a GPU wall site count that disagrees with the spec'
        } else {
            Fail ('gpu wall count gate: exit ' + $badGpuCode + ' output=' + ($badGpuText -join "`n"))
        }

        # The fan pass has its own gate for the same reason: a short count would ship a
        # service that pushes factory tables for some of the three switch sites.
        $fanSpecObject = Get-Content $specPath -Raw | ConvertFrom-Json
        $fanSpecObject.FanCurve.ExpectedSites = 4
        $badFanSpec = Join-Path $fixture 'bad-fan-spec.json'
        [IO.File]::WriteAllText($badFanSpec, ($fanSpecObject | ConvertTo-Json -Depth 12))
        $badFanText = @(& $patcher patch --in $fixtureLive --to (Join-Path $fixture 'bad-fan.exe') --spec $badFanSpec 2>&1)
        $badFanCode = $LASTEXITCODE
        if ($badFanCode -eq 2 -and (($badFanText -join "`n") -match 'fan curve site count mismatch') -and
            -not (Test-Path (Join-Path $fixture 'bad-fan.exe'))) {
            Pass 'patch refuses a fan curve site count that disagrees with the spec'
        } else {
            Fail ('fan curve count gate: exit ' + $badFanCode + ' output=' + ($badFanText -join "`n"))
        }

        & $patcher place --in $fixtureStaged --to $fixtureLive --spec $specPath | Out-Null
        if ($LASTEXITCODE -eq 0 -and (Test-Path ($fixtureLive + '.bak')) -and (Get-Hash ($fixtureLive + '.bak')) -eq (Get-OriginalHash)) {
            Pass 'place creates the managed .bak with the original hash'
        } else {
            Fail 'place did not create a correct .bak'
        }

        & $patcher patch --in ($fixtureLive + '.bak') --to $fixtureStaged2 --spec $specPath | Out-Null
        & $patcher place --in $fixtureStaged2 --to $fixtureLive --spec $specPath | Out-Null
        if ($LASTEXITCODE -eq 0 -and (Get-Hash ($fixtureLive + '.bak')) -eq (Get-OriginalHash)) {
            Pass 'a repeated place keeps the .bak bytes'
        } else {
            Fail 'a repeated place modified the .bak'
        }

        Copy-Item $live $fixtureForeign -Force
        [IO.File]::WriteAllText($fixtureForeign + '.bak', 'FOREIGN')
        & $patcher place --in $fixtureStaged2 --to $fixtureForeign --spec $specPath | Out-Null
        if ($LASTEXITCODE -eq 2 -and [IO.File]::ReadAllText($fixtureForeign + '.bak') -eq 'FOREIGN') {
            Pass 'place refuses to overwrite a foreign .bak'
        } else {
            Fail ('place foreign .bak: exit ' + $LASTEXITCODE + ' content=' + [IO.File]::ReadAllText($fixtureForeign + '.bak'))
        }
    }
    finally {
        if (Test-Path $fixture) { Remove-Item $fixture -Recurse -Force }
    }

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

    $status = Get-InstallerStatus
    if ((Test-Path $managedBak) -and (Get-Hash $managedBak) -eq (Get-OriginalHash)) {
        Pass ('install created the managed .bak with the original hash: ' + $managedBak)
    } else {
        Fail 'install did not leave a correct UniwillService.exe.bak'
    }
    if ($status -ne $null -and [string]$status.state.BackupPath -eq $managedBak -and ([string]$status.state.BackupSha256).ToUpperInvariant() -eq (Get-OriginalHash)) {
        Pass 'installer state records the managed backup path and hash'
    } else {
        Fail ('installer state backup record: ' + ($status.state | ConvertTo-Json -Compress))
    }
    $installManifest = Join-Path ([string]$status.state.BackupDir) 'manifest.json'
    if (Test-Path $installManifest) {
        $installT0 = Get-Content $installManifest -Raw | ConvertFrom-Json
        $t0Baks = @($installT0.Files | Where-Object { $_.Path -match 'UniwillService\.exe\.bak$' })
        if ($t0Baks.Count -eq 0) { Pass 'installer T0 does not capture the managed .bak' } else { Fail 'installer T0 contains the managed .bak' }
    } else {
        Fail ('installer T0 manifest is missing: ' + $installManifest)
    }
    if ((Get-Hash $driverStore) -eq $driverHashAtStart) {
        Pass 'install left the driver store copy unchanged'
    } else {
        Fail ('driver store copy changed during install: ' + (Get-Hash $driverStore))
    }
    Write-Host ('links live: ' + ((fsutil hardlink list $live) -join '; '))
    Write-Host ('links bak : ' + ((fsutil hardlink list $managedBak) -join '; '))
    $liveLinks = @(fsutil hardlink list $live)
    $bakLinks = @(fsutil hardlink list $managedBak)
    $driverLinks = @(fsutil hardlink list $driverStore)
    if ($liveLinks.Count -eq 1 -and $bakLinks.Count -eq 1 -and $driverLinks.Count -eq 1) {
        Pass 'patched binary, managed .bak and driver store copy are separate entries'
    } else {
        Fail ('link counts: live=' + $liveLinks.Count + ' bak=' + $bakLinks.Count + ' driver=' + $driverLinks.Count)
    }

    $pruneText = @(& $patcher restore --manifest $gateManifest --dry-run --prune --stop-service 2>&1)
    $pruneCode = $LASTEXITCODE
    $pruneText | ForEach-Object { Write-Host $_ }
    if ($pruneCode -eq 0) { Pass 'prune dry-run succeeds with the managed .bak present' } else { Fail ('prune dry-run exit ' + $pruneCode) }
    if (($pruneText -join "`n") -match 'would prune:.*UniwillService\.exe\.bak') {
        Fail 'prune would delete the managed .bak'
    } else {
        Pass 'prune keeps the managed .bak'
    }
    if (($pruneText -join "`n") -match 'would prune:.*1UniwillConsole\.bak') {
        Fail 'prune would delete 1UniwillConsole.bak'
    } else {
        Pass 'prune keeps 1UniwillConsole.bak'
    }

    Step 'console component enabled before uninstall'
    $consolePair = Get-ConsolePair
    $consoleSha = $null
    try { $consoleSha = Set-ConsoleEnabled $true } catch { Fail ('could not enable the console component: ' + $_.Exception.Message) }
    if ($consoleSha -ne $null) {
        Pass 'console component renamed to the enabled name with unchanged bytes'
        $pruneEnabled = @(& $patcher restore --manifest $gateManifest --dry-run --prune --stop-service 2>&1)
        $pruneEnabledCode = $LASTEXITCODE
        $pruneEnabled | ForEach-Object { Write-Host $_ }
        $pruneEnabledText = $pruneEnabled -join "`n"
        if ($pruneEnabledCode -eq 0) { Pass 'prune dry-run succeeds with the console enabled' } else { Fail ('prune dry-run exit ' + $pruneEnabledCode) }
        if ($pruneEnabledText -match 'would normalize:.*UniwillConsole\.exe') {
            Pass 'restore would normalize the enabled console name'
        } else {
            Fail 'restore did not report it would normalize the console pair'
        }
        if ($pruneEnabledText -match 'would prune:.*UniwillConsole\.exe') {
            Fail 'prune would delete the enabled console name'
        } else {
            Pass 'prune keeps the enabled console name'
        }
    }

    Step 'osd autostart value and process before uninstall'
    $osdRunPath = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
    $osdExe = Join-Path $root 'src\NUCFix.Osd\bin\NUCFix.Osd.exe'
    Set-ItemProperty -LiteralPath $osdRunPath -Name 'NUCFixOsd' -Value ('"' + $osdExe + '"')
    # Point the planted process at an absent pipe so it stays in its reconnect backoff
    # instead of exiting on the live Core's enabled=false frame; uninstall must kill it.
    $osdProc = Start-Process -FilePath $osdExe -ArgumentList '--pipe','NUCFix.Osd.p4absent' -PassThru
    Start-Sleep -Milliseconds 500
    if ((Get-ItemProperty -LiteralPath $osdRunPath -Name 'NUCFixOsd' -ErrorAction SilentlyContinue) -ne $null -and
        -not $osdProc.HasExited) {
        Pass 'osd run value and process planted before uninstall'
    } else {
        Fail 'could not plant the osd run value and process'
    }
    # The vendor restore only reimports SOFTWARE\Uniwill, so this key is the one artifact
    # uninstall has to delete on its own.
    Set-PowerWallFixture
    if (Test-PowerWallKey) { Pass 'power wall blob planted before uninstall' } else { Fail 'could not plant the power wall blob' }
    Set-FanCurveFixture
    if ((Test-FanCurveValue 'Curves') -and (Test-FanCurveValue 'Baseline')) {
        Pass 'fan curve blobs planted before uninstall'
    } else {
        Fail 'could not plant the fan curve blobs'
    }

    Step 'uninstall'
    $code = Run-Installer @('uninstall')
    if ($code -eq 0) {
        if (Test-GateBaseline -Report) { Pass 'uninstall restored the gate baseline files and service' } else { Fail 'uninstall baseline verify failed' }
        if ((Test-Path -LiteralPath $consolePair.Blocked) -and -not (Test-Path -LiteralPath $consolePair.Enabled)) {
            Pass 'uninstall normalized the console pair back to the blocked name'
        } else {
            Fail 'uninstall did not normalize the console rename pair'
        }
        if ((Get-ItemProperty -LiteralPath $osdRunPath -Name 'NUCFixOsd' -ErrorAction SilentlyContinue) -eq $null) {
            Pass 'uninstall removed the NUCFixOsd run value'
        } else {
            Fail 'NUCFixOsd run value survived uninstall'
        }
        if (@(Get-Process -Name 'NUCFix.Osd' -ErrorAction SilentlyContinue).Count -eq 0) {
            Pass 'uninstall stopped the osd process'
        } else {
            Fail 'osd process survived uninstall'
        }
        if (Test-Clean -Report) { Pass 'uninstall left no NUCFix service, files, startup changes or processes' } else { Fail 'uninstall left residue' }
        if ((Get-FileHash $live -Algorithm SHA256).Hash.ToUpperInvariant() -eq (Get-OriginalHash)) {
            Pass 'uninstall restored the original vendor binary'
        } else {
            Fail 'uninstall vendor binary hash mismatch'
        }
        if (-not (Test-Path $managedBak)) { Pass 'uninstall removed the managed .bak' } else { Fail 'managed .bak survived uninstall' }
        if (-not (Test-PowerWallKey)) { Pass 'uninstall removed the power wall registry key' } else { Fail 'power wall registry key survived uninstall' }
        if (-not (Test-FanCurveValue 'Curves') -and (Test-FanCurveValue 'Baseline')) {
            Pass 'uninstall removed the custom fan curve blob and kept the factory baseline'
        } else {
            Fail ('fan curve cleanup: Curves=' + [string](Test-FanCurveValue 'Curves') +
                ' Baseline=' + [string](Test-FanCurveValue 'Baseline'))
        }
    } else {
        Fail ('uninstall returned ' + $code)
    }
    Remove-ItemProperty -LiteralPath $osdRunPath -Name 'NUCFixOsd' -ErrorAction SilentlyContinue
    Stop-Process -Name 'NUCFix.Osd' -Force -ErrorAction SilentlyContinue
    Restore-FanCurveFixture

    Step 'degraded uninstall with a corrupt T0'
    $code = Run-Installer @('install', '--no-start-ui')
    if ($code -eq 0 -and (Test-Installed)) {
        Pass 'second install verified'
    } else {
        Fail ('second install failed: exit ' + $code)
        Recover-Baseline
    }
    if ($code -eq 0) {
        $installStatus = Get-InstallerStatus
        $installBackupDir = [string]$installStatus.state.BackupDir
        $t0Vendor = Join-Path $installBackupDir 'files\system32\UniwillService.exe'
        $t0Save = $t0Vendor + '.save'
        if (-not (Test-Path $t0Vendor)) {
            Fail ('installer T0 vendor copy is missing: ' + $t0Vendor)
        } else {
            Copy-Item $t0Vendor $t0Save -Force
            try {
                $bytes = [IO.File]::ReadAllBytes($t0Vendor)
                $bytes[0] = [byte]($bytes[0] -bxor 0xFF)
                [IO.File]::WriteAllBytes($t0Vendor, $bytes)

                if ((Get-Hash $managedBak) -eq (Get-OriginalHash)) {
                    Pass 'managed .bak is present before the degraded uninstall'
                } else {
                    Fail 'managed .bak is missing before the degraded uninstall'
                }

                $guard = @(& $patcher restore --manifest (Join-Path $installBackupDir 'manifest.json') --dry-run --stop-service 2>&1)
                $guardCode = $LASTEXITCODE
                $guard | ForEach-Object { Write-Host $_ }
                if ($guardCode -eq 2 -and (($guard -join "`n") -match 'corrupt')) {
                    Pass 'a corrupt T0 still refuses the full restore (exit 2)'
                } else {
                    Fail ('corrupt T0 guard: exit ' + $guardCode)
                }

                $out = @(& $installer uninstall 2>&1)
                $code = $LASTEXITCODE
                $text = $out -join "`n"
                $out | ForEach-Object { Write-Host $_ }
                if ($code -eq 0) { Pass 'degraded uninstall exits 0' } else { Fail ('degraded uninstall returned ' + $code) }
                if ($text -match 'DEGRADED') { Pass 'degraded uninstall reports DEGRADED' } else { Fail 'degraded uninstall did not report DEGRADED' }
                $status = Get-InstallerStatus
                if ($status -ne $null -and $status.state.Degraded -eq $true -and [string]$status.state.Stage -eq 'uninstalled-degraded') {
                    Pass 'installer state records the degraded uninstall'
                } else {
                    Fail ('degraded installer state: ' + ($status | ConvertTo-Json -Compress))
                }
                if ((Get-Hash $live) -eq (Get-OriginalHash)) {
                    Pass 'degraded uninstall restored the vendor binary from .bak'
                } else {
                    Fail ('degraded vendor hash: ' + (Get-Hash $live))
                }
                if (-not (Test-Path $managedBak)) { Pass 'degraded restore consumed the managed .bak' } else { Fail 'managed .bak survived the degraded restore' }
                if ((Get-Hash $driverStore) -eq $driverHashAtStart) {
                    Pass 'degraded uninstall left the driver store copy unchanged'
                } else {
                    Fail 'driver store copy changed during the degraded uninstall'
                }
            }
            finally {
                Copy-Item $t0Save $t0Vendor -Force
                Remove-Item $t0Save -Force -ErrorAction SilentlyContinue
            }
        }
    }

    # a degraded uninstall keeps state and backups for inspection; clear them before the clean check
    $status = Get-InstallerStatus
    $degradedBackupDir = ''
    if ($status -ne $null) { $degradedBackupDir = [string]$status.state.BackupDir }
    if (Test-Path $statePath) { Remove-Item $statePath -Force -ErrorAction SilentlyContinue }
    if ($degradedBackupDir.Length -gt 0 -and (Test-Path $degradedBackupDir)) {
        Remove-Item $degradedBackupDir -Recurse -Force -ErrorAction SilentlyContinue
    }
    if ($degradedBackupDir.Length -gt 0) {
        $backupRoot = Split-Path $degradedBackupDir -Parent
        if ((Test-Path $backupRoot) -and @(Get-ChildItem $backupRoot -Force).Count -eq 0) {
            Remove-Item $backupRoot -Force -ErrorAction SilentlyContinue
        }
    }
    if (Test-GateBaseline -Report) { Pass 'gate baseline is valid again after the fault injection' } else { Fail 'gate baseline is still corrupt after the fault injection' }
    if (Test-Clean -Report) { Pass 'environment is clean after the degraded uninstall' } else { Fail 'degraded uninstall left residue' }

    Step 'rollback with the console component enabled'
    $code = Run-Installer @('install', '--no-start-ui')
    if ($code -ne 0) {
        Fail ('install for the enabled-console rollback failed: exit ' + $code)
        Recover-Baseline
    }
    else {
        try { $null = Set-ConsoleEnabled $true } catch { Fail ('could not enable the console component before rollback: ' + $_.Exception.Message) }
        $code = Run-Installer @('rollback')
        if ($code -eq 0) {
            Pass 'rollback succeeded with the console component enabled'
        } else {
            Fail ('rollback returned ' + $code)
            Recover-Baseline
        }
        if (Test-GateBaseline -Report) { Pass 'rollback normalized the console pair and verify matches' } else { Fail 'rollback baseline verify failed' }
        $rollbackPair = Get-ConsolePair
        if ((Test-Path -LiteralPath $rollbackPair.Blocked) -and -not (Test-Path -LiteralPath $rollbackPair.Enabled)) {
            Pass 'rollback left only the blocked console name'
        } else {
            Fail 'rollback did not normalize the console rename pair'
        }
        if (Test-Clean -Report) { Pass 'environment is clean after the enabled-console rollback' } else { Fail 'enabled-console rollback left residue' }
    }

    Step 'enabled-state T0: install, block, uninstall and rollback'
    # 反向的唯一真实来源：先把组件翻到启用名，再让安装器采集 T0。屏蔽态 T0 的夹具
    # 覆盖不到这个方向，而它正是卸载/回滚会锁死的那条链。
    $pair = Get-ConsolePair
    try {
        foreach ($mode in @('uninstall', 'rollback')) {
            if ((Test-Path -LiteralPath $pair.Blocked) -and -not (Test-Path -LiteralPath $pair.Enabled)) {
                $null = Set-ConsoleEnabled $true
            }
            $code = Run-Installer @('install', '--no-start-ui')
            if ($code -ne 0) {
                Fail ('install with an enabled-state T0 failed: exit ' + $code)
                Recover-Baseline
                continue
            }

            $status = Get-InstallerStatus
            $enabledT0 = Join-Path ([string]$status.state.BackupDir) 'manifest.json'
            $t0 = Get-Content $enabledT0 -Raw | ConvertFrom-Json
            $hasEnabled = @($t0.files | Where-Object { $_.Path -eq $pair.Enabled }).Count -gt 0
            $hasBlocked = @($t0.files | Where-Object { $_.Path -eq $pair.Blocked }).Count -gt 0
            if ($hasEnabled -and -not $hasBlocked) {
                Pass ('installer T0 captured the enabled console name (' + $mode + ')')
            } else {
                Fail ('installer T0 missed the enabled name: enabled=' + $hasEnabled + ' blocked=' + $hasBlocked)
            }
            # 卸载会删掉整个 T0，所以先留一份供还原后复核。verify 的 drivers 段按清单所在
            # 目录找导出备份，drivers 子树必须一起搬，否则会假报 missing backup。
            $savedDir = Join-Path $staging ('p4-enabled-t0-' + $mode)
            New-Item -ItemType Directory -Path $savedDir -Force | Out-Null
            $savedT0 = Join-Path $savedDir 'manifest.json'
            Copy-Item -LiteralPath $enabledT0 -Destination $savedT0 -Force
            $t0Drivers = Join-Path ([string]$status.state.BackupDir) 'drivers'
            if (Test-Path -LiteralPath $t0Drivers) {
                Copy-Item -LiteralPath $t0Drivers -Destination (Join-Path $savedDir 'drivers') -Recurse -Force
            }

            $blockText = (@(& $coreCli set vendorConsole false 2>&1)) -join ''
            if ($blockText -match '"confirmed":true') {
                Pass ('core blocked the component under an enabled-state T0 (' + $mode + ')')
            } else {
                Fail ('core could not block under an enabled-state T0: ' + $blockText)
            }

            # 安装态本来就有 drift（厂商二进制已打补丁、NSS 守卫已删），所以这里只隔离
            # 改名对这一项：清单名缺失必须走 counterpart 豁免，不能报 missing/extra。
            $verifyText = (@(& $patcher verify --manifest $enabledT0 2>&1)) -join "`n"
            $verifyText -split "`n" | ForEach-Object { Write-Host $_ }
            $pairExempt = $verifyText -match 'console\s*:\s*blocked \(rename pair\)'
            $pairDrift = $verifyText -match '(missing|extra|size|hash)\s*:.*UniwillConsole'
            if ($pairExempt -and -not $pairDrift) {
                Pass ('verify exempts the blocked manifest name through its counterpart (' + $mode + ')')
            } else {
                Fail ('verify rename-pair handling: exempt=' + $pairExempt + ' pairDrift=' + $pairDrift)
            }

            $code = Run-Installer @($mode)
            if ($code -eq 0) {
                Pass ($mode + ' succeeded under an enabled-state T0')
            } else {
                Fail ($mode + ' returned ' + $code + ' under an enabled-state T0')
                Recover-Baseline
            }
            if ((Test-Path -LiteralPath $pair.Enabled) -and -not (Test-Path -LiteralPath $pair.Blocked)) {
                Pass ($mode + ' normalized the pair back to the enabled T0 name')
            } else {
                Fail ($mode + ' did not normalize to the enabled T0 name')
            }
            if ((Get-Hash $pair.Enabled) -eq (Get-ConsoleOriginalHash)) {
                Pass ('console bytes are still the vendor original after ' + $mode)
            } else {
                Fail ('console bytes changed during the enabled-state T0 ' + $mode)
            }
            & $patcher verify --manifest $savedT0 | ForEach-Object { Write-Host $_ }
            if ($LASTEXITCODE -eq 0) {
                Pass ($mode + ' restored the enabled-state T0 and verify matches it')
            } else {
                Fail ($mode + ' left drift against the enabled-state T0: exit ' + $LASTEXITCODE)
            }
            if (Test-Clean -Report) {
                Pass ('environment is clean after the enabled-state T0 ' + $mode)
            } else {
                Fail ('enabled-state T0 ' + $mode + ' left residue')
            }
        }
    }
    catch {
        Fail ('enabled-state T0 fixture: ' + $_.Exception.Message)
    }
    finally {
        # 无条件回到门禁开始的方向，后面的事件断言与收尾都按屏蔽态判定。
        try { Recover-Baseline } catch { Fail ('enabled-state T0 recovery: ' + $_.Exception.Message) }
    }
    if (Test-GateBaseline -Report) { Pass 'gate baseline is valid again after the enabled-state T0 fixture' } else { Fail 'gate baseline is corrupt after the enabled-state T0 fixture' }

    Step 'rollback restores the vendor binary before the NSS startup chain'
    # 「动作已落注册表、状态未存」的中断窗口留下的状态形状：任务键在位，而备份说它不在。
    # NSS 恢复必然失败，但厂商二进制必须已经回到原厂——否则补丁版二进制加上留存的状态文件
    # 会让预检永久拒装，只能手动跑 Patcher 脱困。
    $nssTaskBefore = Get-NssTaskState
    if ($nssTaskBefore -eq $null) {
        Pass 'nss task key is absent; the interrupted-startup rollback case does not apply'
    }
    else {
        $code = Run-Installer @('install', '--no-start-ui')
        if ($code -ne 0) {
            Fail ('install for the interrupted-startup rollback failed: exit ' + $code)
            Recover-Baseline
        }
        else {
            $interruptedBackupDir = ''
            try {
                $state = Get-Content $statePath -Raw | ConvertFrom-Json
                $interruptedBackupDir = [string]$state.BackupDir
                $state.NssTaskFound = $false
                $state.NssTaskCreated = $false
                $state.NssTaskStatePresent = $false
                $state.MaxStage = 'startup'
                $state.Stage = 'startup'
                [IO.File]::WriteAllText($statePath, ($state | ConvertTo-Json -Depth 8 -Compress), [System.Text.UTF8Encoding]::new($false))
                Set-PowerWallFixture
                Set-FanCurveFixture

                $code = Run-Installer @('rollback')
                if ($code -eq 1) {
                    Pass 'interrupted-startup rollback reports the NSS failure'
                } else {
                    Fail ('interrupted-startup rollback returned ' + $code + ' instead of 1')
                }
                if ((Get-Hash $live) -eq (Get-OriginalHash)) {
                    Pass 'rollback restored the vendor binary before the NSS startup chain'
                } else {
                    Fail ('rollback left the vendor binary patched: ' + (Get-Hash $live))
                }
                if (-not (Test-Path $managedBak)) {
                    Pass 'rollback consumed the managed .bak before the NSS failure'
                } else {
                    Fail ('managed .bak survived the NSS failure: ' + $managedBak)
                }
                if (-not (Test-PowerWallKey)) {
                    Pass 'rollback removed the power wall registry key before the NSS failure'
                } else {
                    Fail 'power wall registry key survived the failed rollback'
                }
                if (-not (Test-FanCurveValue 'Curves') -and (Test-FanCurveValue 'Baseline')) {
                    Pass 'rollback removed the custom fan curve blob and kept the factory baseline'
                } else {
                    Fail ('fan curve cleanup after the failed rollback: Curves=' + [string](Test-FanCurveValue 'Curves') +
                        ' Baseline=' + [string](Test-FanCurveValue 'Baseline'))
                }
                $svc = Get-Service -Name 'UniwillService' -ErrorAction SilentlyContinue
                if ($svc -ne $null -and $svc.Status -eq 'Running') {
                    Pass 'vendor service is running after the NSS failure'
                } else {
                    Fail 'vendor service is not running after the NSS failure'
                }
                $after = Get-InstallerStatus
                $failedStage = ''
                $failedError = ''
                if ($after -ne $null) {
                    $failedStage = [string]$after.state.Stage
                    $failedError = [string]$after.state.LastError
                }
                if ($failedStage -eq 'rollback-failed' -and $failedError -match 'NSS native startup task did not restore') {
                    Pass 'the NSS failure is recorded in the rollback state'
                } else {
                    Fail ('rollback failure record: stage=' + $failedStage + ' error=' + $failedError)
                }
            }
            catch {
                Fail ('interrupted-startup rollback fixture: ' + $_.Exception.Message)
            }
            finally {
                # 失败回滚保留状态与备份，而 Recover-Baseline 不删它们：状态文件留着会让它
                # 再跑一次必失败的 rollback，所以先显式清掉再交给它还原其余部分。
                if (Test-Path $statePath) { Remove-Item $statePath -Force -ErrorAction SilentlyContinue }
                if (Test-Path ($statePath + '.tmp')) { Remove-Item ($statePath + '.tmp') -Force -ErrorAction SilentlyContinue }
                if ($interruptedBackupDir.Length -gt 0 -and (Test-Path $interruptedBackupDir)) {
                    Remove-Item $interruptedBackupDir -Recurse -Force -ErrorAction SilentlyContinue
                }
                if ($interruptedBackupDir.Length -gt 0) {
                    $backupRoot = Split-Path $interruptedBackupDir -Parent
                    if ((Test-Path $backupRoot) -and @(Get-ChildItem $backupRoot -Force).Count -eq 0) {
                        Remove-Item $backupRoot -Force -ErrorAction SilentlyContinue
                    }
                }
                try { Recover-Baseline } catch { Fail ('interrupted-startup recovery: ' + $_.Exception.Message) }
            }
            if (Test-GateBaseline -Report) { Pass 'gate baseline is valid again after the interrupted-startup rollback' } else { Fail 'gate baseline is corrupt after the interrupted-startup rollback' }
            if (Test-Clean -Report) { Pass 'environment is clean after the interrupted-startup rollback' } else { Fail 'interrupted-startup rollback left residue' }
        }
    }

    Step 'upgrade (clear-config and keep-config)'
    $upgradeCode = Run-Installer @('install', '--no-start-ui')
    if ($upgradeCode -ne 0) {
        Fail ('initial install for upgrade test failed: exit ' + $upgradeCode)
        Recover-Baseline
    }
    else {
        try {
            $clearMarker = '{"version":4,"savedUtc":"2026-01-01T00:00:00.0000000Z","items":[]}'
            [IO.File]::WriteAllText($desiredPath, $clearMarker, [System.Text.UTF8Encoding]::new($false))
            $codeClear = Run-Installer @('upgrade', '--no-start-ui')
            if ($codeClear -eq 0 -and (Test-Installed)) {
                Pass 'upgrade --clear-config succeeded and verified'
            } else {
                Fail ('upgrade --clear-config failed: exit ' + $codeClear)
            }
            if (-not (Test-Path $desiredPath)) {
                Pass 'upgrade --clear-config removed desired.json'
            } else {
                $afterClear = Get-Content $desiredPath -Raw -ErrorAction SilentlyContinue
                if ($afterClear -notmatch '2026-01-01T00:00:00') {
                    Pass 'upgrade --clear-config cleared the previous desired.json'
                } else {
                    Fail 'upgrade --clear-config kept the previous desired.json'
                }
            }
            $upgradeLog = Get-Content 'C:\ProgramData\NUCFix\logs\installer.log' -Raw -ErrorAction SilentlyContinue
            if ($upgradeLog -match 'stage=upgrade-uninstall' -and $upgradeLog -match 'stage=upgrade-install' -and $upgradeLog -match 'upgrade: config=clear') {
                Pass 'upgrade --clear-config logged both upgrade stages'
            } else {
                Fail 'upgrade --clear-config did not log expected stages'
            }

            $keepMarker = '{"version":4,"savedUtc":"2026-02-02T00:00:00.0000000Z","items":[]}'
            [IO.File]::WriteAllText($desiredPath, $keepMarker, [System.Text.UTF8Encoding]::new($false))
            $codeKeep = Run-Installer @('upgrade', '--keep-config', '--no-start-ui')
            if ($codeKeep -eq 0 -and (Test-Installed)) {
                Pass 'upgrade --keep-config succeeded and verified'
            } else {
                Fail ('upgrade --keep-config failed: exit ' + $codeKeep)
            }
            $afterKeep = if (Test-Path $desiredPath) { Get-Content $desiredPath -Raw -ErrorAction SilentlyContinue } else { '' }
            if ($afterKeep -match '2026-02-02T00:00:00') {
                Pass 'upgrade --keep-config preserved desired.json'
            } else {
                Fail ('upgrade --keep-config lost desired.json: ' + $afterKeep)
            }

            $codeUninst = Run-Installer @('uninstall')
            if ($codeUninst -eq 0 -and (Test-Clean -Report) -and (Test-GateBaseline -Report)) {
                Pass 'uninstall after upgrade tests returned to clean baseline'
            } else {
                Fail ('uninstall after upgrade tests failed: exit ' + $codeUninst)
            }
        }
        catch {
            Fail ('upgrade fixture: ' + $_.Exception.Message)
        }
        finally {
            if (-not (Test-Clean)) { try { Recover-Baseline } catch { Fail ('upgrade recovery: ' + $_.Exception.Message) } }
        }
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
    # Test-Clean 不看改名对（安装中途两个方向都合法），所以收尾单独断言方向。
    $pairFinal = Get-ConsolePair
    $blockedFinal = (Test-Path -LiteralPath $pairFinal.Blocked) -and -not (Test-Path -LiteralPath $pairFinal.Enabled)
    if ($consoleBlockedAtStart -ne $null -and $blockedFinal -eq [bool]$consoleBlockedAtStart) {
        Pass 'final console pair is back to the starting direction'
    } else {
        Fail ('final console pair direction is wrong: blocked=' + $blockedFinal + ' expected=' + $consoleBlockedAtStart)
    }
    Write-Host "`n== summary"
    if ($failures.Count -eq 0) { Write-Host 'RESULT: PASS'; $exit = 0 }
    else { Write-Host ('RESULT: FAIL (' + $failures.Count + ')'); $failures | ForEach-Object { Write-Host ('  - ' + $_) }; $exit = 1 }
    Stop-Transcript | Out-Null
    exit $exit
}