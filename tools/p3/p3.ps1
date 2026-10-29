$ErrorActionPreference = 'Stop'

$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$staging = Join-Path $root 'staging'
$log = Join-Path $staging 'p3.log'
$core = Join-Path $root 'src\NUCFix.Core\bin\NUCFix.Core.exe'
$ui = Join-Path $root 'src\NUCFix.Ui\bin\NUCFix.Ui.exe'
$cli = Join-Path $root 'tools\core-cli\bin\CoreCli.exe'
$inspector = Join-Path $root 'tools\inspect\Inspector.exe'
$patcher = Join-Path $root 'src\NUCFix.Patcher\bin\NUCFix.Patcher.exe'
$manifest = Join-Path $root 'baseline\manifest.json'
$spec = Join-Path $root 'patches\uniwillservice-1.0.3.11.json'
$live = 'C:\Windows\System32\UniwillService\UniwillService.exe'
$probePipe = 'NUCFix.UiProbe.v1'
$coreLog = Join-Path $staging 'p3-core.log'
$probeLog = Join-Path $staging 'p3-probe-core.log'
$dump1 = Join-Path $staging 'p3-ui1.json'
$dump2 = Join-Path $staging 'p3-ui2.json'
$dump3 = Join-Path $staging 'p3-ui3.json'
$selftestReport = Join-Path $staging 'p3-ui-selftest.txt'
$shot = Join-Path $staging 'p3-ui.png'
$failures = @()
$coreProc = $null
$probeCore = $null
$ui1 = $null
$ui2 = $null
$ui3 = $null
$patched = $false
$startTime = $null
$servicePid = 0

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

function Read-Dump([string]$path) {
    if (-not (Test-Path $path)) { return $null }
    try {
        $text = [System.IO.File]::ReadAllText($path, [System.Text.Encoding]::UTF8)
        return ($text | ConvertFrom-Json)
    } catch {
        return $null
    }
}

function Wait-Dump([string]$path, [scriptblock]$condition, [int]$seconds) {
    for ($i = 0; $i -lt ($seconds * 2); $i++) {
        $dump = Read-Dump $path
        if ($dump -ne $null -and (& $condition $dump)) { return $dump }
        Start-Sleep -Milliseconds 500
    }
    return $null
}

function Wait-CoreConnected([int]$seconds) {
    for ($i = 0; $i -lt $seconds; $i++) {
        try {
            $lines = & $cli status
            if ($lines.Count -ge 1 -and $lines[0] -match '"ok":true') {
                $snapshot = ($lines[0] | ConvertFrom-Json).snapshot
                if ($snapshot.connected) { return $snapshot }
            }
        } catch {
        }
        Start-Sleep -Seconds 1
    }
    return $null
}

function Wait-ServiceState([string]$state, [int]$seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        $svc = Get-Service -Name 'UniwillService' -ErrorAction SilentlyContinue
        if ($svc -ne $null -and $svc.Status.ToString() -eq $state) { return $true }
        Start-Sleep -Milliseconds 300
    }
    return $false
}

function Capture-Ui([int]$processId, [string]$path) {
    try {
        Add-Type -AssemblyName System.Drawing
        Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class P3Win32 {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
}
"@
        [P3Win32]::SetProcessDPIAware() | Out-Null
        $proc = Get-Process -Id $processId
        for ($i = 0; $i -lt 20; $i++) {
            $proc.Refresh()
            if ($proc.MainWindowHandle -ne [IntPtr]::Zero) { break }
            Start-Sleep -Milliseconds 250
        }
        $handle = $proc.MainWindowHandle
        if ($handle -eq [IntPtr]::Zero) { return $false }
        $rect = New-Object P3Win32+RECT
        [P3Win32]::GetWindowRect($handle, [ref]$rect) | Out-Null
        $width = $rect.Right - $rect.Left
        $height = $rect.Bottom - $rect.Top
        if ($width -le 0 -or $height -le 0) { return $false }
        $bitmap = New-Object System.Drawing.Bitmap $width, $height
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        $hdc = $graphics.GetHdc()
        $ok = [P3Win32]::PrintWindow($handle, $hdc, 2)
        $graphics.ReleaseHdc($hdc)
        $graphics.Dispose()
        if ($ok) { $bitmap.Save($path, [System.Drawing.Imaging.ImageFormat]::Png) }
        $bitmap.Dispose()
        return $ok
    } catch {
        return $false
    }
}

