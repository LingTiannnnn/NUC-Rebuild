$ErrorActionPreference = 'Stop'

$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$staging = Join-Path $root 'staging'
$log = Join-Path $staging 'p2.log'
$core = Join-Path $root 'src\NUCFix.Core\bin\NUCFix.Core.exe'
$cli = Join-Path $root 'tools\core-cli\bin\CoreCli.exe'
$patcher = Join-Path $root 'src\NUCFix.Patcher\bin\NUCFix.Patcher.exe'
$manifest = Join-Path $root 'baseline\manifest.json'
$spec = Join-Path $root 'patches\uniwillservice-1.0.3.11.json'
$live = 'C:\Windows\System32\UniwillService\UniwillService.exe'
$pipe = 'NUCFix.Core.v1'
$statusPipe = 'NUCFix.Status.p2'
$coreLog = Join-Path $staging 'p2-core.log'
$failures = @()
$consoleCore = $null
$probeCore = $null
$pipeLogCore = $null
$serviceInstalled = $false
$patched = $false
$startTime = $null
$squatJob = $null
$silentJob = $null
$statusHolder = $null
$statusSquatJob = $null
$statusTakenCore = $null

Start-Transcript -Path $log -Force | Out-Null

function Step([string]$message) { Write-Host ("`n== " + $message) }
function Pass([string]$message) { Write-Host ("PASS: " + $message) }
function Fail([string]$message) { $script:failures += $message; Write-Host ("FAIL: " + $message) }

function Get-Status([string]$pipeName) {
    if ($pipeName) { $lines = & $cli status $pipeName } else { $lines = & $cli status }
    if ($lines.Count -lt 1) { return $null }
    return (($lines[0] | ConvertFrom-Json).snapshot)
}

