$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)

$root     = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$patcher  = Join-Path $root 'src\NUCFix.Patcher\bin\NUCFix.Patcher.exe'
$client   = Join-Path $root 'tools\repro\ReproClient.exe'
$manifest = Join-Path $root 'baseline\manifest.json'
$spec     = Join-Path $root 'patches\uniwillservice-1.0.3.11.json'
$live     = 'C:\Windows\System32\UniwillService\UniwillService.exe'
$driverStore = 'C:\Windows\System32\DriverStore\FileRepository\uniwillservice.inf_amd64_98f8981abf71cc43\UniwillService.exe'
$log      = Join-Path $root 'staging\e2e.log'

Start-Transcript -Path $log -Force | Out-Null

$patched  = $false
$restoreOk = $false
$gateExit = 0

function Section([string]$text) {
    Write-Host ""
    Write-Host ("=== " + $text + " ===")
}

function Wait-Service([string]$state, [int]$seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        $svc = Get-Service -Name 'UniwillService' -ErrorAction SilentlyContinue
        if ($null -ne $svc -and $svc.Status.ToString() -eq $state) { return $true }
        Start-Sleep -Milliseconds 300
    }
    return $false
}

function Get-ServicePid() {
    $p = Get-Process -Name 'UniwillService' -ErrorAction SilentlyContinue
    if ($null -eq $p) { return 0 }
    return $p.Id
}