try {
    $principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'elevation required' }
    Write-Host 'elevated : True'

    Step 'cleanup stale ui and core processes'
    Get-Process -Name 'NUCFix.Ui', 'NUCFix.Core' -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Seconds 1

    Step 'ui selftest'
    if (Test-Path $selftestReport) { Remove-Item $selftestReport -Force }
    $self = Start-Process -FilePath $ui -ArgumentList ('--selftest "' + $selftestReport + '"') -Wait -PassThru
    $selfText = ''
    if (Test-Path $selftestReport) { $selfText = Get-Content $selftestReport -Raw }
    if ($self.ExitCode -eq 0 -and $selfText -match 'ui selftest: PASS') { Pass 'state classification and json parsing' }
    else { Fail ('ui selftest exit ' + $self.ExitCode + ': ' + $selfText) }

    Step 'core selftest'
    $coreSelfText = (& $core --selftest 2>&1 | Out-String)
    $coreSelfExit = $LASTEXITCODE
    $corePassCount = ([regex]::Matches($coreSelfText, '(?m)^PASS ')).Count
    if ($coreSelfExit -eq 0 -and $coreSelfText -match 'selftest: PASS' -and $corePassCount -ge 50) {
        Pass ('core selftest passed: ' + $corePassCount + ' checks')
    }
    else {
        throw ('core selftest failed: exit=' + $coreSelfExit + ', PASS count=' + $corePassCount + ' (required >= 50), output: ' + $coreSelfText)
    }

    Step 'ui has no hardware write path'
    $refs = (& $inspector refs $ui) -join "`n"
    if ($refs -match 'NUCFix.Contracts' -or $refs -match 'System.ServiceModel') { Fail ('ui references a write-capable assembly: ' + $refs) }
    else { Pass 'ui references only WPF and framework assemblies' }

    Step 'install patch on the live service binary'
    & $patcher verify --manifest $manifest | Out-Null
    if ($LASTEXITCODE -ne 0) { throw ("baseline verify failed: " + $LASTEXITCODE) }
    $svc = Get-Service -Name 'UniwillService'
    if ($svc.Status -ne 'Stopped') {
        Stop-Service -Name 'UniwillService' -Force
        if (-not (Wait-ServiceState 'Stopped' 30)) { throw 'service did not stop' }
    }
    $staged = Join-Path (Split-Path $live) 'UniwillService.nucfix.exe'
    if (Test-Path $staged) { Remove-Item $staged -Force }
    & $patcher patch --in $live --to $staged --spec $spec | Out-Null
    if ($LASTEXITCODE -ne 0) { throw ("patch failed: " + $LASTEXITCODE) }
    [System.IO.File]::Replace($staged, $live, [NullString]::Value)
    $patched = $true
    Start-Service -Name 'UniwillService'
    if (-not (Wait-ServiceState 'Running' 30)) { throw 'service did not start after patch' }
    $servicePid = (Get-Process -Name 'UniwillService').Id
    $startTime = Get-Date
    Pass ('patched binary installed, service pid=' + $servicePid)

    Step 'start core on the real backend'
    $coreProc = Start-Process -FilePath $core -ArgumentList '--console' -RedirectStandardOutput $coreLog -WindowStyle Hidden -PassThru
    $coreSnap = Wait-CoreConnected 30
    if ($coreSnap -eq $null) { throw 'core did not connect to UniwillService' }
    Pass ('core connected pid=' + $coreSnap.servicePid)

    Step 'ui shows live metrics'
    if (Test-Path $dump1) { Remove-Item $dump1 -Force }
    $ui1 = Start-Process -FilePath $ui -ArgumentList ('--refresh-once --dump-state "' + $dump1 + '"') -PassThru
    $d1 = Wait-Dump $dump1 { param($d) $d.phase -eq 'watching' -and $d.connected -eq $true -and [int]$d.metrics -gt 0 -and -not [string]::IsNullOrEmpty([string]$d.firstMetricValue) -and -not [string]::IsNullOrEmpty([string]$d.lastReadUtc) -and [int]$d.refreshCount -ge 1 -and $d.lastRefreshOutcome -eq 'fresh' -and -not [string]::IsNullOrEmpty([string]$d.lastRefreshUtc) -and [string]::IsNullOrEmpty([string]$d.lastError) -and $d.errorSource -eq 'none' } 30
    if ($d1 -eq $null) {
        $d1Last = Read-Dump $dump1
        Fail ('ui did not show a healthy connected refresh sample within 30s: lastError=' + [string]$d1Last.lastError + ' errorSource=' + [string]$d1Last.errorSource + ' lastRefreshOutcome=' + [string]$d1Last.lastRefreshOutcome + ' lastRefreshUtc=' + [string]$d1Last.lastRefreshUtc)
    }
    else {
        Pass ('ui connected: metrics=' + $d1.metrics + ' first=' + $d1.firstMetricValue + ' read=' + $d1.lastReadUtc + ' refresh=' + $d1.refreshCount + ' pid=' + $d1.servicePid + ' snapshots=' + $d1.snapshots)
        if ($d1.level -eq 'Ok') { Pass 'ui status level is ok' } else { Fail ('ui level: ' + $d1.level) }
        if ([int]$d1.servicePid -eq $servicePid) { Pass 'ui shows the live service pid' } else { Fail ('ui pid ' + $d1.servicePid + ' != ' + $servicePid) }
        if ([string]::IsNullOrEmpty([string]$d1.lastError) -and $d1.errorSource -eq 'none') { Pass 'ui lastError is empty and errorSource is none' }
        else { Fail ('ui refresh health: lastError=' + [string]$d1.lastError + ' errorSource=' + [string]$d1.errorSource) }
        $snapBefore = [int]$d1.snapshots
        Start-Sleep -Seconds 3
        $d1b = Read-Dump $dump1
        if ($d1b -ne $null -and [int]$d1b.snapshots -gt $snapBefore) { Pass 'snapshots keep arriving' }
        else { Fail 'snapshots did not advance' }
    }
    if ($ui1 -ne $null -and -not $ui1.HasExited) { Pass 'ui process alive while streaming' } else { Fail 'ui process exited while streaming' }
    if ($d1 -ne $null -and (Capture-Ui $ui1.Id $shot)) { Pass ('screenshot saved: ' + $shot) } else { Fail 'screenshot failed' }

    Step 'second ui retries while the pipe is busy'
    if (Test-Path $dump2) { Remove-Item $dump2 -Force }
    $ui2 = Start-Process -FilePath $ui -ArgumentList ('--dump-state "' + $dump2 + '"') -PassThru
    $d2 = Wait-Dump $dump2 { param($d) $d.phase -eq 'busy' -and $d.level -eq 'Wait' } 15
    if ($d2 -eq $null) { Fail 'second ui did not report busy within 15s' } else { Pass 'second ui reports busy and keeps retrying' }
    if ($ui2 -ne $null -and -not $ui2.HasExited) { Pass 'second ui survived busy' } else { Fail 'second ui exited on busy' }

    Step 'killing the first ui lets the second take over'
    Stop-Proc $ui1
    $ui1 = $null
    Start-Sleep -Seconds 1
    if ($coreProc -ne $null -and -not $coreProc.HasExited) { Pass 'core survived the killed ui' } else { Fail 'core died with the ui' }
    $d2b = Wait-Dump $dump2 { param($d) $d.phase -eq 'watching' -and $d.connected -eq $true -and $d.level -eq 'Ok' } 30
    if ($d2b -eq $null) {
        Fail 'second ui did not take over within 30s'
    }
    else {
        Pass ('second ui took over: pid=' + $d2b.servicePid + ' snapshots=' + $d2b.snapshots)
        if ([int]$d2b.servicePid -eq $servicePid) { Pass 'service pid unchanged across ui failover' } else { Fail ('service pid ' + $d2b.servicePid + ' != ' + $servicePid) }
    }

    Step 'first screen: probe core with an unreachable backend'
    if (Test-Path $dump3) { Remove-Item $dump3 -Force }
    $probeCore = Start-Process -FilePath $core -ArgumentList ('--console --pipe ' + $probePipe + ' --address ws://127.0.0.1:59999 --no-service-start') -RedirectStandardOutput $probeLog -WindowStyle Hidden -PassThru
    Start-Sleep -Seconds 1
    $ui3 = Start-Process -FilePath $ui -ArgumentList ('--pipe ' + $probePipe + ' --refresh-once --dump-state "' + $dump3 + '"') -PassThru
    $d3 = Wait-Dump $dump3 { param($d) $d.phase -eq 'watching' -and $d.everConnected -eq $false -and $d.lastError -ne '' -and $d.level -eq 'Error' -and [int]$d.refreshCount -ge 1 -and $d.lastRefreshOutcome -eq 'stale' -and -not [string]::IsNullOrEmpty([string]$d.lastRefreshUtc) -and $d.errorSource -eq 'backend' -and [string]::IsNullOrEmpty([string]$d.lastReadUtc) } 20
    if ($d3 -eq $null) {
        Fail 'probe ui did not report a backend error with a stale outcome within 20s'
    }
    else {
        Pass ('probe ui reports service failure: ' + $d3.lastError + ' (errorSource=' + $d3.errorSource + ')')
        if ([int]$d3.metrics -eq 0) { Pass 'probe ui has no metrics' } else { Fail ('probe ui metrics=' + $d3.metrics) }
        $readBefore = [string]$d3.lastReadUtc
        Start-Sleep -Seconds 2
        $d3b = Read-Dump $dump3
        if ($d3b -ne $null -and $d3b.lastRefreshOutcome -eq 'stale' -and -not [string]::IsNullOrEmpty([string]$d3b.lastRefreshUtc)) { Pass 'stale outcome and timestamp survive watch frames' }
        else { Fail 'stale outcome or timestamp was cleared by watch frames' }
        if ($d3b -ne $null -and $d3b.errorSource -eq 'backend') { Pass 'backend error remains primary over the stale outcome' }
        else { Fail ('errorSource after watch frames is not backend: ' + [string]$d3b.errorSource) }
        if ($d3b -ne $null -and [string]$d3b.lastReadUtc -eq $readBefore) { Pass 'last read does not advance on watch frames' }
        else { Fail 'last read advanced without a device read' }
        if ($d3b -ne $null -and -not [string]::IsNullOrEmpty([string]$d3b.errorDetail)) { Pass ('error detail keeps the raw backend error: ' + $d3b.errorDetail) }
        else { Fail 'error detail is missing after a stale refresh' }
    }
    Stop-Proc $ui3
    $ui3 = $null
    Stop-Proc $probeCore
    $probeCore = $null

    Step 'ui close leaves the core serving'
    $closeStart = Get-Date
    $closed = $false
    if ($ui2 -ne $null) {
        try { $closeRequested = $ui2.CloseMainWindow() } catch { $closeRequested = $false }
        if ($closeRequested) { $closed = $ui2.WaitForExit(3000) }
        if (-not $closed) {
            Fail 'ui did not exit within 3s after window close'
            Stop-Proc $ui2
        }
        else {
            $closeMs = [int](((Get-Date) - $closeStart).TotalMilliseconds)
            Pass ('ui exited after window close in ' + $closeMs + ' ms')
        }
    }
    else {
        Fail 'second ui was not running for the close test'
    }
    $ui2 = $null
    $after = Wait-CoreConnected 10
    if ($after -ne $null) { Pass 'core still answers status after the ui closed' } else { Fail 'core did not answer status after the ui closed' }
    if ($after -ne $null -and [int]$after.servicePid -eq $servicePid) { Pass 'service pid unchanged after ui close' } else { Fail 'service pid changed after ui close' }

    Step 'restore original binary'
    Stop-Proc $coreProc
    $coreProc = $null
    & $patcher restore --manifest $manifest --stop-service --start-service | Out-Null
    if ($LASTEXITCODE -ne 0) { Fail ("restore failed: " + $LASTEXITCODE) } else { $patched = $false; Pass 'original binary restored' }

    & $patcher verify --manifest $manifest | Out-Null
    if ($LASTEXITCODE -ne 0) { Fail ("verify after restore: " + $LASTEXITCODE) } else { Pass 'baseline matches after restore' }

    Step 'service left intact'
    $svcProc = Get-Process -Name 'UniwillService' -ErrorAction SilentlyContinue
    if ($svcProc -eq $null) { Fail 'UniwillService not running at the end' } else { Pass ('UniwillService running pid=' + $svcProc.Id) }

    $crashCount = 0
    $coreRuntime = 0
    $otherRuntime = 0
    if ($startTime -ne $null) {
        $crashes = Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = '.NET Runtime'; ID = 1026; StartTime = $startTime } -ErrorAction SilentlyContinue
        if ($crashes -ne $null) {
            $crashCount = @($crashes | Where-Object { $_.Message -match 'UniwillService' }).Count
        }
        $allRuntime = Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = '.NET Runtime'; StartTime = $startTime } -ErrorAction SilentlyContinue
        if ($allRuntime -ne $null) {
            $coreRuntime = @($allRuntime | Where-Object { $_.Message -match 'NUCFix' }).Count
            $otherRuntime = @($allRuntime | Where-Object { $_.Message -notmatch 'UniwillService' -and $_.Message -notmatch 'NUCFix' }).Count
        }
    }
    if ($crashCount -eq 0) { Pass 'no new UniwillService crash events' } else { Fail ('.NET Runtime 1026 events for UniwillService: ' + $crashCount) }
    if ($coreRuntime -eq 0) { Pass 'no .NET Runtime events for NUCFix' } else { Fail ('.NET Runtime events mentioning NUCFix: ' + $coreRuntime) }
    if ($otherRuntime -gt 0) { Write-Host ('note: other .NET Runtime events in the window: ' + $otherRuntime) }
}
catch {
    Fail ("exception: " + $_.Exception.Message)
}
finally {
    Stop-Proc $ui1
    Stop-Proc $ui2
    Stop-Proc $ui3
    Stop-Proc $probeCore
    Stop-Proc $coreProc

    if (-not $patched) {
        $svcNow = Get-Service -Name 'UniwillService' -ErrorAction SilentlyContinue
        if ($svcNow -ne $null -and $svcNow.Status -ne 'Running') {
            try { Start-Service -Name 'UniwillService' } catch { }
        }
    }
    if ($patched) {
        Write-Host 'rollback  : restoring original binary'
        & $patcher restore --manifest $manifest --stop-service --start-service | Out-Null
        Write-Host ("rollback  : exit " + $LASTEXITCODE)
        if ($LASTEXITCODE -eq 0) { $patched = $false }
    }

    $staged = Join-Path 'C:\Windows\System32\UniwillService' 'UniwillService.nucfix.exe'
    if (Test-Path $staged) {
        try { Remove-Item -Path $staged -Force } catch { }
    }

    Write-Host "`n== summary"
    if ($failures.Count -eq 0) { Write-Host 'RESULT: PASS'; $exit = 0 }
    else { Write-Host ('RESULT: FAIL (' + $failures.Count + ')'); $failures | ForEach-Object { Write-Host ('  - ' + $_) }; $exit = 1 }
    Stop-Transcript | Out-Null
    exit $exit
}