function Wait-Connected([string]$pipe, [int]$seconds) {
    for ($i = 0; $i -lt $seconds; $i++) {
        Start-Sleep -Seconds 1
        try {
            $snap = Get-Status $pipe
            if ($snap -ne $null -and $snap.connected) { return $snap }
        } catch {
        }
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

function Stop-ConsoleCore($process) {
    if ($process -ne $null -and -not $process.HasExited) {
        try { Stop-Process -Id $process.Id -Force } catch { }
        Start-Sleep -Seconds 1
    }
}

try {
    $principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'elevation required' }
    Write-Host ("elevated : True")
    Write-Host ("core     : " + $core)
    Write-Host ("cli      : " + $cli)

    Step 'cleanup stale console cores'
    Get-Process -Name 'NUCFix.Core' -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Seconds 1

    Step 'core selftest'
    $selfOut = & $core --selftest
    if ($LASTEXITCODE -eq 0) { Pass 'queue, shutdown and snapshot selftest' }
    else {
        $selfOut | ForEach-Object { Write-Host ('  ' + $_) }
        Fail ('selftest exit ' + $LASTEXITCODE)
    }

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
    $startTime = Get-Date
    Pass ("patched binary installed, service pid=" + (Get-Process -Name 'UniwillService').Id)

    Step 'start console core'
    $consoleCore = Start-Process -FilePath $core -ArgumentList ('--console --status-pipe ' + $statusPipe + ' --tray-pipe ' + $statusPipe + '.watch') -RedirectStandardOutput $coreLog -WindowStyle Hidden -PassThru
    $snap = Wait-Connected $null 30
    if ($snap -eq $null) { throw 'core did not connect to UniwillService' }
    Pass ("core connected pid=" + $snap.servicePid + " profile=" + $snap.profile + " metrics=" + (($snap.metrics.PSObject.Properties | Measure-Object).Count))
    if ($snap.everConnected -eq $true) { Pass 'everConnected is true on a connected snapshot' }
    else { Fail 'everConnected is false on a connected snapshot' }

    Step 'no socket held by UI: metrics must keep flowing with zero clients'
    $before = $snap.notifications
    Start-Sleep -Seconds 6
    $snap = Get-Status $null
    if ($snap.notifications -gt $before) { Pass ("notifications " + $before + " -> " + $snap.notifications + " with no client") }
    else { Fail 'notifications did not advance without a client' }

    Step 'single client enforcement'
    $busy = (& $cli busy) -join "`n"
    if ($busy -match 'REJECTED \(ok\)') { Pass 'second client rejected while first is connected' }
    else { Fail 'second client was not rejected' }

    Step 'refresh re-reads the backend'
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $refreshOut = (& $cli refresh $pipe) -join ''
    $sw.Stop()
    if ($refreshOut -match '"ok":true' -and $sw.ElapsedMilliseconds -lt 5000) { Pass ('refresh answered in ' + $sw.ElapsedMilliseconds + 'ms') }
    else { Fail ('refresh: ' + $refreshOut) }

    Step 'cli seconds: invalid falls back, valid is honoured'
    $badWatch = (& $cli watch $pipe abc) -join "`n"
    if ($badWatch -match '"seconds":5' -and $badWatch -match 'snapshots=[1-9]' -and $badWatch -notmatch 'Exception') { Pass 'invalid watch seconds fall back to the default' }
    else { Fail ('watch with invalid seconds: ' + $badWatch) }

    $stallFiveOut = Join-Path $staging 'p2-stall-five.log'
    if (Test-Path $stallFiveOut) { Remove-Item $stallFiveOut -Force }
    $stallFiveProc = Start-Process -FilePath $cli -ArgumentList ('stall ' + $pipe + ' 5') -RedirectStandardOutput $stallFiveOut -WindowStyle Hidden -PassThru
    $stallFiveSeen = $false
    $stallFiveText = ''
    for ($i = 0; $i -lt 10; $i++) {
        Start-Sleep -Milliseconds 500
        if (Test-Path $stallFiveOut) {
            $stallFiveText = Get-Content $stallFiveOut -Raw
            if ($stallFiveText -match 'stalled 5s') { $stallFiveSeen = $true; break }
        }
    }
    if (-not $stallFiveProc.HasExited) { Stop-Process -Id $stallFiveProc.Id -Force -ErrorAction SilentlyContinue }
    $stallFiveProc.WaitForExit(10000) | Out-Null
    if ($stallFiveSeen) { Pass 'stall honoured the 5 second argument' }
    else { Fail ('stall did not report 5 seconds: ' + $stallFiveText) }

    $slotBack = $false
    for ($i = 0; $i -lt 10; $i++) {
        try {
            $slotSnap = Get-Status $null
            if ($slotSnap -ne $null) { $slotBack = $true; break }
        }
        catch {
        }
        Start-Sleep -Milliseconds 500
    }
    if ($slotBack) { Pass 'slot released after the interrupted stall client' }
    else { Fail 'slot stayed held after the interrupted stall client' }

    Step 'pipe session: bounded watch, cancel, killed client'
    $watchOut = (& $cli watch $pipe 6) -join "`n"
    if ($watchOut -match 'snapshots=([3-9]|[1-9]\d)') { Pass 'bounded watch streamed snapshots and ended' }
    else { Fail ('watch: ' + $watchOut) }

    $afterWatch = Get-Status $null
    if ($afterWatch -ne $null -and $afterWatch.connected) { Pass 'status served right after watch ended' }
    else { Fail 'status failed after watch ended' }

    $cancelOut = (& $cli watchcancel $pipe) -join "`n"
    if ($cancelOut -match 'status after cancel: ok') { Pass 'cancel mid-watch, same connection still answers' }
    else { Fail ('watchcancel: ' + $cancelOut) }

    $watchProc = Start-Process -FilePath $cli -ArgumentList ('watch ' + $pipe + ' 0') -RedirectStandardOutput (Join-Path $staging 'p2-watch.log') -WindowStyle Hidden -PassThru
    Start-Sleep -Seconds 3
    Stop-Process -Id $watchProc.Id -Force
    Start-Sleep -Seconds 2
    $aliveAfterKill = $null
    for ($i = 0; $i -lt 5; $i++) {
        try { $aliveAfterKill = Get-Status $null } catch { $aliveAfterKill = $null }
        if ($aliveAfterKill -ne $null) { break }
        Start-Sleep -Seconds 1
    }
    if ($aliveAfterKill -ne $null -and $aliveAfterKill.connected) { Pass 'core survived a killed watch client' }
    else { Fail 'core did not answer after a killed watch client' }

    Step 'status pipe: read-only side channel'
    $statusOut = (& $cli status $statusPipe) -join "`n"
    if ($statusOut -match '"ok":true' -and $statusOut -match '"profile"') { Pass 'status pipe serves the cached snapshot' }
    else { Fail ('status pipe status: ' + $statusOut) }

    $statusPing = (& $cli ping $statusPipe) -join "`n"
    if ($statusPing -match '"pong":true') { Pass 'status pipe answers ping' }
    else { Fail ('status pipe ping: ' + $statusPing) }

    $statusRefresh = (& $cli refresh $statusPipe) -join "`n"
    $statusRefreshCode = $LASTEXITCODE
    if ($statusRefreshCode -ne 0 -and $statusRefresh -match 'unsupported op: refresh') { Pass 'status pipe refuses refresh' }
    else { Fail ('status pipe refresh: ' + $statusRefresh) }

    $statusSet = (& $cli set profile Balanced $statusPipe) -join "`n"
    $statusSetCode = $LASTEXITCODE
    if ($statusSetCode -ne 0 -and $statusSet -match 'unsupported op: set') { Pass 'status pipe refuses writes' }
    else { Fail ('status pipe set: ' + $statusSet) }

    $mainAfterStatus = (& $cli status $pipe) -join "`n"
    if ($mainAfterStatus -match '"ok":true') { Pass 'main pipe unaffected by the status channel' }
    else { Fail 'main pipe stopped answering after status probes' }

    $statusLogText = ''
    for ($i = 0; $i -lt 10; $i++) {
        if (Test-Path $coreLog) {
            $statusLogText = Get-Content $coreLog -Raw
            if ($statusLogText -match ('statusPipe=' + [regex]::Escape($statusPipe))) { break }
        }
        Start-Sleep -Milliseconds 300
    }
    if ($statusLogText -match ('statusPipe=' + [regex]::Escape($statusPipe))) { Pass 'core log names the status pipe' }
    else { Fail 'core log did not name the status pipe' }

    $statusReady = Join-Path $staging 'p2-status-holder.ready'
    if (Test-Path $statusReady) { Remove-Item $statusReady -Force }
    $statusHolder = Start-Job -ScriptBlock {
        param($n, $ready)
        $client = New-Object System.IO.Pipes.NamedPipeClientStream('.', $n, 'InOut')
        $client.Connect(5000)
        $line = "{`"op`":`"ping`",`"id`":1}`n"
        $bytes = [Text.Encoding]::UTF8.GetBytes($line)
        $client.Write($bytes, 0, $bytes.Length)
        Set-Content -Path $ready -Value 'ready' -Force
        Start-Sleep -Seconds 8
        $client.Dispose()
    } -ArgumentList $statusPipe, $statusReady
    $statusHeld = $false
    for ($i = 0; $i -lt 20; $i++) {
        if (Test-Path $statusReady) { $statusHeld = $true; break }
        Start-Sleep -Milliseconds 500
    }
    if (-not $statusHeld) {
        Fail 'status holder did not connect within 10s'
    }
    else {
        $secondStatus = (& $cli status $statusPipe) -join "`n"
        if ($LASTEXITCODE -ne 0) { Pass 'status pipe admits one client at a time' }
        else { Fail ('second status client was served: ' + $secondStatus) }
    }
    Stop-Job $statusHolder -ErrorAction SilentlyContinue
    Remove-Job $statusHolder -Force -ErrorAction SilentlyContinue
    if (Test-Path $statusReady) { try { Remove-Item $statusReady -Force } catch { } }

    Step 'status pipe name taken is not fatal'
    $statusSquat = $statusPipe + '.squat'
    $statusSquatJob = Start-Job -ScriptBlock {
        param($n)
        $p = New-Object System.IO.Pipes.NamedPipeServerStream($n, 'InOut', 1, 'Byte', 'None')
        Start-Sleep -Seconds 20
        $p.Dispose()
    } -ArgumentList $statusSquat
    Start-Sleep -Seconds 1
    $statusTakenOut = Join-Path $staging 'p2-status-taken.out'
    if (Test-Path $statusTakenOut) { Remove-Item $statusTakenOut -Force }
    $statusTakenCore = Start-Process -FilePath $core -ArgumentList ('--console --pipe ' + $statusSquat + '.main --status-pipe ' + $statusSquat + ' --tray-pipe ' + $statusSquat + '.watch --address ws://127.0.0.1:59999 --no-service-start --exit-after-ms 5000') -RedirectStandardOutput $statusTakenOut -WindowStyle Hidden -PassThru
    Start-Sleep -Seconds 2
    $statusMain = (& $cli status ($statusSquat + '.main')) -join "`n"
    if ($statusMain -match '"ok":true') { Pass 'core still starts when only the status pipe name is taken' }
    else { Fail ('core without a status pipe did not answer: ' + $statusMain) }
    $statusTakenText = ''
    if (Test-Path $statusTakenOut) { $statusTakenText = Get-Content $statusTakenOut -Raw }
    if ($statusTakenText -match 'status pipe unavailable') { Pass 'status pipe collision is only logged' }
    else { Fail ('status pipe collision was not logged: ' + $statusTakenText) }
    $statusTakenCore.WaitForExit(15000) | Out-Null
    if (-not $statusTakenCore.HasExited) { Stop-Process -Id $statusTakenCore.Id -Force -ErrorAction SilentlyContinue }
    Stop-Job $statusSquatJob -ErrorAction SilentlyContinue
    Remove-Job $statusSquatJob -Force -ErrorAction SilentlyContinue

    Step 'stalled client: a wedged writer must not keep the slot'
    $stallOut = Join-Path $staging 'p2-stall.log'
    $stallProc = Start-Process -FilePath $cli -ArgumentList ('stall ' + $pipe + ' 25') -RedirectStandardOutput $stallOut -WindowStyle Hidden -PassThru
    $stallExited = $stallProc.WaitForExit(90000)
    if (-not $stallExited) {
        Stop-Process -Id $stallProc.Id -Force
        Fail 'stall client did not finish within 90s'
    }
    else {
        $stallText = Get-Content $stallOut -Raw
        if ($stallText -match 'eof=True' -or $stallText -match 'connection closed by core') { Pass 'stalled client saw the session closed by the core' }
        else { Fail ('stalled client did not report a closed session: ' + $stallText) }
    }

    $freed = $null
    for ($i = 0; $i -lt 6; $i++) {
        try { $freed = Get-Status $null } catch { $freed = $null }
        if ($freed -ne $null) { break }
        Start-Sleep -Seconds 1
    }
    if ($freed -ne $null) { Pass 'single client slot released after the stalled session' }
    else { Fail 'slot still held after the stalled session' }

    $stallLog = ''
    if (Test-Path $coreLog) { $stallLog = Get-Content $coreLog -Raw }
    if ($stallLog -match 'wedged in a write') { Pass 'wedged writer path exercised' }
    else { Fail 'watch writer never wedged: the stall test did not cover the path' }

    if ($consoleCore -ne $null -and -not $consoleCore.HasExited) { Pass 'core survived the stalled session' }
    else { Fail 'console core process died during the stalled session' }

    Step 'stalled client that never cancels must not keep the slot'
    $holdOut = Join-Path $staging 'p2-stall-hold.log'
    if (Test-Path $holdOut) { Remove-Item $holdOut -Force }
    $holdProc = Start-Process -FilePath $cli -ArgumentList ('stall ' + $pipe + ' 30') -RedirectStandardOutput $holdOut -WindowStyle Hidden -PassThru
    $holdSeen = $false
    for ($i = 0; $i -lt 20; $i++) {
        Start-Sleep -Milliseconds 500
        if ((Test-Path $holdOut) -and ((Get-Content $holdOut -Raw) -match 'stalled 30s')) { $holdSeen = $true; break }
    }
    if (-not $holdSeen) {
        Fail 'hold client did not subscribe within 10s'
    }
    else {
        $holdSw = [Diagnostics.Stopwatch]::StartNew()
        $holdFreed = $false
        while ($holdSw.Elapsed.TotalSeconds -lt 20) {
            Start-Sleep -Milliseconds 500
            try { if ((Get-Status $null) -ne $null) { $holdFreed = $true; break } } catch { }
        }
        $holdMs = [int]$holdSw.Elapsed.TotalMilliseconds
        if ($holdFreed -and -not $holdProc.HasExited) {
            Pass ('slot released in ' + $holdMs + 'ms while the stalled client stayed connected and silent')
        }
        else {
            Fail ('slot not released with a live stalled client: freed=' + $holdFreed + ' exited=' + $holdProc.HasExited)
        }
    }
    if (-not $holdProc.HasExited) { Stop-Process -Id $holdProc.Id -Force -ErrorAction SilentlyContinue }
    $holdProc.WaitForExit(10000) | Out-Null

    Step 'client that connects and never sends a request must not keep the slot'
    $silentReady = Join-Path $staging 'p2-silent.ready'
    if (Test-Path $silentReady) { Remove-Item $silentReady -Force }
    $silentJob = Start-Job -ScriptBlock {
        param($n, $ready)
        $client = New-Object System.IO.Pipes.NamedPipeClientStream('.', $n, 'InOut')
        $client.Connect(5000)
        Set-Content -Path $ready -Value 'ready' -Force
        Start-Sleep -Seconds 30
        $client.Dispose()
    } -ArgumentList $pipe, $silentReady
    $silentSeen = $false
    for ($i = 0; $i -lt 20; $i++) {
        if (Test-Path $silentReady) { $silentSeen = $true; break }
        Start-Sleep -Milliseconds 500
    }
    if (-not $silentSeen) {
        Fail 'silent client did not connect within 10s'
    }
    else {
        $silentSw = [Diagnostics.Stopwatch]::StartNew()
        $silentFreed = $false
        while ($silentSw.Elapsed.TotalSeconds -lt 20) {
            Start-Sleep -Milliseconds 500
            try { if ((Get-Status $null) -ne $null) { $silentFreed = $true; break } } catch { }
        }
        $silentMs = [int]$silentSw.Elapsed.TotalMilliseconds
        if ($silentFreed -and $silentMs -ge 8000) {
            Pass ('silent client ended by the handshake budget in ' + $silentMs + 'ms')
        }
        else {
            Fail ('silent client did not release the slot on the handshake budget: freed=' + $silentFreed + ' ms=' + $silentMs)
        }
    }
    Stop-Job $silentJob -ErrorAction SilentlyContinue
    Remove-Job $silentJob -Force -ErrorAction SilentlyContinue
    $silentJob = $null

    Step 'second core on the same pipe is refused'
    $second = Start-Process -FilePath $core -ArgumentList '--console' -WindowStyle Hidden -PassThru
    if (-not $second.WaitForExit(15000)) {
        Stop-Process -Id $second.Id -Force -ErrorAction SilentlyContinue
        Fail 'second core did not exit within 15s: it started instead of refusing'
    }
    elseif ($second.ExitCode -eq 4) { Pass 'second core exits 4' } else { Fail ('second core exit ' + $second.ExitCode) }

    Step 'foreign process holding the pipe name blocks startup'
    $squatPipe = 'NUCFix.Squat.v1'
    $squatJob = Start-Job -ScriptBlock {
        param($n)
        $p = New-Object System.IO.Pipes.NamedPipeServerStream($n, 'InOut', 1, 'Byte', 'None')
        Start-Sleep -Seconds 25
        $p.Dispose()
    } -ArgumentList $squatPipe
    Start-Sleep -Seconds 2
    $denied = Start-Process -FilePath $core -ArgumentList ('--console --pipe ' + $squatPipe + ' --address ws://127.0.0.1:59999 --no-service-start') -WindowStyle Hidden -PassThru -Wait
    if ($denied.ExitCode -eq 5) { Pass 'core exits 5 when the pipe name is taken' } else { Fail ('squat exit ' + $denied.ExitCode) }
    Stop-Job $squatJob -ErrorAction SilentlyContinue
    Remove-Job $squatJob -Force -ErrorAction SilentlyContinue

    Step 'pipe name held with every instance busy is refused at startup'
    $squatFullPipe = 'NUCFix.SquatFull.v1'
    $squatFullOut = Join-Path $staging 'p2-squat-full.out'
    $squatFullReady = Join-Path $staging 'p2-squat-full.ready'
    if ($squatJob -ne $null) {
        Stop-Job $squatJob -ErrorAction SilentlyContinue
        Remove-Job $squatJob -Force -ErrorAction SilentlyContinue
        $squatJob = $null
    }
    if (Test-Path $squatFullReady) { Remove-Item $squatFullReady -Force }
    $squatJob = Start-Job -ScriptBlock {
        param($n, $ready)
        $server = New-Object System.IO.Pipes.NamedPipeServerStream($n, 'InOut', 1, 'Byte', 'None')
        $accepted = $server.WaitForConnectionAsync()
        $client = New-Object System.IO.Pipes.NamedPipeClientStream('.', $n, 'InOut')
        $client.Connect(5000)
        $accepted.Wait(5000) | Out-Null
        Set-Content -Path $ready -Value 'ready' -Force
        Start-Sleep -Seconds 40
        $client.Dispose()
        $server.Dispose()
    } -ArgumentList $squatFullPipe, $squatFullReady
    $squatFullReadySeen = $false
    for ($i = 0; $i -lt 20; $i++) {
        if (Test-Path $squatFullReady) { $squatFullReadySeen = $true; break }
        Start-Sleep -Milliseconds 500
    }
    if (-not $squatFullReadySeen) {
        Fail 'squat-full holder did not report ready within 10s'
    }
    else {
        $squatFullProc = Start-Process -FilePath $core -ArgumentList ('--console --pipe ' + $squatFullPipe + ' --address ws://127.0.0.1:59999 --no-service-start') -RedirectStandardOutput $squatFullOut -WindowStyle Hidden -PassThru
        if (-not $squatFullProc.WaitForExit(15000)) {
            Stop-Process -Id $squatFullProc.Id -Force -ErrorAction SilentlyContinue
            Fail 'squat-full core did not exit within 15s'
        }
        else {
            $squatFullText = ''
            if (Test-Path $squatFullOut) { $squatFullText = Get-Content $squatFullOut -Raw }
            if ($squatFullText -eq $null) { $squatFullText = '' }
            if ($squatFullProc.ExitCode -eq 5 -or $squatFullText -match 'code=5') { Pass 'squat-full core refuses to start with code=5' }
            else { Fail ('squat-full exit ' + $squatFullProc.ExitCode + ', stdout: ' + $squatFullText) }
            if ($squatFullText -notmatch [regex]::Escape('core started pipe=' + $squatFullPipe)) { Pass 'squat-full core never announced the pipe' }
            else { Fail ('squat-full core started anyway: ' + $squatFullText) }
            $acceptCount = ([regex]::Matches($squatFullText, 'pipe accept')).Count
            if ($acceptCount -eq 0) { Pass 'squat-full precheck failed before the accept loop' }
            else { Fail ('squat-full logged pipe accept ' + $acceptCount + ' times') }
        }
    }
    if ($squatJob -ne $null) {
        Stop-Job $squatJob -ErrorAction SilentlyContinue
        Remove-Job $squatJob -Force -ErrorAction SilentlyContinue
        $squatJob = $null
    }
    if (Test-Path $squatFullReady) { try { Remove-Item $squatFullReady -Force } catch { } }
    if (Test-Path $squatFullOut) { try { Remove-Item $squatFullOut -Force } catch { } }

    Step 'pipe named log does not collide with the log mutex'
    $pipeLogOut = Join-Path $staging 'p2-pipe-log.out'
    $pipeLogCore = Start-Process -FilePath $core -ArgumentList '--console --pipe log --address ws://127.0.0.1:59999 --no-service-start' -RedirectStandardOutput $pipeLogOut -WindowStyle Hidden -PassThru
    Start-Sleep -Seconds 2
    if ($pipeLogCore.HasExited) {
        $pipeLogExit = $pipeLogCore.ExitCode
        if ($pipeLogExit -eq $null -and (Test-Path $pipeLogOut)) {
            $pipeLogEarly = Get-Content $pipeLogOut -Raw
            if ($pipeLogEarly -match 'code=(\d+)') { $pipeLogExit = $Matches[1] }
        }
        Fail ('pipe log core exited early: ' + $pipeLogExit)
    }
    else {
        $pipeLogOk = $false
        $pipeLogDeadline = (Get-Date).AddSeconds(5)
        while ((Get-Date) -lt $pipeLogDeadline) {
            $pipeLogStatus = (& $cli status log) -join "`n"
            if ($pipeLogStatus -match '"ok":true') { $pipeLogOk = $true; break }
            Start-Sleep -Milliseconds 500
        }
        if ($pipeLogOk) { Pass 'pipe named log answers status' }
        else { Fail 'pipe named log did not answer status within 5s' }
    }
    if (-not $pipeLogCore.HasExited) {
        try { Stop-Process -Id $pipeLogCore.Id -Force } catch { }
    }
    $pipeLogCore.WaitForExit(10000) | Out-Null
    $pipeLogText = ''
    if (Test-Path $pipeLogOut) { $pipeLogText = Get-Content $pipeLogOut -Raw }
    if ($pipeLogText -eq $null) { $pipeLogText = '' }
    if ($pipeLogText -match 'core started pipe=log') { Pass 'pipe named log startup was logged' }
    else { Fail ('pipe log startup missing from stdout: ' + $pipeLogText) }
    if ($pipeLogText -match 'holds pipe log') { Fail 'pipe named log collided with the log mutex' }
    else { Pass 'pipe named log did not collide with the log mutex' }
    $pipeLogCore = $null

    Step 'clean stop: core brings the backend back'
    $beforeRestart = Get-Status $null
    $pidBeforeRestart = $beforeRestart.servicePid
    Stop-Service -Name 'UniwillService' -Force
    if (-not (Wait-ServiceState 'Stopped' 30)) { throw 'service did not stop for the restart test' }
    $restarted = $null
    for ($i = 0; $i -lt 60; $i++) {
        Start-Sleep -Seconds 1
        try {
            $s = Get-Status $null
            if ($s.connected -and $s.servicePid -ne 0 -and $s.servicePid -ne $pidBeforeRestart) { $restarted = $s; break }
        } catch {
        }
    }
    if ($restarted -eq $null) { Fail 'core did not restart UniwillService within 60s' }
    else { Pass ('core restarted the service, pid ' + $pidBeforeRestart + ' -> ' + $restarted.servicePid) }
    $coreLogText = ''
    if (Test-Path $coreLog) { $coreLogText = Get-Content $coreLog -Raw }
    if ($coreLogText -match 'requested UniwillService start') { Pass 'core logged the service start request' }
    else { Fail 'no service start request in the core log' }

    Step 'backend crash: kill UniwillService and wait for convergence'
    $fresh = Get-Status $null
    $pidBefore = $fresh.servicePid
    $target = Get-Process -Id $pidBefore -ErrorAction SilentlyContinue
    if ($target -eq $null -or $target.ProcessName -ne 'UniwillService') { throw ('stale service pid ' + $pidBefore) }
    & taskkill.exe /F /PID $pidBefore | Out-Null
    $recovered = $null
    for ($i = 0; $i -lt 90; $i++) {
        Start-Sleep -Seconds 1
        try {
            $s = Get-Status $null
            if ($s.connected -and $s.servicePid -ne 0 -and $s.servicePid -ne $pidBefore -and $s.reconnectCount -ge 1) {
                $recovered = $s
                break
            }
        } catch {
        }
    }
    if ($recovered -eq $null) { Fail 'core did not reconnect within 90s' }
    else { Pass ("reconnected pid " + $pidBefore + " -> " + $recovered.servicePid + " reconnectCount=" + $recovered.reconnectCount) }

    if ($recovered -ne $null) {
        $before = $recovered.notifications
        Start-Sleep -Seconds 5
        $s = Get-Status $null
        if ($s.notifications -gt $before) { Pass ("subscription restored, notifications " + $before + " -> " + $s.notifications) }
        else { Fail 'notifications did not resume after reconnect' }
    }

    Step 'unreachable backend: core must stay up and report the error'
    $probeCore = Start-Process -FilePath $core -ArgumentList '--console --pipe NUCFix.Probe.v1 --address ws://127.0.0.1:59999 --no-service-start' -RedirectStandardOutput (Join-Path $staging 'p2-probe.log') -WindowStyle Hidden -PassThru
    $probe = $null
    for ($i = 0; $i -lt 15; $i++) {
        Start-Sleep -Seconds 1
        try {
            $probe = Get-Status 'NUCFix.Probe.v1'
            if ($probe -ne $null -and $probe.lastError -ne '') { break }
        } catch {
        }
    }
    if ($probe -ne $null -and -not $probe.connected -and $probe.everConnected -eq $false -and $probe.lastError -ne '') { Pass ("unreachable backend reported: " + $probe.lastError) }
    else { Fail 'unreachable backend not reported correctly' }
    Stop-ConsoleCore $probeCore
    $probeCore = $null

    Step 'service mode: register, start, query, stop, delete'
    Stop-ConsoleCore $consoleCore
    $consoleCore = $null
    New-Service -Name 'NUCFixCore' -BinaryPathName ('"' + $core + '"') -DisplayName 'NUCFix Core' -StartupType Manual | Out-Null
    if (-not $?) { throw 'sc create failed' }
    $serviceInstalled = $true
    $imgPath = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Services\NUCFixCore').ImagePath
    if ($imgPath.StartsWith('"')) { Pass ('ImagePath quoted: ' + $imgPath) } else { Fail ('ImagePath unquoted: ' + $imgPath) }
    & sc.exe start NUCFixCore | Out-Null
    if ($LASTEXITCODE -ne 0) { Fail ('sc start NUCFixCore failed: ' + $LASTEXITCODE) }
    $serviceSnap = Wait-Connected $null 30
    if ($serviceSnap -eq $null) { Fail 'service-mode core did not connect' }
    else { Pass ("service-mode core connected pid=" + $serviceSnap.servicePid) }
    & sc.exe stop NUCFixCore | Out-Null
    $stopWatch = [Diagnostics.Stopwatch]::StartNew()
    $stoppedClean = $false
    for ($i = 0; $i -lt 60; $i++) {
        Start-Sleep -Milliseconds 250
        $svcNow = Get-Service -Name 'NUCFixCore' -ErrorAction SilentlyContinue
        if ($svcNow -eq $null -or $svcNow.Status.ToString() -eq 'Stopped') { $stoppedClean = $true; break }
    }
    $stopWatch.Stop()
    if ($stoppedClean -and $stopWatch.Elapsed.TotalSeconds -lt 10) { Pass ('service stopped in ' + [int]$stopWatch.Elapsed.TotalSeconds + 's') }
    else { Fail ('service stop took ' + [int]$stopWatch.Elapsed.TotalSeconds + 's, stopped=' + $stoppedClean) }
    & sc.exe delete NUCFixCore | Out-Null
    if ($LASTEXITCODE -ne 0) { Fail 'sc delete failed' } else { $serviceInstalled = $false; Pass 'service removed' }

    Step 'restore original binary'
    & $patcher restore --manifest $manifest --stop-service --start-service | Out-Null
    if ($LASTEXITCODE -ne 0) { Fail ("restore failed: " + $LASTEXITCODE) }
    else { $patched = $false; Pass 'original binary restored' }

    & $patcher verify --manifest $manifest | Out-Null
    if ($LASTEXITCODE -ne 0) { Fail ("verify after restore: " + $LASTEXITCODE) }
    else { Pass 'baseline matches after restore' }

    Step 'service left intact'
    $svc = Get-Process -Name 'UniwillService' -ErrorAction SilentlyContinue
    if ($svc -eq $null) { Fail 'UniwillService not running at the end' } else { Pass ("UniwillService running pid=" + $svc.Id) }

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
            $otherRuntime = @($allRuntime).Count - $crashCount - $coreRuntime
        }
    }
    if ($crashCount -eq 0) { Pass 'no new UniwillService crash events' }
    else { Fail ('.NET Runtime 1026 events for UniwillService: ' + $crashCount) }
    if ($coreRuntime -eq 0) { Pass 'no .NET Runtime events for NUCFix' }
    else { Fail ('.NET Runtime events mentioning NUCFix: ' + $coreRuntime) }
    if ($otherRuntime -gt 0) { Write-Host ('note: other .NET Runtime events in the window: ' + $otherRuntime) }
}
catch {
    Fail ("exception: " + $_.Exception.Message)
}
finally {
    Stop-ConsoleCore $consoleCore
    Stop-ConsoleCore $probeCore
    Stop-ConsoleCore $pipeLogCore
    if ($squatJob -ne $null) {
        Stop-Job $squatJob -ErrorAction SilentlyContinue
        Remove-Job $squatJob -Force -ErrorAction SilentlyContinue
        $squatJob = $null
    }
    if ($silentJob -ne $null) {
        Stop-Job $silentJob -ErrorAction SilentlyContinue
        Remove-Job $silentJob -Force -ErrorAction SilentlyContinue
        $silentJob = $null
    }
    if ($statusHolder -ne $null) {
        Stop-Job $statusHolder -ErrorAction SilentlyContinue
        Remove-Job $statusHolder -Force -ErrorAction SilentlyContinue
        $statusHolder = $null
    }
    if ($statusSquatJob -ne $null) {
        Stop-Job $statusSquatJob -ErrorAction SilentlyContinue
        Remove-Job $statusSquatJob -Force -ErrorAction SilentlyContinue
        $statusSquatJob = $null
    }
    Stop-ConsoleCore $statusTakenCore
    $statusTakenCore = $null
    if ($serviceInstalled) {
        & sc.exe stop NUCFixCore | Out-Null
        Start-Sleep -Seconds 1
        & sc.exe delete NUCFixCore | Out-Null
    }
    Get-Process -Name 'NUCFix.Core' -ErrorAction SilentlyContinue | Stop-Process -Force

    if ($patched) {
        Write-Host 'rollback  : restoring original binary'
        & $patcher restore --manifest $manifest --stop-service --start-service | Out-Null
        Write-Host ("rollback  : exit " + $LASTEXITCODE)
        if ($LASTEXITCODE -eq 0) { $patched = $false }
    }

    $staged = Join-Path 'C:\Windows\System32\UniwillService' 'UniwillService.nucfix.exe'
    if (Test-Path $staged) {
        try { Remove-Item $staged -Force } catch { }
    }

    Write-Host "`n== summary"
    if ($failures.Count -eq 0) { Write-Host 'RESULT: PASS'; $exit = 0 }
    else { Write-Host ('RESULT: FAIL (' + $failures.Count + ')'); $failures | ForEach-Object { Write-Host ('  - ' + $_) }; $exit = 1 }
    Stop-Transcript | Out-Null
    exit $exit
}