try {
    $admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    Write-Host ("elevated  : " + $admin)
    if (-not $admin) { throw 'not elevated' }

    $startTime = Get-Date
    $crashesBefore = @(Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = '.NET Runtime'; StartTime = $startTime.AddHours(-1) } -ErrorAction SilentlyContinue).Count
    Write-Host ("crash log : .NET Runtime events in last hour = " + $crashesBefore)

    Section '1 baseline verify'
    & $patcher verify --manifest $manifest
    if ($LASTEXITCODE -ne 0) { throw ("baseline verify failed: " + $LASTEXITCODE) }

    Section '2 baseline read probe'
    & $client read
    if ($LASTEXITCODE -ne 0) { throw 'baseline read probe failed' }

    Section '3 stop service'
    $svc = Get-Service -Name 'UniwillService'
    if ($svc.Status -ne 'Stopped') {
        Stop-Service -Name 'UniwillService' -Force
        if (-not (Wait-Service 'Stopped' 30)) { throw 'service did not stop' }
    }
    Write-Host 'service   : stopped'
    Start-Sleep -Milliseconds 500

    Section '4 install patch'
    $before = (Get-FileHash -Path $live -Algorithm SHA256).Hash.ToLower()
    $driverBefore = (Get-FileHash -Path $driverStore -Algorithm SHA256).Hash.ToLower()
    $specHash = ([string](Get-Content $spec -Raw | ConvertFrom-Json).OriginalSha256).ToLower()
    $staged = Join-Path (Split-Path $live) 'UniwillService.nucfix.exe'
    $bak = $live + '.bak'
    if (Test-Path $staged) { Remove-Item $staged -Force }
    if (Test-Path $bak) {
        $bakHash = (Get-FileHash -Path $bak -Algorithm SHA256).Hash.ToLower()
        if ($bakHash -ne $specHash) { throw ('existing .bak is not the original: ' + $bakHash) }
    }

    & $patcher patch --in $live --to $staged --spec $spec
    if ($LASTEXITCODE -ne 0) { throw ("patch failed: " + $LASTEXITCODE) }

    # placement replaces the directory entry and keeps the pre-patch bytes in <live>.bak
    $patched = $true
    & $patcher place --in $staged --to $live --spec $spec
    if ($LASTEXITCODE -ne 0) { throw ("place failed: " + $LASTEXITCODE) }

    if (-not (Test-Path $bak)) { throw 'managed .bak was not created' }
    $bakHash = (Get-FileHash -Path $bak -Algorithm SHA256).Hash.ToLower()
    if ($bakHash -ne $specHash) { throw ('managed .bak hash mismatch: ' + $bakHash) }
    $driverAfter = (Get-FileHash -Path $driverStore -Algorithm SHA256).Hash.ToLower()
    if ($driverAfter -ne $driverBefore) { throw 'driver store copy changed during placement' }
    Write-Host ('bak       : ' + $bak + ' ' + $bakHash)
    Write-Host ('driver    : ' + $driverAfter + ' (unchanged)')
    Write-Host ('links live: ' + ((fsutil hardlink list $live) -join '; '))
    Write-Host ('links bak : ' + ((fsutil hardlink list $bak) -join '; '))

    $after = (Get-FileHash -Path $live -Algorithm SHA256).Hash.ToLower()
    Write-Host ("hash before: " + $before)
    Write-Host ("hash after : " + $after)
    if ($before -eq $after) { throw 'binary did not change' }

    Section '5 start service'
    Start-Service -Name 'UniwillService'
    if (-not (Wait-Service 'Running' 30)) { throw 'service did not start' }
    $pidBefore = Get-ServicePid
    Write-Host ("service   : running pid=" + $pidBefore)

    Section '6 patched read probe'
    & $client read
    if ($LASTEXITCODE -ne 0) { throw 'read probe failed on patched service' }

    Section '7 subscribe stress'
    for ($i = 1; $i -le 8; $i++) {
        $out = @(& $client kill 'ws://localhost:58594/UniwillService' 1200 2>&1)
        $code = $LASTEXITCODE
        $text = ($out -join "`n")
        foreach ($line in $out) { Write-Host ('  ' + [string]$line) }

        # kill mode terminates itself, so its exit code is not a success signal; the
        # evidence is the subscription and notification lines this round printed.
        if ($code -eq 2) { throw ("cycle " + $i + ": client could not subscribe: " + $text) }
        if ($text -notmatch 'sysmon subscribe\s*:\s*True') {
            throw ("cycle " + $i + ": subscription was not accepted: " + $text)
        }
        if ($text -notmatch 'notifications held\s*:\s*\d+') {
            throw ("cycle " + $i + ": no notification count was reported: " + $text)
        }
        if ($text -notmatch 'self kill at') {
            throw ("cycle " + $i + ": the client never reached its self kill: " + $text)
        }

        Start-Sleep -Milliseconds 700
        $state = (Get-Service -Name 'UniwillService').Status
        Write-Host ("cycle " + $i + "  : service=" + $state)
        if ($state -ne 'Running') { throw ("service died during cycle " + $i) }
    }

    Section '8 post stress state'
    $pidAfter = Get-ServicePid
    Write-Host ("pid before: " + $pidBefore)
    Write-Host ("pid after : " + $pidAfter)
    if ($pidAfter -ne $pidBefore) { throw 'service process changed during stress' }

    $crashesAfter = @(Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = '.NET Runtime'; StartTime = $startTime } -ErrorAction SilentlyContinue).Count
    Write-Host ("new .NET Runtime crash events: " + $crashesAfter)
    if ($crashesAfter -gt 0) { throw 'new crash entries found' }

    Section '9 verify drift'
    $verifyText = @(& $patcher verify --manifest $manifest 2>&1)
    $verifyText | ForEach-Object { Write-Host $_ }
    if ($LASTEXITCODE -ne 1) { throw ("expected drift (exit 1), got " + $LASTEXITCODE) }
    if (($verifyText -join "`n") -match 'extra\s*:\s*\[system32\].*UniwillService\.exe\.bak') {
        throw 'managed .bak is reported as extra'
    }

    Section '10 restore'
    & $patcher restore --manifest $manifest --stop-service --start-service
    if ($LASTEXITCODE -ne 0) { throw ("restore failed: " + $LASTEXITCODE) }
    $restoreOk = $true
    $patched = $false
    if (-not (Test-Path $bak)) { throw 'restore removed the managed .bak without --prune' }

    Section '11 restored read probe'
    & $client read
    if ($LASTEXITCODE -ne 0) { throw 'read probe failed after restore' }

    Section '12 verify clean'
    & $patcher verify --manifest $manifest
    if ($LASTEXITCODE -ne 0) { throw ("verify after restore: " + $LASTEXITCODE) }

    Section 'RESULT'
    Write-Host 'PASS'
}
catch {
    Write-Host ("FAILED    : " + $_.Exception.Message)
    $gateExit = 1

    if ($patched) {
        Write-Host 'rollback  : attempting restore'
        try {
            & $patcher restore --manifest $manifest --stop-service --start-service
            Write-Host ("rollback  : exit " + $LASTEXITCODE)
            if ($LASTEXITCODE -eq 0) { $restoreOk = $true }
        }
        catch {
            Write-Host ("rollback  : failed " + $_.Exception.Message)
        }
    }
}
finally {
    $staged = Join-Path 'C:\Windows\System32\UniwillService' 'UniwillService.nucfix.exe'
    if (Test-Path $staged) {
        try { Remove-Item $staged -Force } catch { }
    }

    $bak = $live + '.bak'
    if (Test-Path $bak) {
        if (-not $restoreOk) {
            Write-Host ('final     : kept .bak; no successful restore backed it up ' + $bak)
        } else {
            try {
                $expected = ([string](Get-Content $spec -Raw | ConvertFrom-Json).OriginalSha256).ToLower()
                if ((Get-FileHash -Path $bak -Algorithm SHA256).Hash.ToLower() -eq $expected) {
                    Remove-Item $bak -Force
                } else {
                    Write-Host ('final     : kept foreign .bak ' + $bak)
                }
            } catch {
                Write-Host ('final     : .bak cleanup failed ' + $_.Exception.Message)
            }
        }
    }

    $svc = Get-Service -Name 'UniwillService' -ErrorAction SilentlyContinue
    Write-Host ("final     : service=" + $svc.Status)
    Stop-Transcript | Out-Null
    exit $gateExit
}
