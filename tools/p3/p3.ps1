$ErrorActionPreference = 'Stop'

$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$staging = Join-Path $root 'staging'
$log = Join-Path $staging 'p3.log'
$core = Join-Path $root 'src\NUCFix.Core\bin\NUCFix.Core.exe'
$ui = Join-Path $root 'src\NUCFix.Ui\bin\NUCFix.Ui.exe'
$osd = Join-Path $root 'src\NUCFix.Osd\bin\NUCFix.Osd.exe'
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
$dumpWrite = Join-Path $staging 'p3-ui-write.json'
$selftestReport = Join-Path $staging 'p3-ui-selftest.txt'
$shot = Join-Path $staging 'p3-ui.png'
$shotLighting = Join-Path $staging 'p3-ui-lighting.png'
$shotLightbar = Join-Path $staging 'p3-ui-lightbar.png'
$shotShortcuts = Join-Path $staging 'p3-ui-shortcuts.png'
$shotDisplay = Join-Path $staging 'p3-ui-display.png'
$shotDisplayRecover = Join-Path $staging 'p3-ui-display-recover.png'
$shotFan = Join-Path $staging 'p3-ui-fan.png'
$stateMain = Join-Path $staging 'p3-state-main.json'
$stateProbe = Join-Path $staging 'p3-state-probe.json'
$stateFinal = Join-Path $staging 'p3-state-final.json'
$stateRestore = Join-Path $staging 'p3-state-restore.json'
$replayDir = Join-Path $staging 'p3-replay'
$failures = @()
$coreProc = $null
$probeCore = $null
$ui1 = $null
$ui2 = $null
$ui3 = $null
$patched = $false
$startTime = $null
$servicePid = 0
$script:perfOriginals = $null
$script:restoreCore = $null
# The hotkey pin outlives perfOriginals, which is cleared once the final restore succeeds.
# A separate flag is needed because $null is a legitimate original value (registry value absent).
$script:hotkeyOriginal = $null
$script:hotkeyPinned = $false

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

function Wait-CoreConnectedPipe([string]$pipe, [int]$seconds) {
    for ($i = 0; $i -lt $seconds; $i++) {
        try {
            $lines = @(& $cli status $pipe)
            if ($LASTEXITCODE -eq 0 -and $lines.Count -ge 1) {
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

function Get-Snap([string]$pipe = '') {
    if ($pipe) { $lines = @(& $cli status $pipe) } else { $lines = @(& $cli status) }
    if ($LASTEXITCODE -ne 0 -or $lines.Count -lt 1) { throw ('core status failed: exit ' + $LASTEXITCODE) }
    try { return ($lines[0] | ConvertFrom-Json) } catch { throw ('core status parse failed: ' + $lines[0]) }
}

function Normalize-Bool($value) {
    if ($value -is [bool]) {
        if ($value) { return 'true' }
        return 'false'
    }
    $text = [string]$value
    if ($text -ieq 'true') { return 'true' }
    if ($text -ieq 'false') { return 'false' }
    return $text
}

function Get-SystemNumLock {
    if (-not ('P3NumLockWin32' -as [type])) {
        Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class P3NumLockWin32 {
    [StructLayout(LayoutKind.Sequential)]
    public struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam; public IntPtr lParam; public uint time; public int ptX; public int ptY; }
    [DllImport("user32.dll")] public static extern short GetKeyState(int nVirtKey);
    [DllImport("user32.dll")] public static extern bool PeekMessage(out MSG msg, IntPtr hWnd, uint min, uint max, uint remove);
    [DllImport("user32.dll")] public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
    [DllImport("user32.dll")] public static extern uint MapVirtualKey(uint uCode, uint uMapType);
    // GetKeyState reports the toggle as of the last input message this thread processed, so
    // peeking first is what makes the read current in a script host. PM_REMOVE drains the queue;
    // PM_NOREMOVE would leave the message in place and spin here forever.
    public static bool NumLockOn() {
        MSG msg;
        while (PeekMessage(out msg, IntPtr.Zero, 0, 0, 1)) { }
        return (GetKeyState(0x90) & 1) != 0;
    }
    public static void Press() {
        byte scan = (byte)MapVirtualKey(0x90, 0);
        keybd_event(0x90, scan, 0, UIntPtr.Zero);
        keybd_event(0x90, scan, 2, UIntPtr.Zero);
    }
}
"@
    }
    return [P3NumLockWin32]::NumLockOn()
}

function Set-SystemNumLock([bool]$want) {
    if ((Get-SystemNumLock) -eq $want) { return $true }
    [P3NumLockWin32]::Press()
    $deadline = (Get-Date).AddSeconds(3)
    while ((Get-Date) -lt $deadline) {
        if ((Get-SystemNumLock) -eq $want) { return $true }
        Start-Sleep -Milliseconds 100
    }
    return $false
}

function Get-LiveValue($snapshot, [string]$item) {
    if ($item -eq 'benchmarkMode' -or $item -eq 'passiveCooling' -or $item -eq 'keyWinLock' -or
        $item -eq 'keyFnLock' -or $item -eq 'keyTouchpadLock' -or $item -eq 'keyOsd' -or $item -eq 'keyboardLedsEnabled' -or
        $item -eq 'displayModeManagement' -or
        $item -eq 'lightbarBreathing') {
        return (Normalize-Bool $snapshot.$item)
    }
    if ($item -eq 'vendorConsole') { return (Normalize-Bool $snapshot.vendorConsoleEnabled) }
    if ($item -eq 'lightbarEnabled') {
        if (-not $snapshot.lightbarProfileKnown) { return '' }
        if ([string]$snapshot.lightbarColorAc -ne '0|0|0' -or [string]$snapshot.lightbarColorDc -ne '0|0|0') { return 'true' }
        return 'false'
    }
    if ($item -eq 'batteryChargeLimit') { return [string]$snapshot.batteryCharge }
    if ($item -eq 'whisperFps') { return [string]$snapshot.whisperFps }
    if ($item -eq 'keyboardIdleTimerAc' -or $item -eq 'keyboardIdleTimerDc') {
        return [string]$snapshot.$item
    }
    return [string]$snapshot.$item
}

function Get-FanRpm($snapshot) {
    $fan = $snapshot.metrics.Fan
    if ($fan -eq $null) { return -1 }
    $text = [string]$fan.fields.CpuFanSpeed
    if ([string]::IsNullOrEmpty($text)) { return -1 }
    $value = 0
    if (-not [int]::TryParse($text, [ref]$value)) { return -1 }
    return $value
}

function Get-Notifications([string]$pipe = '') {
    try { return [long](Get-Snap $pipe).snapshot.notifications } catch { return -1 }
}

function Get-VendorPower {
    try {
        $key = [Microsoft.Win32.RegistryKey]::OpenBaseKey(
            [Microsoft.Win32.RegistryHive]::LocalMachine,
            [Microsoft.Win32.RegistryView]::Registry64).OpenSubKey('SOFTWARE\Uniwill\RGBKeyboard', $false)
        if ($key -eq $null) { return $null }
        return $key.GetValue('Power')
    } catch {
        return $null
    }
}

function Get-VendorTimer([string]$name) {
    try {
        $key = [Microsoft.Win32.RegistryKey]::OpenBaseKey(
            [Microsoft.Win32.RegistryHive]::LocalMachine,
            [Microsoft.Win32.RegistryView]::Registry64).OpenSubKey('SOFTWARE\Uniwill\RGBKeyboard', $false)
        if ($key -eq $null) { return $null }
        return $key.GetValue($name)
    } catch {
        return $null
    }
}

function Get-VendorOsdEnable {
    try {
        $key = [Microsoft.Win32.RegistryKey]::OpenBaseKey(
            [Microsoft.Win32.RegistryHive]::LocalMachine,
            [Microsoft.Win32.RegistryView]::Registry64).OpenSubKey('SOFTWARE\Uniwill\OSD', $false)
        if ($key -eq $null) { return $null }
        return $key.GetValue('Enable')
    } catch {
        return $null
    }
}

function Get-OsdRunValue {
    try {
        $value = Get-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'NUCFixOsd' -ErrorAction SilentlyContinue
        if ($value -eq $null) { return $null }
        return [string]$value.NUCFixOsd
    } catch {
        return $null
    }
}

function Get-OsdProcessRunning {
    return (@(Get-Process -Name 'NUCFix.Osd' -ErrorAction SilentlyContinue).Count -gt 0)
}

function Get-HotkeyFlag {
    try {
        $value = Get-ItemProperty -Path 'HKCU:\Software\NUCFix' -Name 'HotkeyEnabled' -ErrorAction SilentlyContinue
        if ($value -eq $null) { return $null }
        return [int]$value.HotkeyEnabled
    } catch {
        return $null
    }
}

function Set-HotkeyFlag($flag) {
    $key = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey('Software\NUCFix')
    try {
        if ($flag -eq $null) { $key.DeleteValue('HotkeyEnabled', $false) }
        else { $key.SetValue('HotkeyEnabled', [int]$flag, [Microsoft.Win32.RegistryValueKind]::DWord) }
    } finally {
        $key.Dispose()
    }
}

function Get-ConsolePaths {
    $dir = Join-Path $env:SystemRoot 'System32\UniwillService'
    return [pscustomobject]@{
        Enabled = (Join-Path $dir 'UniwillConsole.exe')
        Blocked = (Join-Path $dir '1UniwillConsole.bak')
    }
}

function Get-ConsoleOriginalSha {
    $manifest = Get-Content (Join-Path $root 'baseline\manifest.json') -Raw | ConvertFrom-Json
    $paths = Get-ConsolePaths
    foreach ($entry in @($manifest.Files)) {
        if ([string]$entry.Path -eq $paths.Blocked) { return ([string]$entry.Sha256).ToLowerInvariant() }
    }
    return $null
}

function Get-ConsoleState {
    $paths = Get-ConsolePaths
    $enabledPresent = Test-Path -LiteralPath $paths.Enabled
    $blockedPresent = Test-Path -LiteralPath $paths.Blocked
    $running = $false
    foreach ($proc in @(Get-Process -Name 'UniwillConsole' -ErrorAction SilentlyContinue)) {
        try { if ([string]$proc.MainModule.FileName -eq $paths.Enabled) { $running = $true } } catch { }
    }
    $hash = $null
    $present = $null
    if ($enabledPresent) { $present = $paths.Enabled }
    elseif ($blockedPresent) { $present = $paths.Blocked }
    if ($present -ne $null) { $hash = (Get-FileHash -LiteralPath $present -Algorithm SHA256).Hash.ToLowerInvariant() }
    return [pscustomobject]@{
        EnabledPresent = $enabledPresent
        BlockedPresent = $blockedPresent
        Running        = $running
        Hash           = $hash
    }
}

function Get-DisplayColorRegistry([int]$index) {
    try {
        $key = [Microsoft.Win32.RegistryKey]::OpenBaseKey(
            [Microsoft.Win32.RegistryHive]::LocalMachine,
            [Microsoft.Win32.RegistryView]::Registry64).OpenSubKey(('SOFTWARE\Uniwill\Display\DisplayColor\Color' + $index), $false)
        if ($key -eq $null) { return $null }
        return @{
            BrightnessAC = [int]$key.GetValue('BrightnessAC')
            BrightnessDC = [int]$key.GetValue('BrightnessDC')
            Contrast     = [int]$key.GetValue('Contrast')
            Temperature  = [int]$key.GetValue('Temperature')
            Red          = [int]$key.GetValue('Red')
            Green        = [int]$key.GetValue('Green')
            Blue         = [int]$key.GetValue('Blue')
        }
    } catch {
        return $null
    }
}

function Get-DisplayManagement {
    try {
        $key = [Microsoft.Win32.RegistryKey]::OpenBaseKey(
            [Microsoft.Win32.RegistryHive]::LocalMachine,
            [Microsoft.Win32.RegistryView]::Registry64).OpenSubKey('SOFTWARE\Uniwill\Display\DisplayColor', $false)
        if ($key -eq $null) { return $null }
        return [int]$key.GetValue('ModeEnable')
    } catch {
        return $null
    }
}

function Invoke-CoreRefresh([string]$pipe = '') {
    if ($pipe) { $null = @(& $cli refresh $pipe) } else { $null = @(& $cli refresh) }
}

function Get-PowerWallBlob {
    try {
        $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey(
            [Microsoft.Win32.RegistryHive]::LocalMachine,
            [Microsoft.Win32.RegistryView]::Registry64)
        $key = $base.OpenSubKey('SOFTWARE\NUCFix\PowerWall', $false)
        if ($key -eq $null) { return $null }
        $value = $key.GetValue('Walls')
        if ($value -is [byte[]] -and $value.Length -eq 8) { return [byte[]]$value }
        return $null
    } catch {
        return $null
    }
}

function Set-PowerWallBlob($blob) {
    $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey(
        [Microsoft.Win32.RegistryHive]::LocalMachine,
        [Microsoft.Win32.RegistryView]::Registry64)
    if ($blob -eq $null) {
        $base.DeleteSubKeyTree('SOFTWARE\NUCFix\PowerWall', $false)
        return
    }
    $key = $base.CreateSubKey('SOFTWARE\NUCFix\PowerWall')
    $key.SetValue('Walls', [byte[]]$blob, [Microsoft.Win32.RegistryValueKind]::Binary)
    $key.Close()
}

function Format-PowerWallBlob($blob) {
    if ($blob -eq $null) { return '<absent>' }
    return ([BitConverter]::ToString([byte[]]$blob)).Replace('-', ' ')
}

function Get-PowerWallValue($snapshot, [string]$mode) {
    foreach ($entry in @($snapshot.cpuPower)) {
        if ($entry -ne $null -and [string]$entry.mode -eq $mode) {
            return ($mode + '|' + [int]$entry.pl1 + '|' + [int]$entry.pl2)
        }
    }
    return ''
}

function Get-GpuPowerWallBlob {
    try {
        $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey(
            [Microsoft.Win32.RegistryHive]::LocalMachine,
            [Microsoft.Win32.RegistryView]::Registry64)
        $key = $base.OpenSubKey('SOFTWARE\NUCFix\PowerWall', $false)
        if ($key -eq $null) { return $null }
        $value = $key.GetValue('GpuWalls')
        if ($value -is [byte[]] -and $value.Length -eq 8) { return [byte[]]$value }
        return $null
    } catch {
        return $null
    }
}

# Only touches the GpuWalls value: the CPU blob under the same key must survive untouched.
function Set-GpuPowerWallBlob($blob) {
    $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey(
        [Microsoft.Win32.RegistryHive]::LocalMachine,
        [Microsoft.Win32.RegistryView]::Registry64)
    if ($blob -eq $null) {
        $key = $base.OpenSubKey('SOFTWARE\NUCFix\PowerWall', $true)
        if ($key -ne $null) {
            $key.DeleteValue('GpuWalls', $false)
            $key.Close()
        }
        return
    }
    $key = $base.CreateSubKey('SOFTWARE\NUCFix\PowerWall')
    $key.SetValue('GpuWalls', [byte[]]$blob, [Microsoft.Win32.RegistryValueKind]::Binary)
    $key.Close()
}

function Get-GpuPowerWallValue($snapshot, [string]$mode) {
    foreach ($entry in @($snapshot.gpuPower)) {
        if ($entry -ne $null -and [string]$entry.mode -eq $mode) {
            return ($mode + '|' + [int]$entry.tgp + '|' + [int]$entry.db)
        }
    }
    return ''
}

function Get-FanCurveBlob {
    try {
        $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey(
            [Microsoft.Win32.RegistryHive]::LocalMachine,
            [Microsoft.Win32.RegistryView]::Registry64)
        $key = $base.OpenSubKey('SOFTWARE\NUCFix\FanCurve', $false)
        if ($key -eq $null) { return $null }
        $value = $key.GetValue('Curves')
        if ($value -is [byte[]] -and $value.Length -eq 290) { return [byte[]]$value }
        return $null
    } catch {
        return $null
    }
}

# Only touches the Curves value; Baseline stays so the factory rows remain known.
function Set-FanCurveBlob($blob) {
    $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey(
        [Microsoft.Win32.RegistryHive]::LocalMachine,
        [Microsoft.Win32.RegistryView]::Registry64)
    if ($blob -eq $null) {
        $key = $base.OpenSubKey('SOFTWARE\NUCFix\FanCurve', $true)
        if ($key -ne $null) {
            $key.DeleteValue('Curves', $false)
            $key.Close()
        }
        return
    }
    $key = $base.CreateSubKey('SOFTWARE\NUCFix\FanCurve')
    $key.SetValue('Curves', [byte[]]$blob, [Microsoft.Win32.RegistryValueKind]::Binary)
    $key.Close()
}

function Format-FanCurveBlob($blob) {
    if ($blob -eq $null) { return '<absent>' }
    return ([BitConverter]::ToString([byte[]]$blob)).Replace('-', ' ')
}

function Get-FanCurveBaselineBlob {
    try {
        $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey(
            [Microsoft.Win32.RegistryHive]::LocalMachine,
            [Microsoft.Win32.RegistryView]::Registry64)
        $key = $base.OpenSubKey('SOFTWARE\NUCFix\FanCurve', $false)
        if ($key -eq $null) { return $null }
        $value = $key.GetValue('Baseline')
        if ($value -is [byte[]] -and $value.Length -eq 288) { return [byte[]]$value }
        return $null
    } catch {
        return $null
    }
}

# Extracts one table from a registry blob: Curves carries the two-byte header, Baseline does not.
function Get-FanCurveBlobTable($blob, [int]$mode, [string]$type) {
    if ($blob -eq $null) { return $null }
    $header = 0
    if ($blob.Length -eq 290) { $header = 2 }
    $bit = ($mode - 1) * 2
    if ($type -ne 'Cpu') { $bit++ }
    $off = $header + $bit * 48
    $up = @(); $down = @(); $duty = @()
    for ($i = 0; $i -lt 16; $i++) {
        $up += [int]$blob[$off + $i * 3]
        $down += [int]$blob[$off + $i * 3 + 1]
        $duty += [int]$blob[$off + $i * 3 + 2]
    }
    return @{ mode = $mode; type = $type; up = $up; down = $down; duty = $duty }
}

function Get-FanCurveEntry($snapshot, [string]$key, [int]$mode, [string]$type) {
    foreach ($entry in @($snapshot.$key)) {
        if ($entry -ne $null -and [int]$entry.mode -eq $mode -and [string]$entry.type -eq $type) { return $entry }
    }
    return $null
}

# Builds the canonical fanCurve text from a snapshot table with optional per-row overrides.
function Format-FanCurveText($table, [hashtable]$overrides = @{}) {
    $rows = @()
    for ($i = 0; $i -lt 16; $i++) {
        $u = [int]$table.up[$i]
        $d = [int]$table.down[$i]
        $f = [int]$table.duty[$i]
        if ($overrides.ContainsKey($i)) {
            $o = $overrides[$i]
            if ($o.ContainsKey('up')) { $u = [int]$o.up }
            if ($o.ContainsKey('down')) { $d = [int]$o.down }
            if ($o.ContainsKey('duty')) { $f = [int]$o.duty }
        }
        $rows += (([string]$u) + '/' + ([string]$d) + '/' + ([string]$f))
    }
    $modeName = @('Performance', 'Standard', 'Quiet')[[int]$table.mode - 1]
    return ($modeName + '|' + [string]$table.type + '|' + ($rows -join ';'))
}

function Get-FanCurveText($snapshot, [string]$key, [int]$mode, [string]$type) {
    $entry = Get-FanCurveEntry $snapshot $key $mode $type
    if ($entry -eq $null) { return '' }
    return (Format-FanCurveText $entry)
}

# The curve page shows EC duty 0-200 as 0%-100%; odd raw steps stay visible as .5%.
function Format-DutyPercent([int]$duty) {
    if ($duty % 2 -eq 0) { return ([string][int]($duty / 2) + '%') }
    return ([string][int](($duty - 1) / 2) + '.5%')
}

# Mirrors the page's row text: 255 renders as an em dash, duty renders as a percentage.
function Format-FanCurveRowText($table, [int]$row) {
    $up = '—'
    $down = '—'
    if ([int]$table.up[$row] -ne 255) { $up = [string][int]$table.up[$row] }
    if ([int]$table.down[$row] -ne 255) { $down = [string][int]$table.down[$row] }
    return ($up + ' / ' + $down + ' / ' + (Format-DutyPercent ([int]$table.duty[$row])))
}

function Get-FanDuty($snapshot) {
    $fan = $snapshot.metrics.Fan
    if ($fan -eq $null) { return -1 }
    $text = [string]$fan.fields.CpuFanDuty
    if ([string]::IsNullOrEmpty($text)) { return -1 }
    $value = 0
    if (-not [int]::TryParse($text, [ref]$value)) { return -1 }
    return $value
}

function Get-SavedMode($snapshot, [string]$type) {
    foreach ($mode in @($snapshot.displayModes)) {
        if ($mode -ne $null -and [string]$mode.type -eq $type) { return $mode }
    }
    return $null
}

function Format-DisplayConfig($mode) {
    return ([string]$mode.type + '|' + [int]$mode.brightnessAc + '|' + [int]$mode.brightnessDc + '|' +
        [int]$mode.contrast + '|' + [int]$mode.colorTemp + '|' + [int]$mode.red + '|' + [int]$mode.green + '|' + [int]$mode.blue)
}

function Get-WarmProjection([string]$color) {
    if ($color -notmatch '^[0-9A-Fa-f]{6}$') { return $null }
    $r = [Convert]::ToInt32($color.Substring(0, 2), 16)
    $g = [Convert]::ToInt32($color.Substring(2, 2), 16)
    $b = [Convert]::ToInt32($color.Substring(4, 2), 16)
    if ($r -gt 230 -and $b -lt 20) {
        $g = [int][Math]::Floor($g * 0.7)
    }
    return ('{0:X2}{1:X2}{2:X2}' -f $r, $g, $b)
}

function Get-WarmPreimage([string]$color) {
    if ($color -notmatch '^[0-9A-Fa-f]{6}$') { return $null }
    $r = [Convert]::ToInt32($color.Substring(0, 2), 16)
    $g = [Convert]::ToInt32($color.Substring(2, 2), 16)
    $b = [Convert]::ToInt32($color.Substring(4, 2), 16)
    if ($r -gt 230 -and $b -lt 20) {
        if ($g -gt 178) { return $null }
        if ($g -gt 0) {
            $pre = [int][Math]::Ceiling($g / 0.7)
            if ($pre -gt 255) { return $null }
            $g = $pre
        }
    }
    return ('{0:X2}{1:X2}{2:X2}' -f $r, $g, $b)
}

function Get-ProfileValue($snapshot, [string]$index) {
    foreach ($profile in @($snapshot.profiles)) {
        if ([string]$profile.index -eq $index) {
            return ($index + '|' + [string]$profile.ac.cpuMode + '|' + [string]$profile.ac.fanMode +
                '|' + [string]$profile.dc.cpuMode + '|' + [string]$profile.dc.fanMode)
        }
    }
    return ''
}

function Invoke-PerfSet([string]$item, [string]$value, [string]$pipe = '') {
    if ($pipe) { $lines = @(& $cli set $item $value $pipe) } else { $lines = @(& $cli set $item $value) }
    $exit = $LASTEXITCODE
    if ($lines.Count -lt 1) { throw ('set ' + $item + ' returned no response (exit ' + $exit + ')') }
    try {
        $response = $lines[0] | ConvertFrom-Json
    } catch {
        throw ('set ' + $item + ' response is not json (exit ' + $exit + '): ' + $lines[0])
    }
    if ($exit -ne 0 -or $response.ok -ne $true -or $response.confirmed -ne $true) {
        throw ('set ' + $item + '=' + $value + ' failed: exit=' + $exit + ' response=' + $lines[0])
    }
    return $response
}

function Invoke-PerfSetExpectError([string]$item, [string]$value, [string]$expectedError, [string]$pipe = '') {
    if ($pipe) { $lines = @(& $cli set $item $value $pipe) } else { $lines = @(& $cli set $item $value) }
    if ($lines.Count -lt 1) { throw ('set ' + $item + ' returned no response') }
    try { $response = $lines[0] | ConvertFrom-Json } catch { throw ('set ' + $item + ' response is not json: ' + $lines[0]) }
    if ($response.ok -ne $false -or [string]$response.error -ne $expectedError) {
        throw ('set ' + $item + '=' + $value + ' expected error ' + $expectedError + ' but got ' + $lines[0])
    }
    return $response
}

function Stop-OldConsole {
    $procs = @(Get-Process -Name 'NucSoftwareStudio' -ErrorAction SilentlyContinue)
    if ($procs.Count -eq 0) { return }
    $ids = ($procs | ForEach-Object { $_.Id }) -join ','
    $procs | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 500
    $left = @(Get-Process -Name 'NucSoftwareStudio' -ErrorAction SilentlyContinue)
    if ($left.Count -gt 0) { throw ('cannot stop NucSoftwareStudio: ' + $ids) }
    Write-Host ('stopped old console pid=' + $ids)
}

function Write-ReplayState([string]$path, [hashtable[]]$items) {
    $directory = Split-Path $path -Parent
    if (-not (Test-Path $directory)) { New-Item -ItemType Directory -Path $directory | Out-Null }
    $entries = @()
    foreach ($item in $items) {
        $entries += [ordered]@{ key = [string]$item.key; value = [string]$item.value }
    }
    $payload = [ordered]@{
        version = 2
        savedUtc = [DateTime]::UtcNow.ToString('o')
        items = $entries
    }
    [System.IO.File]::WriteAllText($path, ($payload | ConvertTo-Json -Depth 6), (New-Object System.Text.UTF8Encoding($false)))
}

function Wait-Snap([string]$pipe, [scriptblock]$condition, [int]$seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    $last = $null
    while ((Get-Date) -lt $deadline) {
        try { $last = (Get-Snap $pipe).snapshot } catch { $last = $null }
        if ($last -ne $null -and (& $condition $last)) { return $last }
        Start-Sleep -Milliseconds 200
    }
    return $null
}

function Get-ReplayItem($snapshot, [string]$key) {
    foreach ($item in @($snapshot.restore.items)) {
        if ($item -ne $null -and [string]$item.key -eq $key) { return $item }
    }
    return $null
}

function Get-AltProfileConfig([string]$value) {
    $parts = $value.Split('|')
    if ($parts.Length -ne 5) { throw ('invalid profile config: ' + $value) }
    $acCpu = [int]$parts[1]
    $acFan = 2
    if ([int]$parts[2] -eq 2) { $acFan = 1 }
    $dcCpu = [int]$parts[3]
    $dcFan = 2
    if ([int]$parts[4] -eq 2) { $dcFan = 1 }
    return ($parts[0] + '|' + $acCpu + '|' + $acFan + '|' + $dcCpu + '|' + $dcFan)
}

function Ensure-ServiceRunning([int]$seconds = 30) {
    $svc = Get-Service -Name 'UniwillService' -ErrorAction SilentlyContinue
    if ($svc -eq $null) { throw 'UniwillService is not registered' }
    for ($i = 0; $i -lt 3; $i++) {
        $svc.Refresh()
        if ($svc.Status -eq 'Running') { return }
        try { Start-Service -Name 'UniwillService' } catch { Start-Sleep -Seconds 1 }
        if (Wait-ServiceState 'Running' 10) { return }
    }
    throw ('UniwillService did not reach Running within ' + $seconds + 's')
}

function Start-ReplayCore([string]$pipe, [string]$statePath, [string]$logPath) {
    $arguments = '--console --pipe ' + $pipe + ' --osd-pipe ' + $pipe + '.Osd --no-service-start --state "' + $statePath + '"'
    $process = Start-Process -FilePath $core -ArgumentList $arguments -RedirectStandardOutput $logPath -WindowStyle Hidden -PassThru
    $snapshot = Wait-CoreConnectedPipe $pipe 30
    if ($snapshot -eq $null) {
        Stop-Proc $process
        throw ('replay core did not connect on ' + $pipe)
    }
    return $process
}

function Test-ReplayLive($snapshot, [string]$key, [string]$value) {
    if ($key -eq 'profile' -or $key -eq 'passiveCooling' -or $key -eq 'whisperMode' -or $key -eq 'whisperFps' -or
        $key -eq 'keyWinLock' -or $key -eq 'keyFnLock' -or $key -eq 'keyTouchpadLock' -or $key -eq 'keyOsd' -or $key -eq 'displayMode' -or
        $key -eq 'displayModeManagement' -or
        $key -eq 'keyboardLedsEnabled' -or $key -eq 'keyboardColor' -or
        $key -eq 'keyboardBrightnessAc' -or $key -eq 'keyboardBrightnessDc' -or
        $key -eq 'keyboardIdleTimerAc' -or $key -eq 'keyboardIdleTimerDc' -or
        $key -eq 'lightbarColorAc' -or $key -eq 'lightbarColorDc' -or
        $key -eq 'lightbarEffectAc' -or $key -eq 'lightbarEffectDc' -or
        $key -eq 'lightbarBreathing' -or $key -eq 'lightbarIdleTimerAc' -or
        $key -eq 'lightbarIdleTimerDc') {
        return ((Get-LiveValue $snapshot $key) -eq $value)
    }
    if ($key.StartsWith('profileConfig.')) {
        $index = $key.Substring('profileConfig.'.Length)
        return ((Get-ProfileValue $snapshot $index) -eq $value)
    }
    if ($key.StartsWith('displayModeConfig.')) {
        $modeType = $key.Substring('displayModeConfig.'.Length)
        $mode = Get-SavedMode $snapshot $modeType
        if ($mode -eq $null) { return $false }
        return ((Format-DisplayConfig $mode) -eq $value)
    }
    if ($key.StartsWith('cpuPower.')) {
        $wallMode = $key.Substring('cpuPower.'.Length)
        $wallIndex = @('Performance', 'Balanced', 'BatterySaver', 'Benchmark').IndexOf($wallMode)
        $wallBlob = Get-PowerWallBlob
        if ($wallIndex -lt 0 -or $wallBlob -eq $null) { return $false }
        return (($wallMode + '|' + [int]$wallBlob[$wallIndex * 2] + '|' + [int]$wallBlob[$wallIndex * 2 + 1]) -eq $value)
    }
    if ($key.StartsWith('gpuPower.')) {
        $gpuMode = $key.Substring('gpuPower.'.Length)
        $gpuIndex = @('Performance', 'Balanced', 'BatterySaver', 'Benchmark').IndexOf($gpuMode)
        $gpuBlob = Get-GpuPowerWallBlob
        if ($gpuIndex -lt 0 -or $gpuBlob -eq $null) { return $false }
        return (($gpuMode + '|' + [int]$gpuBlob[$gpuIndex * 2] + '|' + [int]$gpuBlob[$gpuIndex * 2 + 1]) -eq $value)
    }
    return $false
}

function Test-PerfRestored($snapshot) {
    $mismatch = @()
    foreach ($item in @('profile', 'benchmarkMode', 'passiveCooling', 'whisperMode', 'batteryMode',
        'keyWinLock', 'keyFnLock', 'keyTouchpadLock', 'keyOsd', 'displayMode', 'displayModeManagement', 'keyboardLedsEnabled', 'keyboardColor',
        'keyboardBrightnessAc', 'keyboardBrightnessDc', 'keyboardIdleTimerAc', 'keyboardIdleTimerDc',
        'lightbarColorAc', 'lightbarColorDc', 'lightbarEffectAc', 'lightbarEffectDc',
        'lightbarBreathing', 'lightbarIdleTimerAc', 'lightbarIdleTimerDc')) {
        $expected = [string]$script:perfOriginals[$item]
        $live = Get-LiveValue $snapshot $item
        if ($live -ne $expected) { $mismatch += ($item + ' live=' + $live + ' expected=' + $expected) }
    }
    $powerExpected = $null
    if ([string]$script:perfOriginals.keyboardLedsEnabled -eq 'true') { $powerExpected = 1 }
    if ([string]$script:perfOriginals.keyboardLedsEnabled -eq 'false') { $powerExpected = 0 }
    if ($powerExpected -ne $null) {
        $power = Get-VendorPower
        if ($power -eq $null -or [int]$power -ne $powerExpected) {
            $mismatch += ('vendor Power live=' + [string]$power + ' expected=' + [string]$powerExpected)
        }
    }
    foreach ($index in @('Performance', 'Balanced', 'BatterySaver')) {
        $expected = [string]$script:perfOriginals.profiles[$index]
        $live = Get-ProfileValue $snapshot $index
        if ($live -ne $expected) { $mismatch += ('profile ' + $index + ' live=' + $live + ' expected=' + $expected) }
    }
    $expected = [string]$script:perfOriginals.batteryCharge
    $live = Get-LiveValue $snapshot 'batteryChargeLimit'
    if ($live -ne $expected) { $mismatch += ('batteryChargeLimit live=' + $live + ' expected=' + $expected) }
    $wallExpected = Format-PowerWallBlob $script:perfOriginals.powerWallBlob
    $wallLive = Format-PowerWallBlob (Get-PowerWallBlob)
    if ($wallLive -ne $wallExpected) { $mismatch += ('powerWall blob live=' + $wallLive + ' expected=' + $wallExpected) }
    $gpuExpected = Format-PowerWallBlob $script:perfOriginals.gpuPowerWallBlob
    $gpuLive = Format-PowerWallBlob (Get-GpuPowerWallBlob)
    if ($gpuLive -ne $gpuExpected) { $mismatch += ('gpuPowerWall blob live=' + $gpuLive + ' expected=' + $gpuExpected) }
    $fanCurveExpected = Format-FanCurveBlob $script:perfOriginals.fanCurveBlob
    $fanCurveLive = Format-FanCurveBlob (Get-FanCurveBlob)
    if ($fanCurveLive -ne $fanCurveExpected) {
        $mismatch += ('fanCurve blob live=' + $fanCurveLive + ' expected=' + $fanCurveExpected)
    }
    if ([string]$script:perfOriginals.whisperMode -ne 'Off') {
        $expected = [string]$script:perfOriginals.whisperFps
        $live = Get-LiveValue $snapshot 'whisperFps'
        if ($live -ne $expected) { $mismatch += ('whisperFps live=' + $live + ' expected=' + $expected) }
    }
    return $mismatch
}

function Restore-Perf([string]$pipe = '') {
    if ($script:perfOriginals -eq $null) { return $true }
    $ok = $true
    try {
        $snap = (Get-Snap $pipe).snapshot
        $targetBenchmark = [string]$script:perfOriginals.benchmarkMode
        $targetWhisper = [string]$script:perfOriginals.whisperMode
        $targetPassive = [string]$script:perfOriginals.passiveCooling
        if ($targetBenchmark -eq 'true' -and ($targetWhisper -ne 'Off' -or $targetPassive -eq 'true')) {
            throw 'original benchmark mode conflicts with whisper/passive cooling'
        }

        # The blob has to be back before any profile write: the patched service reads it while
        # it writes the shared EC pair, so a later restore would leave the wrong wall in EC.
        Set-PowerWallBlob $script:perfOriginals.powerWallBlob
        Write-Host ('restored powerWall blob=' + (Format-PowerWallBlob $script:perfOriginals.powerWallBlob))
        Set-GpuPowerWallBlob $script:perfOriginals.gpuPowerWallBlob
        Write-Host ('restored gpuPowerWall blob=' + (Format-PowerWallBlob $script:perfOriginals.gpuPowerWallBlob))
        # Same ordering for the fan curves: the profile writes below re-push the tables, and
        # the helper only reads the blob at that moment.
        Set-FanCurveBlob $script:perfOriginals.fanCurveBlob
        Write-Host ('restored fanCurve blob=' + (Format-FanCurveBlob $script:perfOriginals.fanCurveBlob))

        if ((Get-LiveValue $snap 'benchmarkMode') -eq 'true' -and $targetBenchmark -ne 'true') {
            $null = Invoke-PerfSet benchmarkMode false $pipe
        }

        foreach ($index in @('Performance', 'Balanced', 'BatterySaver')) {
            $expected = [string]$script:perfOriginals.profiles[$index]
            $live = Get-ProfileValue $snap $index
            if ($live -ne $expected) {
                $null = Invoke-PerfSet profileConfig $expected $pipe
            }
        }

        $response = Invoke-PerfSet profile ([string]$script:perfOriginals.profile) $pipe
        Write-Host ('restored profile=' + [string]$response.observed)
        $response = Invoke-PerfSet passiveCooling $targetPassive $pipe
        Write-Host ('restored passiveCooling=' + [string]$response.observed)
        $response = Invoke-PerfSet whisperMode $targetWhisper $pipe
        Write-Host ('restored whisperMode=' + [string]$response.observed)
        if ($targetWhisper -ne 'Off') {
            $response = Invoke-PerfSet whisperFps ([string]$script:perfOriginals.whisperFps) $pipe
            Write-Host ('restored whisperFps=' + [string]$response.observed)
        }

        $targetBatteryMode = [string]$script:perfOriginals.batteryMode
        $targetBatteryCharge = [string]$script:perfOriginals.batteryCharge
        $batteryNow = (Get-Snap $pipe).snapshot
        if ([string]$batteryNow.batteryCharge -ne $targetBatteryCharge) {
            if ([string]$batteryNow.batteryMode -ne 'Custom') {
                $null = Invoke-PerfSet batteryMode Custom $pipe
            }
            $response = Invoke-PerfSet batteryChargeLimit $targetBatteryCharge $pipe
            Write-Host ('restored batteryChargeLimit=' + [string]$response.observed)
        }
        $response = Invoke-PerfSet batteryMode $targetBatteryMode $pipe
        Write-Host ('restored batteryMode=' + [string]$response.observed)

        if ($targetBenchmark -eq 'true') {
            $response = Invoke-PerfSet benchmarkMode true $pipe
            Write-Host ('restored benchmarkMode=' + [string]$response.observed)
        }

        $keyNow = (Get-Snap $pipe).snapshot
        foreach ($keyItem in @('keyWinLock', 'keyFnLock', 'keyTouchpadLock', 'keyOsd')) {
            $targetKey = [string]$script:perfOriginals[$keyItem]
            if ((Get-LiveValue $keyNow $keyItem) -ne $targetKey) {
                $response = Invoke-PerfSet $keyItem $targetKey $pipe
                Write-Host ('restored ' + $keyItem + '=' + [string]$response.observed)
            }
        }

        # The renderer's Run value and process belong to the UI, not to Core: restoring the
        # vendor flag alone would leave the gate's own conditional autostart entry behind.
        $osdRunPath = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
        $osdRunOriginal = $script:perfOriginals.osdRunValue
        if ($osdRunOriginal -eq $null) {
            Remove-ItemProperty -Path $osdRunPath -Name 'NUCFixOsd' -ErrorAction SilentlyContinue
        }
        else {
            Set-ItemProperty -Path $osdRunPath -Name 'NUCFixOsd' -Value ([string]$osdRunOriginal)
        }
        if (-not $script:perfOriginals.osdProcessRunning) {
            Get-Process -Name 'NUCFix.Osd' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
        }
        Write-Host ('restored osd runValuePresent=' + [string]($osdRunOriginal -ne $null) +
            ' processRunning=' + [string]$script:perfOriginals.osdProcessRunning)

        $targetDisplay = [string]$script:perfOriginals.displayMode
        if ((Get-LiveValue $keyNow 'displayMode') -ne $targetDisplay) {
            $response = Invoke-PerfSet displayMode $targetDisplay $pipe
            Write-Host ('restored displayMode=' + [string]$response.observed)
        }

        $targetManagement = [string]$script:perfOriginals.displayModeManagement
        if ((Get-LiveValue $keyNow 'displayModeManagement') -ne $targetManagement) {
            $response = Invoke-PerfSet displayModeManagement $targetManagement $pipe
            Write-Host ('restored displayModeManagement=' + [string]$response.observed)
        }

        if ($script:colorOriginals -ne $null) {
            $colorNow = (Get-Snap $pipe).snapshot
            foreach ($typeName in @($script:colorOriginals.Keys)) {
                $expectedColor = [string]$script:colorOriginals[$typeName]
                $liveColor = Get-SavedMode $colorNow $typeName
                if ($liveColor -eq $null -or (Format-DisplayConfig $liveColor) -ne $expectedColor) {
                    $response = Invoke-PerfSet displayModeConfig $expectedColor $pipe
                    Write-Host ('restored displayModeConfig=' + [string]$response.observed)
                }
            }
        }

        $lightNow = (Get-Snap $pipe).snapshot
        $targetColor = [string]$script:perfOriginals.keyboardColor
        $targetColorInput = [string]$script:perfOriginals.keyboardColorInput
        if ([string]::IsNullOrEmpty($targetColorInput)) { $targetColorInput = $targetColor }
        if (-not [string]::IsNullOrEmpty($targetColor) -and
            (Get-LiveValue $lightNow 'keyboardColor') -ne $targetColor) {
            $response = Invoke-PerfSet keyboardColor $targetColorInput $pipe
            Write-Host ('restored keyboardColor=' + [string]$response.observed + ' input=' + $targetColorInput)
        }
        $targetAc = [string]$script:perfOriginals.keyboardBrightnessAc
        if (-not [string]::IsNullOrEmpty($targetAc) -and
            (Get-LiveValue $lightNow 'keyboardBrightnessAc') -ne $targetAc) {
            $response = Invoke-PerfSet keyboardBrightnessAc $targetAc $pipe
            Write-Host ('restored keyboardBrightnessAc=' + [string]$response.observed)
        }
        $targetDc = [string]$script:perfOriginals.keyboardBrightnessDc
        if (-not [string]::IsNullOrEmpty($targetDc) -and
            (Get-LiveValue $lightNow 'keyboardBrightnessDc') -ne $targetDc) {
            $response = Invoke-PerfSet keyboardBrightnessDc $targetDc $pipe
            Write-Host ('restored keyboardBrightnessDc=' + [string]$response.observed)
        }
        $targetIdleAc = [string]$script:perfOriginals.keyboardIdleTimerAc
        if (-not [string]::IsNullOrEmpty($targetIdleAc) -and
            (Get-LiveValue $lightNow 'keyboardIdleTimerAc') -ne $targetIdleAc) {
            $response = Invoke-PerfSet keyboardIdleTimerAc $targetIdleAc $pipe
            Write-Host ('restored keyboardIdleTimerAc=' + [string]$response.observed)
        }
        $targetIdleDc = [string]$script:perfOriginals.keyboardIdleTimerDc
        if (-not [string]::IsNullOrEmpty($targetIdleDc) -and
            (Get-LiveValue $lightNow 'keyboardIdleTimerDc') -ne $targetIdleDc) {
            $response = Invoke-PerfSet keyboardIdleTimerDc $targetIdleDc $pipe
            Write-Host ('restored keyboardIdleTimerDc=' + [string]$response.observed)
        }
        $targetLightEnabled = [string]$script:perfOriginals.keyboardLedsEnabled
        if (-not [string]::IsNullOrEmpty($targetLightEnabled) -and
            (Get-LiveValue (Get-Snap $pipe).snapshot 'keyboardLedsEnabled') -ne $targetLightEnabled) {
            $response = Invoke-PerfSet keyboardLedsEnabled $targetLightEnabled $pipe
            Write-Host ('restored keyboardLedsEnabled=' + [string]$response.observed)
        }
        foreach ($lbItem in @('lightbarEffectAc', 'lightbarEffectDc', 'lightbarColorAc', 'lightbarColorDc', 'lightbarBreathing', 'lightbarIdleTimerAc', 'lightbarIdleTimerDc')) {
            $lbTarget = [string]$script:perfOriginals[$lbItem]
            if (-not [string]::IsNullOrEmpty($lbTarget) -and
                (Get-LiveValue (Get-Snap $pipe).snapshot $lbItem) -ne $lbTarget) {
                $response = Invoke-PerfSet $lbItem $lbTarget $pipe
                Write-Host ('restored ' + $lbItem + '=' + [string]$response.observed)
            }
        }
    } catch {
        $ok = $false
        Fail ('restore failed: ' + $_.Exception.Message)
        Write-Host ('perf originals: ' + ($script:perfOriginals | ConvertTo-Json -Compress))
        return $false
    }

    $mismatch = @(Test-PerfRestored (Get-Snap $pipe).snapshot)
    if ($mismatch.Count -eq 0) {
        Pass 'performance state matches pre-test values'
    } else {
        $ok = $false
        Fail ('performance restore mismatch: ' + ($mismatch -join '; '))
    }
    return $ok
}

function Ensure-CoreForRestore {
    for ($i = 0; $i -lt 3; $i++) {
        $null = @(& $cli ping)
        if ($LASTEXITCODE -eq 0) { return $true }
        Start-Sleep -Milliseconds 500
    }

    if ($script:restoreCore -eq $null) {
        Write-Host 'core unavailable; starting a temporary core for restore'
        if (Test-Path $stateRestore) { Remove-Item $stateRestore -Force }
        $restoreLog = Join-Path $staging 'p3-restore-core.log'
        $restoreArgs = '--console --osd-pipe NUCFix.P3.Restore.Osd --exit-after-ms 30000 --state "' + $stateRestore + '"'
        $script:restoreCore = Start-Process -FilePath $core -ArgumentList $restoreArgs -RedirectStandardOutput $restoreLog -WindowStyle Hidden -PassThru
    }
    $snapshot = Wait-CoreConnected 20
    return ($snapshot -ne $null)
}

function Stop-RestoreCore {
    if ($script:restoreCore -eq $null) { return }
    if ($script:restoreCore.WaitForExit(45000)) {
        if ($script:restoreCore.ExitCode -eq 0) { Pass 'restore core exited gracefully' }
        else { Fail ('restore core exit code ' + $script:restoreCore.ExitCode) }
    } else {
        Fail 'restore core did not exit gracefully'
        Stop-Proc $script:restoreCore
    }
    $script:restoreCore = $null
}

function Invoke-UiElement([int]$processId, [string]$automationId) {
    try {
        Add-Type -AssemblyName UIAutomationClient
        Add-Type -AssemblyName UIAutomationTypes
        $proc = Get-Process -Id $processId
        for ($i = 0; $i -lt 20; $i++) {
            $proc.Refresh()
            if ($proc.MainWindowHandle -ne [IntPtr]::Zero) { break }
            Start-Sleep -Milliseconds 250
        }
        if ($proc.MainWindowHandle -eq [IntPtr]::Zero) { return $false }
        $root = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
        $condition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $automationId)
        $element = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
        if ($element -eq $null) { return $false }
        $pattern = $element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
        $pattern.Invoke()
        return $true
    } catch {
        Write-Host ('ui automation failed: ' + $_.Exception.Message)
        return $false
    }
}

# The home-restore confirm dialog is a separate top-level window; the main-window handle used
# by Invoke-UiElement may not contain it. Walk every top-level window the process owns.
function Invoke-UiElementAnyWindow([int]$processId, [string]$automationId) {
    try {
        Add-Type -AssemblyName UIAutomationClient
        Add-Type -AssemblyName UIAutomationTypes
        $condition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $automationId)
        $root = [System.Windows.Automation.AutomationElement]::RootElement
        for ($i = 0; $i -lt 40; $i++) {
            $windows = $root.FindAll([System.Windows.Automation.TreeScope]::Children,
                [System.Windows.Automation.Condition]::TrueCondition)
            foreach ($window in $windows) {
                try {
                    if ($window.Current.ProcessId -ne $processId) { continue }
                    $element = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
                    if ($element -eq $null) { continue }
                    $pattern = $element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
                    if ($pattern -ne $null) { $pattern.Invoke(); return $true }
                } catch { }
            }
            Start-Sleep -Milliseconds 250
        }
        return $false
    } catch {
        Write-Host ('ui automation (any window) failed: ' + $_.Exception.Message)
        return $false
    }
}

function Scroll-UiToBottom([int]$processId) {
    try {
        Add-Type -AssemblyName UIAutomationClient
        Add-Type -AssemblyName UIAutomationTypes
        Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class P3ScrollWin32 {
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
}
"@
        $proc = Get-Process -Id $processId
        $proc.Refresh()
        if ($proc.MainWindowHandle -eq [IntPtr]::Zero) { return $false }
        [P3ScrollWin32]::ShowWindow($proc.MainWindowHandle, 3) | Out-Null
        Start-Sleep -Milliseconds 400
        $root = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
        $all = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants,
            [System.Windows.Automation.Condition]::TrueCondition)
        foreach ($element in $all) {
            $pattern = $null
            try { $pattern = $element.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern) } catch { continue }
            if ($pattern -eq $null) { continue }
            if ($pattern.Current.VerticallyScrollable) {
                $pattern.SetScrollPercent([System.Windows.Automation.ScrollPattern]::NoScroll, 100)
                Start-Sleep -Milliseconds 400
                return $true
            }
        }
        return $false
    } catch {
        Write-Host ('ui scroll failed: ' + $_.Exception.Message)
        return $false
    }
}

function Test-UiElementVisible([int]$processId, [string]$automationId) {
    try {
        Add-Type -AssemblyName UIAutomationClient
        Add-Type -AssemblyName UIAutomationTypes
        $proc = Get-Process -Id $processId
        $proc.Refresh()
        if ($proc.MainWindowHandle -eq [IntPtr]::Zero) { return $false }
        $root = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
        $condition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $automationId)
        $element = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
        if ($element -eq $null) { return $false }
        return -not $element.Current.IsOffscreen
    } catch {
        return $false
    }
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

    Step 'osd selftest'
    # 屏显进程是 GUI 子系统，stdout 只有经 Start-Process 重定向才拿得到。
    $osdReport = Join-Path $staging 'p3-osd-selftest.txt'
    if (Test-Path $osdReport) { Remove-Item $osdReport -Force }
    $osdSelf = Start-Process -FilePath $osd -ArgumentList '--selftest' -NoNewWindow -RedirectStandardOutput $osdReport -Wait -PassThru
    $osdSelfText = ''
    if (Test-Path $osdReport) { $osdSelfText = Get-Content $osdReport -Raw }
    $osdPassCount = ([regex]::Matches($osdSelfText, '(?m)^PASS ')).Count
    if ($osdSelf.ExitCode -eq 0 -and $osdSelfText -match 'osd selftest: PASS' -and $osdPassCount -ge 20) {
        Pass ('osd selftest passed: ' + $osdPassCount + ' checks')
    }
    else {
        throw ('osd selftest failed: exit=' + $osdSelf.ExitCode + ', PASS count=' + $osdPassCount + ' (required >= 20), output: ' + $osdSelfText)
    }

    Step 'ui has no hardware write path'
    $refs = (& $inspector refs $ui) -join "`n"
    if ($refs -match 'NUCFix.Contracts' -or $refs -match 'System.ServiceModel') { Fail ('ui references a write-capable assembly: ' + $refs) }
    else { Pass 'ui references only WPF and framework assemblies' }

    Step 'baseline restore dry-run'
    $restoreDryRunText = (& $patcher restore --manifest $manifest --dry-run --stop-service 2>&1 | Out-String)
    $restoreDryRunExit = $LASTEXITCODE
    if ($restoreDryRunExit -eq 0) {
        Pass 'baseline restore dry-run passed'
    }
    else {
        throw ('baseline restore dry-run failed: exit=' + $restoreDryRunExit + ', output: ' + $restoreDryRunText)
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
    $patchText = @(& $patcher patch --in $live --to $staged --spec $spec 2>&1)
    $patchCode = $LASTEXITCODE
    $patchJoined = $patchText -join "`n"
    if ($patchCode -ne 0) { throw ("patch failed: " + $patchCode + ', output=' + $patchJoined) }
    if ($patchJoined -match '(?m)^sites\s*:\s*29\s*$' -and $patchJoined -match '(?m)^wallSites\s*:\s*8\s*$' -and
        $patchJoined -match '(?m)^gpuSites\s*:\s*19\s*$' -and $patchJoined -match '(?m)^fanSites\s*:\s*3\s*$') {
        Pass 'patch reports 29 catch, 8 cpu wall, 19 gpu wall and 3 fan curve sites'
    }
    else {
        throw ('patch site counts disagree with the spec: output=' + $patchJoined)
    }
    [System.IO.File]::Replace($staged, $live, [NullString]::Value)
    $patched = $true
    Start-Service -Name 'UniwillService'
    if (-not (Wait-ServiceState 'Running' 30)) { throw 'service did not start after patch' }
    $servicePid = (Get-Process -Name 'UniwillService').Id
    $startTime = Get-Date
    Pass ('patched binary installed, service pid=' + $servicePid)

    Step 'start core on the real backend'
    if (Test-Path $stateMain) { Remove-Item $stateMain -Force }
    $coreProc = Start-Process -FilePath $core -ArgumentList ('--console --state "' + $stateMain + '"') -RedirectStandardOutput $coreLog -WindowStyle Hidden -PassThru
    $coreSnap = Wait-CoreConnected 30
    if ($coreSnap -eq $null) { throw 'core did not connect to UniwillService' }
    Pass ('core connected pid=' + $coreSnap.servicePid)

    Step 'performance writes go through core and confirm by readback'
    Stop-OldConsole
    $perfBefore = (Get-Snap).snapshot
    $profileOriginals = @{}
    foreach ($profile in @($perfBefore.profiles)) {
        $profileOriginals[[string]$profile.index] = (Get-ProfileValue $perfBefore ([string]$profile.index))
    }
    # Hotkeys default on and keep the renderer resident, so the OSD lifecycle assertions need
    # them pinned off; the observed value is restored in finally.
    $script:hotkeyOriginal = Get-HotkeyFlag
    Set-HotkeyFlag 0
    $script:hotkeyPinned = $true
    $script:perfOriginals = @{
        profile = [string]$perfBefore.profile
        benchmarkMode = Normalize-Bool $perfBefore.benchmarkMode
        passiveCooling = Normalize-Bool $perfBefore.passiveCooling
        whisperMode = [string]$perfBefore.whisperMode
        whisperFps = [string]$perfBefore.whisperFps
        batteryMode = [string]$perfBefore.batteryMode
        batteryCharge = [string]$perfBefore.batteryCharge
        keyWinLock = Normalize-Bool $perfBefore.keyWinLock
        keyFnLock = Normalize-Bool $perfBefore.keyFnLock
        keyTouchpadLock = Normalize-Bool $perfBefore.keyTouchpadLock
        keyOsd = Normalize-Bool $perfBefore.keyOsd
        osdRunValue = Get-OsdRunValue
        osdProcessRunning = Get-OsdProcessRunning
        displayMode = [string]$perfBefore.displayMode
        displayModeManagement = Normalize-Bool $perfBefore.displayModeManagement
        keyboardLedsEnabled = Normalize-Bool $perfBefore.keyboardLedsEnabled
        keyboardColor = [string]$perfBefore.keyboardColor
        keyboardColorInput = Get-WarmPreimage ([string]$perfBefore.keyboardColor)
        keyboardBrightnessAc = [string]$perfBefore.keyboardBrightnessAc
        keyboardBrightnessDc = [string]$perfBefore.keyboardBrightnessDc
        keyboardIdleTimerAc = [string]$perfBefore.keyboardIdleTimerAc
        keyboardIdleTimerDc = [string]$perfBefore.keyboardIdleTimerDc
        lightbarColorAc = [string]$perfBefore.lightbarColorAc
        lightbarColorDc = [string]$perfBefore.lightbarColorDc
        lightbarEffectAc = [string]$perfBefore.lightbarEffectAc
        lightbarEffectDc = [string]$perfBefore.lightbarEffectDc
        lightbarBreathing = Normalize-Bool $perfBefore.lightbarBreathing
        lightbarIdleTimerAc = [string]$perfBefore.lightbarIdleTimerAc
        lightbarIdleTimerDc = [string]$perfBefore.lightbarIdleTimerDc
        powerWallBlob = Get-PowerWallBlob
        gpuPowerWallBlob = Get-GpuPowerWallBlob
        fanCurveBlob = Get-FanCurveBlob
        profiles = $profileOriginals
    }

    $profileTargets = @('Performance', 'Balanced', 'BatterySaver')
    $whisperTargets = @('Off', 'Quieter', 'Quiet', 'Balanced')
    $batteryTargets = @('AcMode', 'Custom', 'BestBattery')
    $batteryLevels = @('50', '60', '70', '80', '90', '100')
    if ($profileTargets -notcontains $script:perfOriginals.profile -or
        $whisperTargets -notcontains $script:perfOriginals.whisperMode -or
        $batteryTargets -notcontains $script:perfOriginals.batteryMode -or
        $batteryLevels -notcontains [string]$script:perfOriginals.batteryCharge -or
        $profileOriginals.Count -ne 3 -or
        -not $perfBefore.benchmarkModeKnown -or
        -not $perfBefore.passiveCoolingKnown -or
        -not $perfBefore.keyWinLockKnown -or
        -not $perfBefore.keyFnLockKnown -or
        -not $perfBefore.keyOsdKnown -or
        -not $perfBefore.displayModeKnown -or
        [string]::IsNullOrEmpty([string]$perfBefore.displayMode) -or
        -not $perfBefore.keyboardLedsEnabledKnown -or
        -not $perfBefore.keyboardColorKnown -or
        -not $perfBefore.keyboardBrightnessKnown -or
        -not $perfBefore.keyboardIdleTimerKnown -or
        ([string]$perfBefore.keyboardColor) -notmatch '^[0-9A-Fa-f]{6}$' -or
        [string]::IsNullOrEmpty([string]$script:perfOriginals.keyboardColorInput) -or
        [int]$perfBefore.keyboardBrightnessAc -lt 0 -or [int]$perfBefore.keyboardBrightnessAc -gt 100 -or
        [int]$perfBefore.keyboardBrightnessDc -lt 0 -or [int]$perfBefore.keyboardBrightnessDc -gt 100 -or
        [int]$perfBefore.keyboardIdleTimerAc -lt 0 -or [int]$perfBefore.keyboardIdleTimerAc -gt 86400 -or
        [int]$perfBefore.keyboardIdleTimerDc -lt 0 -or [int]$perfBefore.keyboardIdleTimerDc -gt 86400 -or
        -not $perfBefore.lightbarProfileKnown -or
        -not $perfBefore.lightbarIdleTimerKnown -or
        ([string]$perfBefore.lightbarColorAc) -notmatch '^\d{1,3}\|\d{1,3}\|\d{1,3}$' -or
        ([string]$perfBefore.lightbarColorDc) -notmatch '^\d{1,3}\|\d{1,3}\|\d{1,3}$' -or
        (@('Monocolor', 'Rainbow') -notcontains [string]$perfBefore.lightbarEffectAc) -or
        (@('Monocolor', 'Rainbow') -notcontains [string]$perfBefore.lightbarEffectDc) -or
        [int]$perfBefore.lightbarIdleTimerAc -lt 0 -or [int]$perfBefore.lightbarIdleTimerAc -gt 18000 -or
        [int]$perfBefore.lightbarIdleTimerDc -lt 0 -or [int]$perfBefore.lightbarIdleTimerDc -gt 18000) {
        $colorInputCheck = [string]$script:perfOriginals.keyboardColorInput
        $script:perfOriginals = $null
        throw ('performance originals are unknown or the warm color has no preimage: color=' +
            [string]$perfBefore.keyboardColor + ' input=' + $colorInputCheck)
    }
    Pass ('performance originals: profile=' + $script:perfOriginals.profile +
        ' benchmark=' + $script:perfOriginals.benchmarkMode +
        ' passive=' + $script:perfOriginals.passiveCooling +
        ' whisper=' + $script:perfOriginals.whisperMode + '/' + $script:perfOriginals.whisperFps +
        ' battery=' + $script:perfOriginals.batteryMode + '/' + $script:perfOriginals.batteryCharge +
        ' keys=' + $script:perfOriginals.keyWinLock + '/' + $script:perfOriginals.keyFnLock +
        ' osd=' + $script:perfOriginals.keyOsd +
        ' display=' + $script:perfOriginals.displayMode +
        ' lighting=' + $script:perfOriginals.keyboardLedsEnabled + '/' + $script:perfOriginals.keyboardColor +
        '/' + $script:perfOriginals.keyboardBrightnessAc + '/' + $script:perfOriginals.keyboardBrightnessDc +
        ' idle=' + $script:perfOriginals.keyboardIdleTimerAc + '/' + $script:perfOriginals.keyboardIdleTimerDc +
        ' colorInput=' + $script:perfOriginals.keyboardColorInput +
        ' lightbar=' + $script:perfOriginals.lightbarColorAc + '/' + $script:perfOriginals.lightbarColorDc +
        '/' + $script:perfOriginals.lightbarEffectAc + '/' + $script:perfOriginals.lightbarEffectDc +
        '/' + $script:perfOriginals.lightbarBreathing +
        ' lbIdle=' + $script:perfOriginals.lightbarIdleTimerAc + '/' + $script:perfOriginals.lightbarIdleTimerDc)

    $profileIndex = [Array]::IndexOf($profileTargets, $script:perfOriginals.profile)
    $nextProfile = $profileTargets[($profileIndex + 1) % $profileTargets.Count]
    $nextProfile2 = $profileTargets[($profileIndex + 2) % $profileTargets.Count]
    $pcTarget = 'Balanced|2|2|2|2'
    $altPcTarget = 'Balanced|2|1|2|1'
    if ([string]$script:perfOriginals.profiles['Balanced'] -eq $pcTarget) {
        $pcTarget = 'Balanced|2|1|2|1'
        $altPcTarget = 'Balanced|2|2|2|2'
    }
    $keyWinTarget = 'true'
    if ([string]$script:perfOriginals.keyWinLock -eq 'true') { $keyWinTarget = 'false' }
    $keyFnTarget = 'true'
    if ([string]$script:perfOriginals.keyFnLock -eq 'true') { $keyFnTarget = 'false' }
    $keyOsdTarget = 'true'
    if ([string]$script:perfOriginals.keyOsd -eq 'true') { $keyOsdTarget = 'false' }

    $lightColorTarget = '00FF00'
    if ([string]$script:perfOriginals.keyboardColor -eq '00FF00') { $lightColorTarget = '0000FF' }
    $lightAcTarget = 41
    if ([int]$script:perfOriginals.keyboardBrightnessAc -eq 41) { $lightAcTarget = 35 }
    $lightDcTarget = 61
    if ([int]$script:perfOriginals.keyboardBrightnessDc -eq 61) { $lightDcTarget = 55 }
    $idleAcTarget = 300
    if ([int]$script:perfOriginals.keyboardIdleTimerAc -eq 300) { $idleAcTarget = 1800 }
    $idleDcTarget = 60
    if ([int]$script:perfOriginals.keyboardIdleTimerDc -eq 60) { $idleDcTarget = 30 }
    $warmColorTarget = 'FFA500'
    if ([string]$script:perfOriginals.keyboardColor -eq 'FFA500') { $warmColorTarget = 'FFA600' }
    $warmColorExpected = Get-WarmProjection $warmColorTarget
    if ($warmColorExpected -eq $null) { throw 'warm color projection helper failed' }

    $lbAcTarget = '100|0|0'
    if ([string]$script:perfOriginals.lightbarColorAc -eq '100|0|0') { $lbAcTarget = '0|100|0' }
    $lbDcTarget = '0|0|100'
    if ([string]$script:perfOriginals.lightbarColorDc -eq '0|0|100') { $lbDcTarget = '0|100|0' }
    $lbEffectAcTarget = 'Rainbow'
    if ([string]$script:perfOriginals.lightbarEffectAc -eq 'Rainbow') { $lbEffectAcTarget = 'Monocolor' }
    $lbEffectDcTarget = 'Rainbow'
    if ([string]$script:perfOriginals.lightbarEffectDc -eq 'Rainbow') { $lbEffectDcTarget = 'Monocolor' }
    $lbAcPreserveTarget = '0|0|100'
    if ($lbAcTarget -eq $lbAcPreserveTarget) { $lbAcPreserveTarget = '100|0|0' }
    if ($lbDcTarget -eq $lbAcPreserveTarget) { $lbAcPreserveTarget = '0|100|0' }
    $lbBreathingTarget = 'true'
    if ([string]$script:perfOriginals.lightbarBreathing -eq 'true') { $lbBreathingTarget = 'false' }
    $lbIdleAcTarget = 300
    if ([int]$script:perfOriginals.lightbarIdleTimerAc -eq 300) { $lbIdleAcTarget = 1800 }
    $lbIdleDcTarget = 60
    if ([int]$script:perfOriginals.lightbarIdleTimerDc -eq 60) { $lbIdleDcTarget = 30 }

    try {
        Step 'core writes new items and enforces benchmark exclusion'
        $response = Invoke-PerfSet profile $nextProfile
        if ([string]$response.observed -ne $nextProfile -or (Get-LiveValue (Get-Snap).snapshot 'profile') -ne $nextProfile) {
            throw ('profile write did not reach ' + $nextProfile)
        }
        Pass ('profile=' + $nextProfile + ' confirmed')

        $response = Invoke-PerfSet profileConfig $pcTarget
        if ([string]$response.observed -ne $pcTarget) { throw ('profileConfig observed ' + [string]$response.observed + ' != ' + $pcTarget) }
        if ((Get-ProfileValue (Get-Snap).snapshot 'Balanced') -ne $pcTarget) { throw 'profileConfig did not update the Balanced table' }
        Pass ('profileConfig=' + $pcTarget + ' confirmed')

        Step 'core commits per-mode power walls'
        $wallDefaultSnap = (Get-Snap).snapshot
        $wallExpectedDefaults = @{ Performance = '65|90'; Balanced = '45|65'; BatterySaver = '30|60'; Benchmark = '100|110' }
        $wallDefaultRows = @($wallDefaultSnap.cpuPowerDefaults)
        if ($wallDefaultRows.Count -ne 4) { throw ('power wall default rows ' + $wallDefaultRows.Count + ' != 4') }
        foreach ($row in $wallDefaultRows) {
            $rowMode = [string]$row.mode
            $rowPair = '' + [int]$row.pl1 + '|' + [int]$row.pl2
            if (-not $wallExpectedDefaults.ContainsKey($rowMode) -or $wallExpectedDefaults[$rowMode] -ne $rowPair) {
                throw ('power wall default ' + $rowMode + '=' + $rowPair + ' is not the measured factory pair')
            }
        }
        Pass 'core reports the four measured factory wall pairs'

        $wallRejects = @(
            'BatterySaver|60|45', 'BatterySaver|14|60', 'BatterySaver|101|110',
            'BatterySaver|30|111', 'BatterySaver|30|14', 'BatterySaver|abc|60',
            'BatterySaver|30', 'BatterySaver|30|60|1', 'Whisper|30|60', 'batterySaver|30|60')
        $wallBad = @()
        foreach ($case in $wallRejects) {
            try { $null = Invoke-PerfSetExpectError cpuPower $case ('invalid value: ' + $case) }
            catch { $wallBad += $_.Exception.Message }
        }
        if ($wallBad.Count -ne 0) { throw ('power wall canonicalization: ' + ($wallBad -join '; ')) }
        Pass 'power wall rejects pl2 below pl1, out-of-range, non-integer, wrong arity and unknown modes'

        # Commit a non-active row first: the other three pairs must survive byte for byte.
        $wallBefore = Get-PowerWallBlob
        $response = Invoke-PerfSet cpuPower 'BatterySaver|35|65'
        if ([string]$response.observed -ne 'BatterySaver|35|65') {
            throw ('cpuPower observed ' + [string]$response.observed + ' != BatterySaver|35|65')
        }
        $wallAfter = Get-PowerWallBlob
        if ($wallAfter -eq $null) { throw 'cpuPower commit did not create the eight-byte blob' }
        # The set reply carries a snapshot, and the UI renders it right after the write. If the
        # commit does not land in the cache here, the page snaps back to the pre-write pair.
        if ((Get-PowerWallValue $response.snapshot 'BatterySaver') -eq 'BatterySaver|35|65') {
            Pass 'the cpuPower set reply already carries the committed pair'
        }
        else {
            Fail ('cpuPower set reply snapshot: ' + (Get-PowerWallValue $response.snapshot 'BatterySaver') +
                ' expected=BatterySaver|35|65')
        }
        $wallSeed = $wallBefore
        if ($wallSeed -eq $null) { $wallSeed = [byte[]]@(65, 90, 45, 65, 30, 60, 100, 110) }
        $wallExpectedBytes = [byte[]]$wallSeed.Clone()
        $wallExpectedBytes[4] = 35
        $wallExpectedBytes[5] = 65
        if ((Format-PowerWallBlob $wallAfter) -ne (Format-PowerWallBlob $wallExpectedBytes)) {
            throw ('cpuPower blob ' + (Format-PowerWallBlob $wallAfter) + ' != ' + (Format-PowerWallBlob $wallExpectedBytes))
        }
        # status serves the cached snapshot; only a refresh request re-reads the blob, which
        # is what the UI does on its own tick.
        $wallReadBack = $null
        for ($i = 0; $i -lt 5; $i++) {
            Invoke-CoreRefresh
            $wallSample = (Get-Snap).snapshot
            if ((Get-PowerWallValue $wallSample 'BatterySaver') -eq 'BatterySaver|35|65') { $wallReadBack = $wallSample; break }
            Start-Sleep -Milliseconds 300
        }
        if ($wallReadBack -eq $null) {
            $wallDiag = (Get-Snap).snapshot
            throw ('cpuPower readback did not reach the snapshot: known=' + [string]$wallDiag.cpuPowerKnown +
                ' rows=' + @($wallDiag.cpuPower).Count + ' json=' + ($wallDiag.cpuPower | ConvertTo-Json -Compress) +
                ' blob=' + (Format-PowerWallBlob (Get-PowerWallBlob)))
        }
        Pass 'cpuPower commits one pair, leaves the other three untouched and reads back from the registry'

        $wallActive = [string](Get-Snap).snapshot.profile
        $wallActiveTarget = $wallActive + '|40|70'
        $response = Invoke-PerfSet cpuPower $wallActiveTarget
        if ([string]$response.observed -ne $wallActiveTarget) {
            throw ('active-row cpuPower observed ' + [string]$response.observed)
        }
        if ([string](Get-Snap).snapshot.profile -ne $wallActive) {
            throw 'the cpuPower re-apply changed the active profile'
        }
        Pass ('cpuPower re-applies the active path ' + $wallActive + ' without switching profiles')

        Step 'core commits per-mode gpu power walls'
        $gpuDefaultSnap = (Get-Snap).snapshot
        $gpuExpectedDefaults = @{ Performance = '25|20'; Balanced = '0|20'; BatterySaver = '0|0'; Benchmark = '45|20' }
        $gpuDefaultRows = @($gpuDefaultSnap.gpuPowerDefaults)
        if ($gpuDefaultRows.Count -ne 4) { throw ('gpu wall default rows ' + $gpuDefaultRows.Count + ' != 4') }
        foreach ($row in $gpuDefaultRows) {
            $rowMode = [string]$row.mode
            $rowPair = '' + [int]$row.tgp + '|' + [int]$row.db
            if (-not $gpuExpectedDefaults.ContainsKey($rowMode) -or $gpuExpectedDefaults[$rowMode] -ne $rowPair) {
                throw ('gpu wall default ' + $rowMode + '=' + $rowPair + ' is not the measured factory pair')
            }
        }
        Pass 'core reports the four measured factory GPU offsets'

        $gpuRejects = @(
            'BatterySaver|46|20', 'BatterySaver|25|21', 'BatterySaver|-1|10', 'BatterySaver|25|-1',
            'BatterySaver|abc|10', 'BatterySaver|25', 'BatterySaver|25|10|1', 'Whisper|25|20', 'batterySaver|25|20')
        $gpuBad = @()
        foreach ($case in $gpuRejects) {
            try { $null = Invoke-PerfSetExpectError gpuPower $case ('invalid value: ' + $case) }
            catch { $gpuBad += $_.Exception.Message }
        }
        if ($gpuBad.Count -ne 0) { throw ('gpu wall canonicalization: ' + ($gpuBad -join '; ')) }
        Pass 'gpu wall rejects out-of-range offsets, non-integer, wrong arity and unknown modes'

        # 0 is the vendor's own disabled encoding, so it must be accepted, not treated as missing.
        $response = Invoke-PerfSet gpuPower 'BatterySaver|0|0'
        if ([string]$response.observed -ne 'BatterySaver|0|0') {
            throw ('gpuPower zero observed ' + [string]$response.observed)
        }
        Pass 'gpu wall accepts 0/0 as the disabled setting'

        $gpuBefore = Get-GpuPowerWallBlob
        $cpuBeforeGpu = Get-PowerWallBlob
        $response = Invoke-PerfSet gpuPower 'Balanced|20|10'
        if ([string]$response.observed -ne 'Balanced|20|10') {
            throw ('gpuPower observed ' + [string]$response.observed + ' != Balanced|20|10')
        }
        $gpuAfter = Get-GpuPowerWallBlob
        if ($gpuAfter -eq $null) { throw 'gpuPower commit did not create the eight-byte blob' }
        if ((Get-GpuPowerWallValue $response.snapshot 'Balanced') -eq 'Balanced|20|10') {
            Pass 'the gpuPower set reply already carries the committed pair'
        }
        else {
            Fail ('gpuPower set reply snapshot: ' + (Get-GpuPowerWallValue $response.snapshot 'Balanced') +
                ' expected=Balanced|20|10')
        }
        $gpuSeed = $gpuBefore
        if ($gpuSeed -eq $null) { $gpuSeed = [byte[]]@(25, 20, 0, 20, 0, 0, 45, 20) }
        $gpuExpectedBytes = [byte[]]$gpuSeed.Clone()
        $gpuExpectedBytes[2] = 20
        $gpuExpectedBytes[3] = 10
        if ((Format-PowerWallBlob $gpuAfter) -ne (Format-PowerWallBlob $gpuExpectedBytes)) {
            throw ('gpuPower blob ' + (Format-PowerWallBlob $gpuAfter) + ' != ' + (Format-PowerWallBlob $gpuExpectedBytes))
        }
        # Both blobs live under one key; a GPU commit must not disturb the CPU value.
        if ((Format-PowerWallBlob (Get-PowerWallBlob)) -ne (Format-PowerWallBlob $cpuBeforeGpu)) {
            throw 'the gpuPower commit disturbed the CPU wall blob under the same key'
        }
        Pass 'a gpuPower commit leaves the CPU blob under the same key untouched'

        $gpuReadBack = $null
        for ($i = 0; $i -lt 5; $i++) {
            Invoke-CoreRefresh
            $gpuSample = (Get-Snap).snapshot
            if ((Get-GpuPowerWallValue $gpuSample 'Balanced') -eq 'Balanced|20|10') { $gpuReadBack = $gpuSample; break }
            Start-Sleep -Milliseconds 300
        }
        if ($gpuReadBack -eq $null) {
            $gpuDiag = (Get-Snap).snapshot
            throw ('gpuPower readback did not reach the snapshot: known=' + [string]$gpuDiag.gpuPowerKnown +
                ' rows=' + @($gpuDiag.gpuPower).Count + ' blob=' + (Format-PowerWallBlob (Get-GpuPowerWallBlob)))
        }
        Pass 'gpuPower commits one pair, leaves the other three untouched and reads back from the registry'

        $gpuActive = [string](Get-Snap).snapshot.profile
        $gpuActiveTarget = $gpuActive + '|30|15'
        $response = Invoke-PerfSet gpuPower $gpuActiveTarget
        if ([string]$response.observed -ne $gpuActiveTarget) {
            throw ('active-row gpuPower observed ' + [string]$response.observed)
        }
        if ([string](Get-Snap).snapshot.profile -ne $gpuActive) {
            throw 'the gpuPower re-apply changed the active profile'
        }
        Pass ('gpuPower re-applies the active path ' + $gpuActive + ' without switching profiles')

        Step 'core writes a fan mode on a non-active profile'
        $fanIndex = 'Performance'
        if ([string]$script:perfOriginals.profile -eq 'Performance') { $fanIndex = 'BatterySaver' }
        $fanOriginal = [string]$script:perfOriginals.profiles[$fanIndex]
        $fanParts = $fanOriginal.Split('|')
        if ($fanParts.Count -ne 5) { throw ('fan profile original is malformed: ' + $fanOriginal) }
        $fanTarget = 2
        if ([int]$fanParts[2] -eq 2) { $fanTarget = 1 }
        $fanValue = $fanParts[0] + '|' + $fanParts[1] + '|' + $fanTarget + '|' + $fanParts[3] + '|' + $fanParts[4]
        $fanBeforeSnap = (Get-Snap).snapshot
        $fanActiveBefore = [string]$fanBeforeSnap.profile
        $fanRpmBefore = Get-FanRpm $fanBeforeSnap
        if ($fanRpmBefore -lt 0) { throw 'fan rpm metric is missing before the fan mode write' }
        $response = Invoke-PerfSet profileConfig $fanValue
        if ([string]$response.observed -ne $fanValue) { throw ('fan mode observed ' + [string]$response.observed + ' != ' + $fanValue) }
        $fanSnap = (Get-Snap).snapshot
        if ((Get-ProfileValue $fanSnap $fanIndex) -ne $fanValue) { throw 'fan mode did not update the target profile table' }
        if ([string]$fanSnap.profile -ne $fanActiveBefore) { throw 'fan mode write changed the active profile' }
        Pass ('fan mode ' + $fanIndex + ' ac=' + $fanTarget + ' confirmed with the active profile unchanged')
        $null = Invoke-PerfSet profileConfig $fanOriginal
        if ((Get-ProfileValue (Get-Snap).snapshot $fanIndex) -ne $fanOriginal) { throw 'fan mode restore failed' }
        Pass 'fan mode restored to the original table'

        Step 'core reads the vendor default fan curves'
        $curveSnap = (Get-Snap).snapshot
        if ((Normalize-Bool $curveSnap.fanCurveDefaultsKnown) -ne 'true') { throw 'fan curve defaults are not known' }
        $curveTables = @($curveSnap.fanCurveDefaults)
        if ($curveTables.Count -ne 12) { throw ('fan curve default table count ' + $curveTables.Count + ' != 12') }
        $curveBad = @()
        foreach ($table in $curveTables) {
            if (@($table.up).Count -ne 16 -or @($table.down).Count -ne 16 -or @($table.duty).Count -ne 16) {
                $curveBad += ([string]$table.mode + '/' + [string]$table.type + '/' + [string]$table.ac)
            }
        }
        if ($curveBad.Count -ne 0) { throw ('fan curve tables without sixteen points: ' + ($curveBad -join ', ')) }
        Pass 'vendor default fan curves: twelve tables of sixteen points'
        $curveFanRpm = Get-FanRpm $curveSnap
        if ($curveFanRpm -lt 0) { throw 'fan rpm metric is missing after the default curve read' }
        if ($fanRpmBefore -gt 0 -and $curveFanRpm -le 0) { throw 'fan stalled after the fan mode write and default curve read' }
        Pass ('fan rpm continuous across the fan write and default curve read: ' + $fanRpmBefore + ' -> ' + $curveFanRpm)

        Step 'core commits a fan curve table'
        if ((Normalize-Bool $curveSnap.fanCurveKnown) -ne 'true') { throw 'fan curve state is not known' }
        $curveMode = 2
        $curveType = 'Cpu'
        $curveBase = Get-FanCurveEntry $curveSnap 'fanCurveBaseline' $curveMode $curveType
        if ($curveBase -eq $null) { throw 'fan curve baseline for mode 2 Cpu is missing' }
        $curveRows = 0
        while ($curveRows -lt 16 -and [int]$curveBase.up[$curveRows] -ne 255) { $curveRows++ }
        if ($curveRows -lt 2) { throw ('fan curve baseline has too few points: ' + $curveRows) }
        $curveRow = -1
        $curveFloor = 0
        for ($i = 0; $i -lt $curveRows; $i++) {
            $f = [int]$curveBase.duty[$i]
            $floor = [int][Math]::Ceiling($f * 4 / 5)
            if ([int]$curveBase.up[$i] -ge 80) { $floor = $f }
            if ($f -lt 200 -and $floor -ge 1) { $curveRow = $i; $curveFloor = $floor; break }
        }
        if ($curveRow -lt 0) { throw 'no fan curve row with duty headroom' }
        $curveDuty = [Math]::Min($curveFloor + 40, 200)
        $curveTarget = Format-FanCurveText $curveBase @{ $curveRow = @{ duty = $curveDuty } }
        $response = Invoke-PerfSet fanCurve $curveTarget
        if ([string]$response.observed -ne $curveTarget) { throw ('fanCurve observed: ' + [string]$response.observed) }
        $curveSnap2 = (Get-Snap).snapshot
        if ((Get-FanCurveText $curveSnap2 'fanCurve' $curveMode $curveType) -ne $curveTarget) {
            throw ('fanCurve snapshot did not update: ' + (Get-FanCurveText $curveSnap2 'fanCurve' $curveMode $curveType))
        }
        $curveBlob = Get-FanCurveBlob
        if ($curveBlob -eq $null -or (($curveBlob[1] -band 4) -ne 4) -or
            [int]$curveBlob[2 + 2 * 48 + $curveRow * 3 + 2] -ne $curveDuty) {
            throw ('fanCurve blob: ' + (Format-FanCurveBlob $curveBlob))
        }
        Pass ('fanCurve row ' + $curveRow + ' duty ' + $curveDuty + ' confirmed, read back and pinned by the mode 2 CPU mask bit')
        $curveOthers = @()
        foreach ($m in @(1, 2, 3)) {
            foreach ($t in @('Cpu', 'Gpu')) {
                if ($m -eq $curveMode -and $t -eq $curveType) { continue }
                if ((Get-FanCurveText $curveSnap2 'fanCurve' $m $t) -ne (Get-FanCurveText $curveSnap 'fanCurve' $m $t)) {
                    $curveOthers += ([string]$m + '/' + $t)
                }
            }
        }
        if ($curveOthers.Count -ne 0) { throw ('fanCurve commit disturbed other tables: ' + ($curveOthers -join ', ')) }
        Pass 'a fanCurve commit leaves the other five tables untouched'

        Step 'fan curve safety rejections'
        $belowTarget = Format-FanCurveText $curveBase @{ $curveRow = @{ duty = $curveFloor - 1 } }
        $null = Invoke-PerfSetExpectError fanCurve $belowTarget ('row ' + $curveRow + ': duty must stay between ' + $curveFloor + ' and 200')
        Pass 'fanCurve rejects a duty below the factory floor'
        $badUpTarget = Format-FanCurveText $curveBase @{ 1 = @{ up = 40 } }
        $null = Invoke-PerfSetExpectError fanCurve $badUpTarget 'row 1: up thresholds must not decrease'
        Pass 'fanCurve rejects up thresholds that move later than the factory row'

        Step 'a foreign StopMonitoring kills the push and the watchdog restores it'
        # StopMonitoring is vendor-wide: any client calling it stops the push for every
        # subscriber, including this Core. The WCF channel stays healthy, so connected and
        # lastReadUtc both keep looking fine while every metric ages.
        $pushBefore = Get-Notifications
        Start-Sleep -Seconds 4
        $pushAlive = Get-Notifications
        if ($pushBefore -lt 0 -or $pushAlive -le $pushBefore) {
            Fail ('sysmon push is not flowing before the fault: ' + $pushBefore + ' -> ' + $pushAlive)
        }
        else {
            $repro = Join-Path $root 'tools\repro\ReproClient.exe'
            $stopOut = @(& $repro stopmon 2>&1)
            if ($LASTEXITCODE -ne 0) {
                Fail ('foreign stopmon failed: ' + ($stopOut -join ' '))
            }
            else {
                Start-Sleep -Seconds 4
                $frozen = Get-Notifications
                Start-Sleep -Seconds 4
                $stillFrozen = Get-Notifications
                if ($frozen -lt 0 -or $stillFrozen -ne $frozen) {
                    Fail ('the foreign StopMonitoring did not stop the push: ' + $frozen + ' -> ' + $stillFrozen)
                }
                else {
                    Pass ('foreign StopMonitoring froze the push at ' + $frozen + ' notifications')
                    $recovered = -1
                    for ($i = 0; $i -lt 20; $i++) {
                        Start-Sleep -Seconds 3
                        $recovered = Get-Notifications
                        if ($recovered -gt $frozen) { break }
                    }
                    if ($recovered -gt $frozen) {
                        Pass ('watchdog restored the push: ' + $frozen + ' -> ' + $recovered)
                    }
                    else {
                        Fail ('push stayed frozen after the watchdog window: ' + $frozen + ' -> ' + $recovered)
                    }
                    $watchLog = (Get-Content $coreLog -Raw)
                    if ($watchLog -match 'resubscribed ok=True' -and $watchLog -notmatch 'still silent after resubscribe') {
                        Pass 'a resubscribe on the live channel was enough; no session drop'
                    }
                    else {
                        Fail ('watchdog path: resubscribed=' + ($watchLog -match 'resubscribed ok=True') +
                            ' dropped=' + ($watchLog -match 'still silent after resubscribe'))
                    }
                    $pushSnap = (Get-Snap).snapshot
                    if ([long]$pushSnap.metrics.Cpu.ageMs -lt 10000) {
                        Pass 'metric ages are fresh again after the recovery'
                    }
                    else {
                        Fail ('cpu metric age after recovery: ' + [string]$pushSnap.metrics.Cpu.ageMs)
                    }
                }
            }
        }

        $null = Invoke-PerfSet whisperMode Balanced
        $response = Invoke-PerfSet whisperFps 45
        $whisperSnap = (Get-Snap).snapshot
        if ([string]$whisperSnap.whisperMode -ne 'Balanced' -or [string]$whisperSnap.whisperFps -ne '45') {
            throw 'whisper mode/fps did not reach Balanced/45'
        }
        Pass 'whisper mode and target frame rate confirmed'

        $null = Invoke-PerfSetExpectError benchmarkMode true 'whisper mode is on'
        Pass 'benchmark enable is rejected while whisper is on'

        $null = Invoke-PerfSetExpectError cpuPower 'BatterySaver|35|65' 'whisper mode is on'
        $null = Invoke-PerfSetExpectError cpuPower 'Benchmark|100|110' 'whisper mode is on'
        Pass 'power wall commits are rejected while whisper owns the EC pair'

        $null = Invoke-PerfSetExpectError gpuPower 'BatterySaver|20|10' 'whisper mode is on'
        $null = Invoke-PerfSetExpectError gpuPower 'Benchmark|45|20' 'whisper mode is on'
        Pass 'gpu wall commits are rejected while whisper force-zeroes the OC registers'

        $null = Invoke-PerfSet whisperMode Off
        $null = Invoke-PerfSet passiveCooling true
        $null = Invoke-PerfSetExpectError benchmarkMode true 'passive cooling is on'
        Pass 'benchmark enable is rejected while passive cooling is on'
        $null = Invoke-PerfSet passiveCooling false

        $null = Invoke-PerfSet benchmarkMode true
        $guardFailures = @()
        $guardCases = @(
            @('profile', $nextProfile2, 'benchmark mode is on'),
            @('passiveCooling', 'true', 'benchmark mode is on'),
            @('whisperMode', 'Balanced', 'benchmark mode is on'),
            @('whisperFps', '60', 'benchmark mode is on'),
            @('profileConfig', $altPcTarget, 'benchmark mode is on'),
            @('cpuPower', 'Performance|50|80', 'benchmark mode is on'),
            @('cpuPower', 'Balanced|50|80', 'benchmark mode is on'),
            @('cpuPower', 'BatterySaver|35|65', 'benchmark mode is on'),
            @('gpuPower', 'Performance|30|15', 'benchmark mode is on'),
            @('gpuPower', 'Balanced|20|10', 'benchmark mode is on'),
            @('gpuPower', 'BatterySaver|0|0', 'benchmark mode is on')
        )
        foreach ($case in $guardCases) {
            try { $null = Invoke-PerfSetExpectError $case[0] $case[1] $case[2] }
            catch { $guardFailures += $_.Exception.Message }
        }
        if ($guardFailures.Count -eq 0) { Pass 'benchmark mode guards profile, passive cooling, whisper, profile config and the three profile walls' }
        else { throw ('benchmark guards failed: ' + ($guardFailures -join '; ')) }
        $response = Invoke-PerfSet cpuPower 'Benchmark|95|105'
        if ([string]$response.observed -ne 'Benchmark|95|105') {
            throw ('benchmark-row cpuPower observed ' + [string]$response.observed)
        }
        if (-not (Get-Snap).snapshot.benchmarkMode) { throw 'the benchmark wall commit left benchmark mode' }
        Pass 'benchmark mode still accepts its own wall row and stays on'
        $response = Invoke-PerfSet gpuPower 'Benchmark|40|20'
        if ([string]$response.observed -ne 'Benchmark|40|20') {
            throw ('benchmark-row gpuPower observed ' + [string]$response.observed)
        }
        if (-not (Get-Snap).snapshot.benchmarkMode) { throw 'the benchmark GPU wall commit left benchmark mode' }
        Pass 'benchmark mode still accepts its own GPU wall row and stays on'
        $null = Invoke-PerfSet benchmarkMode false

        $null = Invoke-PerfSetExpectError batteryChargeLimit 80 'battery mode is not custom'
        Pass 'custom charge limit is rejected outside custom mode'
        $null = Invoke-PerfSet batteryMode Custom
        $null = Invoke-PerfSet batteryChargeLimit 90
        $batterySnap = (Get-Snap).snapshot
        if ([string]$batterySnap.batteryMode -ne 'Custom' -or [string]$batterySnap.batteryCharge -ne '90') {
            throw 'custom battery limit did not reach Custom/90'
        }
        $null = Invoke-PerfSet batteryMode AcMode
        $batterySnap = (Get-Snap).snapshot
        if ([string]$batterySnap.batteryMode -ne 'AcMode' -or [string]$batterySnap.batteryCharge -ne '90') {
            throw 'AcMode did not preserve the stored custom limit'
        }
        $null = Invoke-PerfSetExpectError batteryChargeLimit 80 'battery mode is not custom'
        Pass 'battery mode writes mode only and preserves the stored custom limit'

        $response = Invoke-PerfSet keyWinLock $keyWinTarget
        # The core measures the same-key gap from the apply call, so start the interval clock as soon
        # as the first write is confirmed and stop it after the writeback is confirmed.
        $keyWinTimer = [Diagnostics.Stopwatch]::StartNew()
        if ([string]$response.observed -ne $keyWinTarget -or (Get-LiveValue (Get-Snap).snapshot 'keyWinLock') -ne $keyWinTarget) {
            throw ('keyWinLock write did not reach ' + $keyWinTarget)
        }
        $response = Invoke-PerfSet keyFnLock $keyFnTarget
        if ([string]$response.observed -ne $keyFnTarget -or (Get-LiveValue (Get-Snap).snapshot 'keyFnLock') -ne $keyFnTarget) {
            throw ('keyFnLock write did not reach ' + $keyFnTarget)
        }
        Pass ('key locks confirmed by readback: keyWinLock=' + $keyWinTarget + ' keyFnLock=' + $keyFnTarget)

        $stateText = [System.IO.File]::ReadAllText($stateMain, [System.Text.Encoding]::UTF8)
        $stateFile = $stateText | ConvertFrom-Json
        $stateItems = @{}
        foreach ($stateEntry in @($stateFile.items)) {
            if ($stateEntry -ne $null) { $stateItems[[string]$stateEntry.key] = [string]$stateEntry.value }
        }
        if (-not $stateItems.ContainsKey('keyWinLock') -or $stateItems['keyWinLock'] -ne $keyWinTarget -or
            -not $stateItems.ContainsKey('keyFnLock') -or $stateItems['keyFnLock'] -ne $keyFnTarget) {
            throw ('desired state file is missing the confirmed key locks: ' + ($stateItems.Keys -join ','))
        }
        Pass 'confirmed key locks are persisted in the desired state file'

        $sw = [Diagnostics.Stopwatch]::StartNew()
        $response = Invoke-PerfSet keyWinLock ([string]$script:perfOriginals.keyWinLock)
        $keyWinWriteBackMs = [int]$sw.ElapsedMilliseconds
        $keyWinIntervalMs = [int]$keyWinTimer.ElapsedMilliseconds
        if ([string]$response.observed -ne [string]$script:perfOriginals.keyWinLock -or
            (Get-LiveValue (Get-Snap).snapshot 'keyWinLock') -ne [string]$script:perfOriginals.keyWinLock) {
            throw 'keyWinLock writeback did not restore the original value'
        }
        # The invariant is the interval between the two applies, not the writeback call's own
        # duration: that duration is 1000 ms minus whatever the intervening work consumed, so it
        # drifts with unrelated timing. The interval is 1000 ms plus the writeback's own work.
        if ($keyWinIntervalMs -lt 1000) {
            throw ('keyWinLock applies were only ' + $keyWinIntervalMs + ' ms apart; the same-key gap was not enforced')
        }
        $response = Invoke-PerfSet keyFnLock ([string]$script:perfOriginals.keyFnLock)
        if ([string]$response.observed -ne [string]$script:perfOriginals.keyFnLock -or
            (Get-LiveValue (Get-Snap).snapshot 'keyFnLock') -ne [string]$script:perfOriginals.keyFnLock) {
            throw 'keyFnLock writeback did not restore the original value'
        }
        Pass ('keyWinLock writeback completed ' + $keyWinIntervalMs + ' ms after the first write (write call ' + $keyWinWriteBackMs + ' ms); keyFnLock restored')

        # OSD is an event-source switch: on means the vendor reports codes, off means it stays
        # silent. The flag has no WCF getter, so the registry is the only independent readback.
        $null = Invoke-PerfSet keyOsd 'true'
        if ((Get-LiveValue (Get-Snap).snapshot 'keyOsd') -ne 'true') { throw 'keyOsd write did not reach true' }
        $osdReg = Get-VendorOsdEnable
        if ($osdReg -eq $null -or [int]$osdReg -ne 1) {
            throw ('vendor OSD Enable did not persist 1: ' + [string]$osdReg)
        }
        $stateText = [System.IO.File]::ReadAllText($stateMain, [System.Text.Encoding]::UTF8)
        $stateFile = $stateText | ConvertFrom-Json
        $osdPersisted = $false
        foreach ($stateEntry in @($stateFile.items)) {
            if ($stateEntry -ne $null -and [string]$stateEntry.key -eq 'keyOsd' -and [string]$stateEntry.value -eq 'true') { $osdPersisted = $true }
        }
        if (-not $osdPersisted) { throw 'desired state file is missing the confirmed keyOsd' }

        $osdSeqBefore = [int](Get-Snap).snapshot.osdSeq
        $fnNow = Get-LiveValue (Get-Snap).snapshot 'keyFnLock'
        $fnFlip = 'true'
        if ($fnNow -eq 'true') { $fnFlip = 'false' }
        $null = Invoke-PerfSet keyFnLock $fnFlip
        $osdAfterOn = (Get-Snap).snapshot
        if ([int]$osdAfterOn.osdSeq -le $osdSeqBefore -or [string]$osdAfterOn.osdType -ne 'FnLock') {
            throw ('an enabled OSD did not report the FnLock code: seq=' + [string]$osdAfterOn.osdSeq +
                ' before=' + $osdSeqBefore + ' type=' + [string]$osdAfterOn.osdType)
        }
        $null = Invoke-PerfSet keyFnLock $fnNow
        Pass ('keyOsd on persists Enable=1, lands in the state file and reports codes: seq=' +
            [string]$osdAfterOn.osdSeq + ' type=' + [string]$osdAfterOn.osdType +
            ' status=' + [string]$osdAfterOn.osdStatus)

        $null = Invoke-PerfSet keyOsd 'false'
        if ((Get-LiveValue (Get-Snap).snapshot 'keyOsd') -ne 'false') { throw 'keyOsd write did not reach false' }
        $osdReg = Get-VendorOsdEnable
        if ($osdReg -eq $null -or [int]$osdReg -ne 0) {
            throw ('vendor OSD Enable did not persist 0: ' + [string]$osdReg)
        }
        $osdSeqOff = [int](Get-Snap).snapshot.osdSeq
        $null = Invoke-PerfSet keyFnLock $fnFlip
        $osdAfterOff = (Get-Snap).snapshot
        if ([int]$osdAfterOff.osdSeq -ne $osdSeqOff) {
            throw ('a disabled OSD still reported a code: seq=' + [string]$osdAfterOff.osdSeq + ' before=' + $osdSeqOff)
        }
        $null = Invoke-PerfSet keyFnLock $fnNow
        Pass 'keyOsd off persists Enable=0 and suppresses codes'

        $null = Invoke-PerfSet keyOsd ([string]$script:perfOriginals.keyOsd)
        if ((Get-LiveValue (Get-Snap).snapshot 'keyOsd') -ne [string]$script:perfOriginals.keyOsd) {
            throw 'keyOsd writeback did not restore the original value'
        }
        $osdExpected = 0
        if ([string]$script:perfOriginals.keyOsd -eq 'true') { $osdExpected = 1 }
        $osdReg = Get-VendorOsdEnable
        if ($osdReg -eq $null -or [int]$osdReg -ne $osdExpected) {
            throw ('keyOsd restore left Enable=' + [string]$osdReg + ' expected=' + $osdExpected)
        }
        Pass ('keyOsd restored to ' + [string]$script:perfOriginals.keyOsd)

        # The vendor color component is a managed rename pair. Blocking renames it and ends the
        # process; enabling only renames it back, because the service launches it at the next
        # start or session change. An enabled component must NOT have a process in this session.
        $consoleOriginal = Get-ConsoleState
        $consoleSha = Get-ConsoleOriginalSha
        if ($consoleSha -eq $null) { throw 'baseline manifest has no console rename pair entry' }
        if ($consoleOriginal.Hash -ne $consoleSha) {
            throw ('console bytes are not the vendor original before the gate: ' + [string]$consoleOriginal.Hash)
        }
        if ($consoleOriginal.EnabledPresent -eq $consoleOriginal.BlockedPresent) {
            throw 'console component is not in a definite rename state before the gate'
        }

        $null = Invoke-PerfSet vendorConsole 'false'
        if ((Get-LiveValue (Get-Snap).snapshot 'vendorConsole') -ne 'false') { throw 'vendorConsole write did not reach false' }
        $consoleBlocked = Get-ConsoleState
        if (-not $consoleBlocked.BlockedPresent -or $consoleBlocked.EnabledPresent) {
            throw 'blocking did not leave only the blocked name in place'
        }
        if ($consoleBlocked.Running) { throw 'blocking left the console process running' }
        if ($consoleBlocked.Hash -ne $consoleSha) { throw 'blocking changed the component bytes' }
        Pass 'vendorConsole blocked: only the blocked name in place, original bytes, no process'

        $null = Invoke-PerfSet vendorConsole 'true'
        if ((Get-LiveValue (Get-Snap).snapshot 'vendorConsole') -ne 'true') { throw 'vendorConsole write did not reach true' }
        $consoleEnabled = Get-ConsoleState
        if (-not $consoleEnabled.EnabledPresent -or $consoleEnabled.BlockedPresent) {
            throw 'enabling did not swap the rename pair'
        }
        if ($consoleEnabled.Hash -ne $consoleSha) { throw 'enabling changed the component bytes' }
        if ($consoleEnabled.Running) {
            throw 'enabling produced a process in this session; the service must wait for the next logon'
        }
        $consoleSnap = (Get-Snap).snapshot
        if ((Normalize-Bool $consoleSnap.vendorConsoleKnown) -ne 'true') { throw 'vendorConsole is not known after enabling' }
        if ((Normalize-Bool $consoleSnap.vendorConsoleRunning) -ne 'false') {
            throw 'snapshot claims a console process that does not exist'
        }
        $consoleStateText = [System.IO.File]::ReadAllText($stateMain, [System.Text.Encoding]::UTF8)
        if ($consoleStateText -match 'vendorConsole') {
            throw 'vendorConsole must not enter the desired state file: the file name is already persistent'
        }
        Pass 'vendorConsole enabled: names swapped, original bytes, still no process this session'

        $null = Invoke-PerfSet vendorConsole 'false'
        $consoleRestored = Get-ConsoleState
        if (-not $consoleRestored.BlockedPresent -or $consoleRestored.EnabledPresent -or $consoleRestored.Running) {
            throw 'the gate did not leave the console component blocked'
        }
        if ($consoleRestored.Hash -ne $consoleSha) { throw 'the gate left the console component with foreign bytes' }
        if ($consoleRestored.EnabledPresent -ne $consoleOriginal.EnabledPresent -or
            $consoleRestored.BlockedPresent -ne $consoleOriginal.BlockedPresent) {
            throw 'vendorConsole restore did not return to the starting rename state'
        }
        Pass 'vendorConsole restored to the starting blocked state'

        # The names can move behind Core's back (vendor relaunch at session change, an
        # external rename). The snapshot must follow with watch frames only, no set and no
        # refresh request; rename here and back, bytes never change.
        $consolePaths = Get-ConsolePaths
        Move-Item -LiteralPath $consolePaths.Blocked -Destination $consolePaths.Enabled
        $followed = $false
        $deadline = (Get-Date).AddSeconds(12)
        while ((Get-Date) -lt $deadline) {
            if ((Normalize-Bool (Get-Snap).snapshot.vendorConsoleEnabled) -eq 'true') { $followed = $true; break }
            Start-Sleep -Milliseconds 500
        }
        Move-Item -LiteralPath $consolePaths.Enabled -Destination $consolePaths.Blocked
        $returned = $false
        $deadline = (Get-Date).AddSeconds(12)
        while ((Get-Date) -lt $deadline) {
            if ((Normalize-Bool (Get-Snap).snapshot.vendorConsoleEnabled) -eq 'false') { $returned = $true; break }
            Start-Sleep -Milliseconds 500
        }
        if ($followed -and $returned) {
            Pass 'vendorConsole state follows an external rename without a refresh request'
        }
        else {
            Fail ('vendorConsole stale after external rename: followed=' + $followed + ' returned=' + $returned)
        }

        # The vendor service persists the display mode; change it and restore it before the pid check.
        # Keep this after the key lock writeback: the display write would otherwise eat the
        # remaining margin of the 700 ms same-key gap assertion above.
        $displayOriginal = [string]$script:perfOriginals.displayMode
        $displayTarget = ''
        foreach ($mode in @($perfBefore.displayModes)) {
            if ($mode -eq $null) { continue }
            $modeType = [string]$mode.type
            if ([string]::IsNullOrEmpty($modeType) -or $modeType -eq $displayOriginal) { continue }
            $displayTarget = $modeType
            break
        }
        if ([string]::IsNullOrEmpty($displayTarget)) {
            throw ('no alternate display mode is available; saved=' + ((@($perfBefore.displayModes) | ForEach-Object { [string]$_.type }) -join ','))
        }

        $response = Invoke-PerfSet displayMode $displayTarget
        $displaySnap = (Get-Snap).snapshot
        if ([string]$response.observed -ne $displayTarget -or (Get-LiveValue $displaySnap 'displayMode') -ne $displayTarget) {
            throw ('displayMode write did not reach ' + $displayTarget)
        }

        $stateText = [System.IO.File]::ReadAllText($stateMain, [System.Text.Encoding]::UTF8)
        $stateFile = $stateText | ConvertFrom-Json
        $stateItems = @{}
        foreach ($stateEntry in @($stateFile.items)) {
            if ($stateEntry -ne $null) { $stateItems[[string]$stateEntry.key] = [string]$stateEntry.value }
        }
        if (-not $stateItems.ContainsKey('displayMode') -or $stateItems['displayMode'] -ne $displayTarget) {
            throw ('desired state file is missing the confirmed display mode: ' + ($stateItems.Keys -join ','))
        }

        $response = Invoke-PerfSet displayMode $displayOriginal
        $displaySnap = (Get-Snap).snapshot
        if ([string]$response.observed -ne $displayOriginal -or (Get-LiveValue $displaySnap 'displayMode') -ne $displayOriginal) {
            throw ('displayMode writeback did not restore ' + $displayOriginal)
        }
        Pass ('display mode confirmed and restored: ' + $displayTarget + ' -> ' + $displayOriginal)

        # Display color editing is a read-modify-write on the vendor's saved table. Confirm
        # against both GetSavedDisplayModes and the vendor registry, and prove untouched modes
        # and the active mode are not disturbed.
        $colorOriginals = @{}
        foreach ($mode in @($perfBefore.displayModes)) {
            if ($mode -eq $null) { continue }
            $colorOriginals[[string]$mode.type] = (Format-DisplayConfig $mode)
        }
        if ($colorOriginals.Count -lt 1) { throw 'no saved display modes to edit' }
        $script:colorOriginals = $colorOriginals
        $managementOriginal = Get-DisplayManagement
        $activeMode = [string]$script:perfOriginals.displayMode

        # The isolation baseline advances with each confirmed edit: a mode written earlier in
        # this loop is expected to hold its new tuple, not the pre-loop original.
        $colorExpected = @{}
        foreach ($key in @($colorOriginals.Keys)) { $colorExpected[$key] = $colorOriginals[$key] }

        foreach ($typeName in @($colorOriginals.Keys)) {
            $target = $typeName + '|40|55|60|6000|120|130|140'
            $response = Invoke-PerfSet displayModeConfig $target
            if ([string]$response.observed -ne $target) {
                throw ('displayModeConfig write did not confirm for ' + $typeName + ': ' + [string]$response.observed)
            }
            $afterSnap = (Get-Snap).snapshot
            $after = Get-SavedMode $afterSnap $typeName
            if ($after -eq $null -or (Format-DisplayConfig $after) -ne $target) {
                throw ('saved table did not take the edit for ' + $typeName)
            }
            $reg = Get-DisplayColorRegistry ([int]$after.index)
            if ($reg -eq $null -or $reg.BrightnessAC -ne 40 -or $reg.BrightnessDC -ne 55 -or $reg.Contrast -ne 60 -or
                $reg.Temperature -ne 6000 -or $reg.Red -ne 120 -or $reg.Green -ne 130 -or $reg.Blue -ne 140) {
                throw ('vendor registry did not take the edit for ' + $typeName)
            }
            foreach ($otherName in @($colorExpected.Keys)) {
                if ($otherName -eq $typeName) { continue }
                $other = Get-SavedMode $afterSnap $otherName
                if ($other -eq $null -or (Format-DisplayConfig $other) -ne $colorExpected[$otherName]) {
                    throw ('editing ' + $typeName + ' disturbed ' + $otherName)
                }
            }
            if ($typeName -ne $activeMode -and [string]$afterSnap.displayMode -ne $activeMode) {
                throw ('editing a non-active mode changed the active mode: ' + [string]$afterSnap.displayMode)
            }
            $colorExpected[$typeName] = $target
            Pass ('displayModeConfig confirmed for ' + $typeName + ' in table and registry; other modes untouched')
        }

        # Recover must return every mode to the factory tuple recorded during recon.
        $factory = @{
            Standard = 'Standard|50|50|50|6500|128|128|128'
            Gaming   = 'Gaming|50|50|60|6500|100|90|110'
            Video    = 'Video|50|50|50|6500|111|120|115'
            Reading  = 'Reading|50|50|50|5000|128|128|128'
            Custom   = 'Custom|50|50|50|6500|128|128|128'
        }
        foreach ($typeName in @($colorOriginals.Keys)) {
            $response = Invoke-PerfSet displayModeRecover $typeName
            if ([string]$response.observed -ne $typeName) {
                throw ('displayModeRecover did not confirm for ' + $typeName)
            }
            $recovered = Get-SavedMode (Get-Snap).snapshot $typeName
            if ($recovered -eq $null -or (Format-DisplayConfig $recovered) -ne $factory[$typeName]) {
                throw ('recover did not return the factory tuple for ' + $typeName)
            }
        }
        Pass 'displayModeRecover returned every edited mode to its factory tuple'

        $managementTarget = 0
        if ($managementOriginal -eq 0) { $managementTarget = 1 }
        $mgmtValue = 'false'
        if ($managementTarget -eq 1) { $mgmtValue = 'true' }
        $null = Invoke-PerfSet displayModeManagement $mgmtValue
        $mgmtNow = Get-DisplayManagement
        if ($mgmtNow -eq $null -or $mgmtNow -ne $managementTarget) {
            throw ('ModeEnable did not follow the write: ' + [string]$mgmtNow)
        }
        if ((Get-LiveValue (Get-Snap).snapshot 'displayModeManagement') -ne $mgmtValue) {
            throw 'displayModeManagement live did not follow the write'
        }
        Pass ('displayModeManagement persists ModeEnable=' + $managementTarget)

        # An unknown mode name is rejected during canonicalization, before any vendor call;
        # "display mode not found" is the later guard for a known name missing from the saved
        # table. Either way the service must survive untouched.
        $null = Invoke-PerfSetExpectError displayModeConfig 'NoSuchMode|40|55|60|6000|120|130|140' 'invalid value: NoSuchMode|40|55|60|6000|120|130|140'
        $null = Invoke-PerfSetExpectError displayModeRecover 'NoSuchMode' 'invalid value: NoSuchMode'
        Pass 'unknown display mode names are rejected without touching the service'

        foreach ($typeName in @($colorOriginals.Keys)) {
            $null = Invoke-PerfSet displayModeConfig $colorOriginals[$typeName]
            $restoredMode = Get-SavedMode (Get-Snap).snapshot $typeName
            if ($restoredMode -eq $null -or (Format-DisplayConfig $restoredMode) -ne $colorOriginals[$typeName]) {
                throw ('display color restore failed for ' + $typeName)
            }
        }
        $mgmtRestore = 'false'
        if ($managementOriginal -eq 1) { $mgmtRestore = 'true' }
        $null = Invoke-PerfSet displayModeManagement $mgmtRestore
        if ((Get-DisplayManagement) -ne $managementOriginal) { throw 'ModeEnable restore failed' }
        Pass 'display colors and management restored to pre-test values'

        # Keyboard lighting: the switch, one color and both AC/DC brightness sides through
        # Core. The critical regression is the off state: writing profile values while the
        # keyboard is off must not change the vendor's Power switch (the original NSS reset).
        $lightEnabledOriginal = [string]$script:perfOriginals.keyboardLedsEnabled
        $lightColorOriginal = [string]$script:perfOriginals.keyboardColor
        $lightColorInputOriginal = [string]$script:perfOriginals.keyboardColorInput
        $lightAcOriginal = [string]$script:perfOriginals.keyboardBrightnessAc
        $lightDcOriginal = [string]$script:perfOriginals.keyboardBrightnessDc
        $idleAcOriginal = [string]$script:perfOriginals.keyboardIdleTimerAc
        $idleDcOriginal = [string]$script:perfOriginals.keyboardIdleTimerDc

        $response = Invoke-PerfSet keyboardLedsEnabled 'false'
        $lightSnap = (Get-Snap).snapshot
        $lightPower = Get-VendorPower
        if ([string]$response.observed -ne 'false' -or
            (Get-LiveValue $lightSnap 'keyboardLedsEnabled') -ne 'false' -or
            -not $lightSnap.keyboardLedsEnabledKnown -or
            $lightPower -eq $null -or [int]$lightPower -ne 0) {
            throw ('keyboard switch did not reach off: observed=' + [string]$response.observed +
                ' live=' + (Get-LiveValue $lightSnap 'keyboardLedsEnabled') +
                ' Power=' + [string]$lightPower)
        }
        Pass 'keyboard switch off confirmed by readback and vendor Power=0'

        $response = Invoke-PerfSet keyboardColor $lightColorTarget
        if ([string]$response.observed -ne $lightColorTarget -or
            (Get-LiveValue (Get-Snap).snapshot 'keyboardColor') -ne $lightColorTarget) {
            throw ('keyboard color did not reach ' + $lightColorTarget + ': ' + [string]$response.observed)
        }
        $response = Invoke-PerfSet keyboardBrightnessAc ([string]$lightAcTarget)
        if ([string]$response.observed -ne [string]$lightAcTarget) {
            throw ('keyboard AC brightness did not reach ' + [string]$lightAcTarget)
        }
        $response = Invoke-PerfSet keyboardBrightnessDc ([string]$lightDcTarget)
        if ([string]$response.observed -ne [string]$lightDcTarget) {
            throw ('keyboard DC brightness did not reach ' + [string]$lightDcTarget)
        }
        $response = Invoke-PerfSet keyboardIdleTimerAc ([string]$idleAcTarget)
        if ([string]$response.observed -ne [string]$idleAcTarget) {
            throw ('keyboard AC idle timer did not reach ' + [string]$idleAcTarget)
        }
        $response = Invoke-PerfSet keyboardIdleTimerDc ([string]$idleDcTarget)
        if ([string]$response.observed -ne [string]$idleDcTarget) {
            throw ('keyboard DC idle timer did not reach ' + [string]$idleDcTarget)
        }

        $lightSnap = (Get-Snap).snapshot
        $lightPower = Get-VendorPower
        if ((Get-LiveValue $lightSnap 'keyboardColor') -ne $lightColorTarget -or
            (Get-LiveValue $lightSnap 'keyboardBrightnessAc') -ne [string]$lightAcTarget -or
            (Get-LiveValue $lightSnap 'keyboardBrightnessDc') -ne [string]$lightDcTarget -or
            (Get-LiveValue $lightSnap 'keyboardIdleTimerAc') -ne [string]$idleAcTarget -or
            (Get-LiveValue $lightSnap 'keyboardIdleTimerDc') -ne [string]$idleDcTarget) {
            throw 'keyboard color/brightness/idle live values are wrong while off'
        }
        if ([int](Get-VendorTimer 'Timer_AC') -ne [int]$idleAcTarget -or
            [int](Get-VendorTimer 'Timer_DC') -ne [int]$idleDcTarget) {
            throw ('idle timer registry mismatch: ' + [string](Get-VendorTimer 'Timer_AC') + '/' + [string](Get-VendorTimer 'Timer_DC'))
        }
        if ($lightPower -eq $null -or [int]$lightPower -ne 0) {
            throw ('writing keyboard color/brightness/idle while off changed vendor Power to ' + [string]$lightPower)
        }
        Pass 'color, both brightness sides and idle timers apply while off without changing Power'

        $stateText = [System.IO.File]::ReadAllText($stateMain, [System.Text.Encoding]::UTF8)
        $stateFile = $stateText | ConvertFrom-Json
        $stateItems = @{}
        foreach ($stateEntry in @($stateFile.items)) {
            if ($stateEntry -ne $null) { $stateItems[[string]$stateEntry.key] = [string]$stateEntry.value }
        }
        if (-not $stateItems.ContainsKey('keyboardLedsEnabled') -or $stateItems['keyboardLedsEnabled'] -ne 'false' -or
            -not $stateItems.ContainsKey('keyboardColor') -or $stateItems['keyboardColor'] -ne $lightColorTarget -or
            -not $stateItems.ContainsKey('keyboardBrightnessAc') -or $stateItems['keyboardBrightnessAc'] -ne [string]$lightAcTarget -or
            -not $stateItems.ContainsKey('keyboardBrightnessDc') -or $stateItems['keyboardBrightnessDc'] -ne [string]$lightDcTarget -or
            -not $stateItems.ContainsKey('keyboardIdleTimerAc') -or $stateItems['keyboardIdleTimerAc'] -ne [string]$idleAcTarget -or
            -not $stateItems.ContainsKey('keyboardIdleTimerDc') -or $stateItems['keyboardIdleTimerDc'] -ne [string]$idleDcTarget) {
            throw ('desired state file is missing confirmed lighting values: ' + ($stateItems.Keys -join ','))
        }
        Pass 'confirmed lighting and idle values are persisted in the desired state file'

        $response = Invoke-PerfSet keyboardLedsEnabled 'true'
        $lightSnap = (Get-Snap).snapshot
        $lightPower = Get-VendorPower
        if ([string]$response.observed -ne 'true' -or
            (Get-LiveValue $lightSnap 'keyboardLedsEnabled') -ne 'true' -or
            $lightPower -eq $null -or [int]$lightPower -ne 1) {
            throw ('keyboard switch did not reach on: Power=' + [string]$lightPower)
        }
        if ((Get-LiveValue $lightSnap 'keyboardColor') -ne $lightColorTarget -or
            (Get-LiveValue $lightSnap 'keyboardBrightnessAc') -ne [string]$lightAcTarget -or
            (Get-LiveValue $lightSnap 'keyboardBrightnessDc') -ne [string]$lightDcTarget -or
            (Get-LiveValue $lightSnap 'keyboardIdleTimerAc') -ne [string]$idleAcTarget -or
            (Get-LiveValue $lightSnap 'keyboardIdleTimerDc') -ne [string]$idleDcTarget) {
            throw 'keyboard profile or idle timer did not survive the switch-on cycle'
        }
        Pass 'keyboard switch on confirmed; lighting and idle timers survive'

        # Respect the vendor's warm-color scaling: the request remains FFA500 even though
        # the profile stores FF7300, and sending it again must not dim it further.
        $null = Invoke-PerfSet keyboardColor $warmColorTarget
        $lightSnap = (Get-Snap).snapshot
        if ([string]$lightSnap.keyboardColor -ne $warmColorExpected -or
            [string]$lightSnap.desired.keyboardColor -ne $warmColorTarget -or
            [string]$lightSnap.lastWrite.observed -ne $warmColorExpected -or
            [string]$lightSnap.lastWrite.requested -ne $warmColorTarget) {
            throw ('warm color request=' + [string]$lightSnap.lastWrite.requested +
                ' requestedState=' + [string]$lightSnap.desired.keyboardColor +
                ' observed=' + [string]$lightSnap.lastWrite.observed +
                ' live=' + [string]$lightSnap.keyboardColor +
                ' expected=' + $warmColorTarget + '->' + $warmColorExpected)
        }
        $null = Invoke-PerfSet keyboardColor $warmColorTarget
        $lightSnap = (Get-Snap).snapshot
        if ([string]$lightSnap.keyboardColor -ne $warmColorExpected) {
            throw ('repeated warm color dimmed to ' + [string]$lightSnap.keyboardColor)
        }
        Pass ('warm color respected the vendor scale: ' + $warmColorTarget + ' -> ' + $warmColorExpected)

        # Lightbar: the main endpoint has no power operation, so "off" is the color 0|0|0
        # combined with Monocolor; Rainbow overrides a zero color. A single-side write must
        # leave the other side untouched, and a color write must preserve the side effect.
        $lbAcOriginal = [string]$script:perfOriginals.lightbarColorAc
        $lbDcOriginal = [string]$script:perfOriginals.lightbarColorDc
        $lbEffectAcOriginal = [string]$script:perfOriginals.lightbarEffectAc
        $lbEffectDcOriginal = [string]$script:perfOriginals.lightbarEffectDc
        $lbBreathingOriginal = [string]$script:perfOriginals.lightbarBreathing
        $lbIdleAcOriginal = [string]$script:perfOriginals.lightbarIdleTimerAc
        $lbIdleDcOriginal = [string]$script:perfOriginals.lightbarIdleTimerDc

        $response = Invoke-PerfSet lightbarColorAc $lbAcTarget
        $lbSnap = (Get-Snap).snapshot
        if ([string]$response.observed -ne $lbAcTarget -or
            (Get-LiveValue $lbSnap 'lightbarColorAc') -ne $lbAcTarget -or
            -not $lbSnap.lightbarProfileKnown -or
            [string]$lbSnap.lightbarEffectAc -ne $lbEffectAcOriginal -or
            (Get-LiveValue $lbSnap 'lightbarColorDc') -ne $lbDcOriginal -or
            [string]$lbSnap.lightbarEffectDc -ne $lbEffectDcOriginal) {
            throw ('lightbar AC color did not reach ' + $lbAcTarget + ' or disturbed the DC side/effect: ' + [string]$response.observed)
        }
        if ([string]$lbSnap.lightbarLastColorAc -ne $lbAcTarget -or
            [string]$lbSnap.lightbarLastEffectAc -ne $lbEffectAcOriginal) {
            throw ('lightbar switch memory did not record ' + $lbAcTarget + '/' + $lbEffectAcOriginal +
                ': ' + [string]$lbSnap.lightbarLastColorAc + '/' + [string]$lbSnap.lightbarLastEffectAc)
        }
        Pass ('lightbar AC color confirmed with effect ' + $lbEffectAcOriginal + '; the untouched DC side kept ' + $lbDcOriginal)

        $response = Invoke-PerfSet lightbarColorDc $lbDcTarget
        $lbSnap = (Get-Snap).snapshot
        if ([string]$response.observed -ne $lbDcTarget -or
            (Get-LiveValue $lbSnap 'lightbarColorAc') -ne $lbAcTarget -or
            [string]$lbSnap.lightbarEffectDc -ne $lbEffectDcOriginal) {
            throw ('lightbar DC color did not reach ' + $lbDcTarget + ' or disturbed the AC side/effect')
        }
        Pass 'lightbar DC color confirmed without disturbing the AC side or its effect'

        $response = Invoke-PerfSet lightbarEffectAc $lbEffectAcTarget
        $lbSnap = (Get-Snap).snapshot
        if ([string]$response.observed -ne $lbEffectAcTarget -or
            [string]$lbSnap.lightbarEffectAc -ne $lbEffectAcTarget -or
            (Get-LiveValue $lbSnap 'lightbarColorAc') -ne $lbAcTarget -or
            (Get-LiveValue $lbSnap 'lightbarColorDc') -ne $lbDcTarget -or
            [string]$lbSnap.lightbarEffectDc -ne $lbEffectDcOriginal) {
            throw ('lightbar AC effect did not reach ' + $lbEffectAcTarget + ' or disturbed the profile')
        }
        if ([string]$lbSnap.lightbarLastEffectAc -ne $lbEffectAcTarget) {
            throw ('lightbar last effect did not record ' + $lbEffectAcTarget + ': ' + [string]$lbSnap.lightbarLastEffectAc)
        }
        Pass ('lightbar AC effect=' + $lbEffectAcTarget + ' confirmed; colors and DC effect untouched')

        $null = Invoke-PerfSet lightbarColorAc $lbAcPreserveTarget
        $lbSnap = (Get-Snap).snapshot
        if ((Get-LiveValue $lbSnap 'lightbarColorAc') -ne $lbAcPreserveTarget -or
            [string]$lbSnap.lightbarEffectAc -ne $lbEffectAcTarget -or
            (Get-LiveValue $lbSnap 'lightbarColorDc') -ne $lbDcTarget) {
            throw ('color write did not preserve the AC rainbow effect: color=' +
                (Get-LiveValue $lbSnap 'lightbarColorAc') + ' effect=' + [string]$lbSnap.lightbarEffectAc)
        }
        $null = Invoke-PerfSet lightbarColorAc $lbAcTarget
        Pass 'a color write preserves the current side effect'

        $response = Invoke-PerfSet lightbarEffectDc $lbEffectDcTarget
        $lbSnap = (Get-Snap).snapshot
        if ([string]$response.observed -ne $lbEffectDcTarget -or
            [string]$lbSnap.lightbarEffectDc -ne $lbEffectDcTarget -or
            [string]$lbSnap.lightbarEffectAc -ne $lbEffectAcTarget -or
            (Get-LiveValue $lbSnap 'lightbarColorAc') -ne $lbAcTarget -or
            (Get-LiveValue $lbSnap 'lightbarColorDc') -ne $lbDcTarget) {
            throw ('lightbar DC effect did not reach ' + $lbEffectDcTarget + ' or disturbed the AC side')
        }
        Pass ('lightbar DC effect=' + $lbEffectDcTarget + ' confirmed with both colors intact')

        $response = Invoke-PerfSet lightbarBreathing $lbBreathingTarget
        $lbSnap = (Get-Snap).snapshot
        if ([string]$response.observed -ne $lbBreathingTarget -or
            (Get-LiveValue $lbSnap 'lightbarBreathing') -ne $lbBreathingTarget -or
            (Get-LiveValue $lbSnap 'lightbarColorAc') -ne $lbAcTarget -or
            (Get-LiveValue $lbSnap 'lightbarColorDc') -ne $lbDcTarget) {
            throw ('lightbar breathing did not reach ' + $lbBreathingTarget + ' or disturbed a color')
        }
        Pass 'lightbar breathing confirmed without disturbing either color'

        $response = Invoke-PerfSet lightbarIdleTimerAc ([string]$lbIdleAcTarget)
        if ([string]$response.observed -ne [string]$lbIdleAcTarget) {
            throw ('lightbar AC idle timer did not reach ' + [string]$lbIdleAcTarget)
        }
        $response = Invoke-PerfSet lightbarIdleTimerDc ([string]$lbIdleDcTarget)
        $lbSnap = (Get-Snap).snapshot
        if ([string]$response.observed -ne [string]$lbIdleDcTarget -or
            (Get-LiveValue $lbSnap 'lightbarIdleTimerAc') -ne [string]$lbIdleAcTarget -or
            -not $lbSnap.lightbarIdleTimerKnown) {
            throw 'lightbar idle timers did not reach both sides'
        }
        Pass ('lightbar idle timers confirmed: ' + [string]$lbIdleAcTarget + '/' + [string]$lbIdleDcTarget)

        $null = Invoke-PerfSet lightbarColorAc '0|0|0'
        $null = Invoke-PerfSet lightbarEffectAc 'Monocolor'
        $lbSnap = (Get-Snap).snapshot
        if ((Get-LiveValue $lbSnap 'lightbarColorAc') -ne '0|0|0' -or
            [string]$lbSnap.lightbarEffectAc -ne 'Monocolor' -or
            [string]$lbSnap.lightbarLastColorAc -ne $lbAcTarget -or
            [string]$lbSnap.lightbarLastEffectAc -ne $lbEffectAcTarget) {
            throw ('extinguishing lost the switch memory: live=' + (Get-LiveValue $lbSnap 'lightbarColorAc') +
                '/' + [string]$lbSnap.lightbarEffectAc +
                ' memory=' + [string]$lbSnap.lightbarLastColorAc + '/' + [string]$lbSnap.lightbarLastEffectAc)
        }
        $null = Invoke-PerfSet lightbarColorAc $lbAcTarget
        $null = Invoke-PerfSet lightbarEffectAc $lbEffectAcTarget
        $lbSnap = (Get-Snap).snapshot
        if ((Get-LiveValue $lbSnap 'lightbarColorAc') -ne $lbAcTarget -or
            [string]$lbSnap.lightbarEffectAc -ne $lbEffectAcTarget) {
            throw 'lightbar did not relight to the remembered color and effect'
        }
        Pass 'lightbar extinguish needs Monocolor plus zero and keeps both switch memories'

        $stateText = [System.IO.File]::ReadAllText($stateMain, [System.Text.Encoding]::UTF8)
        $stateFile = $stateText | ConvertFrom-Json
        $stateItems = @{}
        foreach ($stateEntry in @($stateFile.items)) {
            if ($stateEntry -ne $null) { $stateItems[[string]$stateEntry.key] = [string]$stateEntry.value }
        }
        if ([int]$stateFile.version -ne 4) {
            throw ('desired state version is ' + [string]$stateFile.version + ', expected 4')
        }
        if (-not $stateItems.ContainsKey('lightbarColorAc') -or $stateItems['lightbarColorAc'] -ne $lbAcTarget -or
            -not $stateItems.ContainsKey('lightbarColorDc') -or $stateItems['lightbarColorDc'] -ne $lbDcTarget -or
            -not $stateItems.ContainsKey('lightbarEffectAc') -or $stateItems['lightbarEffectAc'] -ne $lbEffectAcTarget -or
            -not $stateItems.ContainsKey('lightbarEffectDc') -or $stateItems['lightbarEffectDc'] -ne $lbEffectDcTarget -or
            -not $stateItems.ContainsKey('lightbarBreathing') -or $stateItems['lightbarBreathing'] -ne $lbBreathingTarget -or
            -not $stateItems.ContainsKey('lightbarIdleTimerAc') -or $stateItems['lightbarIdleTimerAc'] -ne [string]$lbIdleAcTarget -or
            -not $stateItems.ContainsKey('lightbarIdleTimerDc') -or $stateItems['lightbarIdleTimerDc'] -ne [string]$lbIdleDcTarget) {
            throw ('desired state file is missing confirmed lightbar values: ' + ($stateItems.Keys -join ','))
        }
        if ($stateItems.ContainsKey('lightbarLastColorAc') -or $stateItems.ContainsKey('lightbarLastEffectAc')) {
            throw 'the non-replayable switch memory must not enter the desired state items'
        }
        if ($stateFile.memory -eq $null -or
            [string]$stateFile.memory.lightbarLastColorAc -ne $lbAcTarget -or
            [string]$stateFile.memory.lightbarLastColorDc -ne $lbDcTarget -or
            [string]$stateFile.memory.lightbarLastEffectAc -ne $lbEffectAcTarget -or
            [string]$stateFile.memory.lightbarLastEffectDc -ne $lbEffectDcTarget) {
            throw ('desired state memory is missing the last lightbar profile: ' + ($stateFile.memory | ConvertTo-Json -Compress))
        }
        Pass 'confirmed lightbar values are persisted; switch memory lives in the memory section'

        $preOffSnap = (Get-Snap).snapshot
        $preOffColorAc = (Get-LiveValue $preOffSnap 'lightbarColorAc')
        $preOffColorDc = (Get-LiveValue $preOffSnap 'lightbarColorDc')
        $preOffEffectAc = [string]$preOffSnap.lightbarEffectAc
        $preOffEffectDc = [string]$preOffSnap.lightbarEffectDc
        $preOffBreathing = (Get-LiveValue $preOffSnap 'lightbarBreathing')

        $response = Invoke-PerfSet lightbarEnabled 'false'
        $lbSnap = (Get-Snap).snapshot
        if ([string]$response.observed -ne 'false' -or
            (Get-LiveValue $lbSnap 'lightbarColorAc') -ne '0|0|0' -or
            (Get-LiveValue $lbSnap 'lightbarColorDc') -ne '0|0|0' -or
            [string]$lbSnap.lightbarEffectAc -ne 'Monocolor' -or
            [string]$lbSnap.lightbarEffectDc -ne 'Monocolor' -or
            (Get-LiveValue $lbSnap 'lightbarBreathing') -ne 'false' -or
            (Get-LiveValue $lbSnap 'lightbarIdleTimerAc') -ne [string]$lbIdleAcTarget -or
            (Get-LiveValue $lbSnap 'lightbarIdleTimerDc') -ne [string]$lbIdleDcTarget -or
            [string]$lbSnap.lightbarLastColorAc -ne $preOffColorAc -or
            [string]$lbSnap.lightbarLastColorDc -ne $preOffColorDc -or
            [string]$lbSnap.lightbarLastEffectAc -ne $preOffEffectAc -or
            [string]$lbSnap.lightbarLastEffectDc -ne $preOffEffectDc) {
            throw ('master off did not clear both sides or lost the switch memory: ' +
                (Get-LiveValue $lbSnap 'lightbarColorAc') + '/' + (Get-LiveValue $lbSnap 'lightbarColorDc') +
                ' effect=' + [string]$lbSnap.lightbarEffectAc + '/' + [string]$lbSnap.lightbarEffectDc +
                ' breathing=' + (Get-LiveValue $lbSnap 'lightbarBreathing'))
        }
        $stateText = [System.IO.File]::ReadAllText($stateMain, [System.Text.Encoding]::UTF8)
        $stateFile = $stateText | ConvertFrom-Json
        $stateItems = @{}
        foreach ($stateEntry in @($stateFile.items)) {
            if ($stateEntry -ne $null) { $stateItems[[string]$stateEntry.key] = [string]$stateEntry.value }
        }
        if ($stateItems['lightbarColorAc'] -ne '0|0|0' -or $stateItems['lightbarColorDc'] -ne '0|0|0' -or
            $stateItems['lightbarEffectAc'] -ne 'Monocolor' -or $stateItems['lightbarEffectDc'] -ne 'Monocolor' -or
            $stateItems['lightbarBreathing'] -ne 'false' -or $stateItems.ContainsKey('lightbarEnabled')) {
            throw ('master off desired items are wrong: ' + ($stateItems.Keys -join ','))
        }
        if ([string]$stateFile.memory.lightbarMasterColorAc -ne $preOffColorAc -or
            [string]$stateFile.memory.lightbarMasterColorDc -ne $preOffColorDc -or
            [string]$stateFile.memory.lightbarMasterEffectAc -ne $preOffEffectAc -or
            [string]$stateFile.memory.lightbarMasterEffectDc -ne $preOffEffectDc -or
            [string]$stateFile.memory.lightbarMasterBreathing -ne $preOffBreathing) {
            throw ('master off did not save the full profile memory: ' + ($stateFile.memory | ConvertTo-Json -Compress))
        }
        Pass 'master off clears both sides, keeps timers and saves the profile memory'

        $pipeMem = 'NUCFix.P3LbMem.v1'
        $memStatePath = Join-Path $staging 'p3-lightbar-memory.json'
        if (Test-Path $memStatePath) { Remove-Item $memStatePath -Force }
        $memPayload = [ordered]@{
            version = 4
            savedUtc = [DateTime]::UtcNow.ToString('o')
            items = @()
            memory = $stateFile.memory
        }
        [System.IO.File]::WriteAllText($memStatePath, ($memPayload | ConvertTo-Json -Depth 6),
            (New-Object System.Text.UTF8Encoding($false)))
        $lbMemCore = $null
        try {
            $lbMemCore = Start-ReplayCore $pipeMem $memStatePath (Join-Path $staging 'p3-lightbar-memory-core.log')
            $response = Invoke-PerfSet lightbarEnabled 'true' $pipeMem
            $memSnap = (Get-Snap $pipeMem).snapshot
            if ([string]$response.observed -ne 'true' -or
                (Get-LiveValue $memSnap 'lightbarColorAc') -ne $preOffColorAc -or
                (Get-LiveValue $memSnap 'lightbarColorDc') -ne $preOffColorDc -or
                [string]$memSnap.lightbarEffectAc -ne $preOffEffectAc -or
                [string]$memSnap.lightbarEffectDc -ne $preOffEffectDc -or
                (Get-LiveValue $memSnap 'lightbarBreathing') -ne $preOffBreathing) {
                throw ('a fresh core did not restore the master memory: ' +
                    (Get-LiveValue $memSnap 'lightbarColorAc') + '/' + (Get-LiveValue $memSnap 'lightbarColorDc') +
                    ' effect=' + [string]$memSnap.lightbarEffectAc + '/' + [string]$memSnap.lightbarEffectDc +
                    ' breathing=' + (Get-LiveValue $memSnap 'lightbarBreathing'))
            }
            Pass 'a fresh core restores master on from the persisted memory'
        }
        finally {
            if ($lbMemCore -ne $null) { Stop-Proc $lbMemCore }
        }

        $response = Invoke-PerfSet lightbarEnabled 'true'
        $lbSnap = (Get-Snap).snapshot
        if ([string]$response.observed -ne 'true' -or
            (Get-LiveValue $lbSnap 'lightbarColorAc') -ne $preOffColorAc -or
            (Get-LiveValue $lbSnap 'lightbarColorDc') -ne $preOffColorDc -or
            [string]$lbSnap.lightbarEffectAc -ne $preOffEffectAc -or
            [string]$lbSnap.lightbarEffectDc -ne $preOffEffectDc -or
            (Get-LiveValue $lbSnap 'lightbarBreathing') -ne $preOffBreathing) {
            throw 'master on did not restore the profile it captured'
        }
        Pass 'master on restores both colors, effects and breathing'

        $null = Invoke-PerfSet lightbarBreathing 'true'
        $response = Invoke-PerfSet lightbarResetAc 'true'
        $lbSnap = (Get-Snap).snapshot
        if ([string]$response.observed -ne 'true' -or
            (Get-LiveValue $lbSnap 'lightbarColorAc') -ne '100|100|100' -or
            [string]$lbSnap.lightbarEffectAc -ne 'Rainbow' -or
            (Get-LiveValue $lbSnap 'lightbarBreathing') -ne 'false' -or
            (Get-LiveValue $lbSnap 'lightbarIdleTimerAc') -ne '0' -or
            (Get-LiveValue $lbSnap 'lightbarColorDc') -ne $lbDcTarget -or
            [string]$lbSnap.lightbarEffectDc -ne $lbEffectDcTarget -or
            (Get-LiveValue $lbSnap 'lightbarIdleTimerDc') -ne [string]$lbIdleDcTarget) {
            throw ('reset AC did not restore its defaults or disturbed the DC side: ' +
                (Get-LiveValue $lbSnap 'lightbarColorAc') + '/' + [string]$lbSnap.lightbarEffectAc +
                ' breathing=' + (Get-LiveValue $lbSnap 'lightbarBreathing') + ' timer=' + (Get-LiveValue $lbSnap 'lightbarIdleTimerAc'))
        }
        $stateText = [System.IO.File]::ReadAllText($stateMain, [System.Text.Encoding]::UTF8)
        $stateFile = $stateText | ConvertFrom-Json
        $stateItems = @{}
        foreach ($stateEntry in @($stateFile.items)) {
            if ($stateEntry -ne $null) { $stateItems[[string]$stateEntry.key] = [string]$stateEntry.value }
        }
        if ($stateItems['lightbarColorAc'] -ne '100|100|100' -or $stateItems['lightbarEffectAc'] -ne 'Rainbow' -or
            $stateItems['lightbarBreathing'] -ne 'false' -or $stateItems['lightbarIdleTimerAc'] -ne '0' -or
            $stateItems['lightbarColorDc'] -ne $lbDcTarget -or $stateItems['lightbarEffectDc'] -ne $lbEffectDcTarget) {
            throw ('reset AC desired items are wrong: ' + ($stateItems.Keys -join ','))
        }
        Pass 'reset AC replayed its defaults without touching the DC side'

        $null = Invoke-PerfSet lightbarBreathing 'true'
        $response = Invoke-PerfSet lightbarResetDc 'true'
        $lbSnap = (Get-Snap).snapshot
        if ([string]$response.observed -ne 'true' -or
            (Get-LiveValue $lbSnap 'lightbarColorDc') -ne '0|0|0' -or
            [string]$lbSnap.lightbarEffectDc -ne 'Monocolor' -or
            (Get-LiveValue $lbSnap 'lightbarIdleTimerDc') -ne '30' -or
            (Get-LiveValue $lbSnap 'lightbarColorAc') -ne '100|100|100' -or
            [string]$lbSnap.lightbarEffectAc -ne 'Rainbow' -or
            (Get-LiveValue $lbSnap 'lightbarBreathing') -ne 'true') {
            throw ('reset DC did not restore its defaults, keep breathing or leave AC untouched: ' +
                (Get-LiveValue $lbSnap 'lightbarColorDc') + '/' + [string]$lbSnap.lightbarEffectDc +
                ' breathing=' + (Get-LiveValue $lbSnap 'lightbarBreathing') + ' timer=' + (Get-LiveValue $lbSnap 'lightbarIdleTimerDc'))
        }
        $stateText = [System.IO.File]::ReadAllText($stateMain, [System.Text.Encoding]::UTF8)
        $stateFile = $stateText | ConvertFrom-Json
        $stateItems = @{}
        foreach ($stateEntry in @($stateFile.items)) {
            if ($stateEntry -ne $null) { $stateItems[[string]$stateEntry.key] = [string]$stateEntry.value }
        }
        if ($stateItems['lightbarColorDc'] -ne '0|0|0' -or $stateItems['lightbarEffectDc'] -ne 'Monocolor' -or
            $stateItems['lightbarIdleTimerDc'] -ne '30' -or $stateItems['lightbarBreathing'] -ne 'true' -or
            $stateItems['lightbarColorAc'] -ne '100|100|100') {
            throw ('reset DC desired items are wrong: ' + ($stateItems.Keys -join ','))
        }
        Pass 'reset DC replays its defaults, keeps breathing and leaves AC untouched'

        # Rainbow over a zero color is still lit, so the master switch must count that side
        # as on and write Monocolor; the readback uses the same definition.
        $null = Invoke-PerfSet lightbarEffectAc 'Rainbow'
        $null = Invoke-PerfSet lightbarColorAc '0|0|0'
        $response = Invoke-PerfSet lightbarEnabled 'false'
        $lbSnap = (Get-Snap).snapshot
        if ([string]$response.observed -ne 'false' -or
            (Get-LiveValue $lbSnap 'lightbarColorAc') -ne '0|0|0' -or
            [string]$lbSnap.lightbarEffectAc -ne 'Monocolor' -or
            (Get-LiveValue $lbSnap 'lightbarColorDc') -ne '0|0|0' -or
            [string]$lbSnap.lightbarEffectDc -ne 'Monocolor') {
            throw ('master off skipped a rainbow zero side: ' +
                (Get-LiveValue $lbSnap 'lightbarColorAc') + '/' + [string]$lbSnap.lightbarEffectAc +
                ' dc=' + (Get-LiveValue $lbSnap 'lightbarColorDc') + '/' + [string]$lbSnap.lightbarEffectDc)
        }
        $response = Invoke-PerfSet lightbarEnabled 'true'
        $lbSnap = (Get-Snap).snapshot
        if ([string]$response.observed -ne 'true' -or
            (Get-LiveValue $lbSnap 'lightbarColorAc') -ne '0|0|0' -or
            [string]$lbSnap.lightbarEffectAc -ne 'Rainbow') {
            throw ('master on did not restore a rainbow zero side or readback stayed false: ' +
                (Get-LiveValue $lbSnap 'lightbarColorAc') + '/' + [string]$lbSnap.lightbarEffectAc +
                ' observed=' + [string]$response.observed)
        }
        Pass 'master off covers rainbow over zero levels; readback and restore agree'

        # ---- Idle cut: the tray clock drives the lightbar and the vendor profile is the truth ----
        # Injected keys carry no raw-input device and are ignored by the filter, so the test
        # re-arms by writing the threshold and lets the clock fire on its own.
        function Wait-LbCut([string]$suffix, [int]$seconds) {
            $deadline = (Get-Date).AddSeconds($seconds)
            while ((Get-Date) -lt $deadline) {
                $reg = Get-ItemProperty 'HKLM:\SOFTWARE\Uniwill\RGBLightbar'
                if ([int]$reg.("R_$suffix") -eq 0 -and [int]$reg.("G_$suffix") -eq 0 -and
                    [int]$reg.("B_$suffix") -eq 0 -and [int]$reg.("Effect_$suffix") -eq 0) {
                    return $true
                }
                Start-Sleep -Milliseconds 500
            }
            return $false
        }

        $idleSnap = (Get-Snap).snapshot
        if (-not ([bool]$idleSnap.vendorConsoleKnown -and -not [bool]$idleSnap.vendorConsoleEnabled)) {
            Write-Host 'skip: the vendor console is not blocked; the self clock stands down by design'
        } else {
            $onAc = [bool]$idleSnap.powerPluggedIn
            $suffix = $(if ($onAc) { 'AC' } else { 'DC' })
            $otherSuffix = $(if ($onAc) { 'DC' } else { 'AC' })
            $itemSuffix = $(if ($onAc) { 'Ac' } else { 'Dc' })
            $otherItemSuffix = $(if ($onAc) { 'Dc' } else { 'Ac' })
            $sideColorItem = 'lightbarColor' + $itemSuffix
            $sideEffectItem = 'lightbarEffect' + $itemSuffix
            $otherColorItem = 'lightbarColor' + $otherItemSuffix
            $sideIdleItem = 'lightbarIdleTimer' + $itemSuffix

            $null = Invoke-PerfSet $sideColorItem '100|0|0'
            $null = Invoke-PerfSet $sideEffectItem 'Monocolor'
            $cutColor = '100|0|0'
            $otherEffectItem = 'lightbarEffect' + $otherItemSuffix
            $otherSnapBefore = (Get-Snap).snapshot
            $otherColorBefore = Get-LiveValue $otherSnapBefore $otherColorItem
            $otherEffectBefore = [string]$otherSnapBefore.$otherEffectItem
            $lbItemsBefore = ''
            $lbLastWriteBefore = $null
            $null = Invoke-PerfSet keyboardIdleTimerAc '0'
            $null = Invoke-PerfSet keyboardIdleTimerDc '0'

            $cutSeen = $false
            for ($attempt = 0; $attempt -lt 2 -and -not $cutSeen; $attempt++) {
                $null = Invoke-PerfSet $sideIdleItem '5'
                if ($attempt -eq 0) {
                    # The threshold write itself lands in desired and lastWrite; the cut must
                    # not add anything beyond it.
                    $lbItemsBefore = ((Get-Content $stateMain -Raw | ConvertFrom-Json).items |
                        ConvertTo-Json -Compress)
                    $lbLastWriteBefore = (Get-Snap).snapshot.lastWrite
                }
                $cutSeen = Wait-LbCut $suffix 20
                if (-not $cutSeen) {
                    $null = Invoke-PerfSet $sideIdleItem '0'
                    Start-Sleep -Milliseconds 500
                }
            }
            if (-not $cutSeen) {
                throw 'the lightbar idle cut did not land on the vendor profile within the window'
            }
            Pass ('idle lightbar: the vendor profile side=' + $suffix + ' is Monocolor 0|0|0')

            $cutSnap = (Get-Snap).snapshot
            $otherColorAfter = Get-LiveValue $cutSnap $otherColorItem
            $otherEffectAfter = [string]$cutSnap.$otherEffectItem
            if ($otherColorAfter -ne $otherColorBefore -or $otherEffectAfter -ne $otherEffectBefore) {
                throw ('the idle cut touched the other power side: before ' + $otherColorBefore + '/' +
                    $otherEffectBefore + ' after ' + $otherColorAfter + '/' + $otherEffectAfter)
            }
            Pass 'idle lightbar: the other power side is untouched'

            if ((Get-LiveValue $cutSnap $sideColorItem) -ne $cutColor -or
                [string]$cutSnap.$sideEffectItem -ne 'Monocolor') {
                throw ('the idle cut leaked into the snapshot: ' +
                    (Get-LiveValue $cutSnap $sideColorItem) + '/' + [string]$cutSnap.$sideEffectItem)
            }
            $lastColorName = 'lightbarLastColor' + $itemSuffix
            if ([string]$cutSnap.$lastColorName -ne $cutColor) {
                throw ('the idle cut cleared the switch memory: ' + [string]$cutSnap.$lastColorName)
            }
            Pass 'idle lightbar: the snapshot keeps reporting the pre-cut color (UI does not jump)'

            $lbDesiredAfter = Get-Content $stateMain -Raw | ConvertFrom-Json
            if (($lbDesiredAfter.items | ConvertTo-Json -Compress) -ne $lbItemsBefore) {
                throw 'the idle cut entered the desired items'
            }
            if ([string]$cutSnap.lastWrite.item -ne [string]$lbLastWriteBefore.item -or
                [string]$cutSnap.lastWrite.requested -ne [string]$lbLastWriteBefore.requested) {
                throw 'the idle cut was recorded as a user write'
            }
            Pass 'idle lightbar: desired items and lastWrite stay untouched'

            $null = Invoke-PerfSet $sideIdleItem '0'
            $restored = $false
            $deadline = (Get-Date).AddSeconds(15)
            while ((Get-Date) -lt $deadline) {
                $reg = Get-ItemProperty 'HKLM:\SOFTWARE\Uniwill\RGBLightbar'
                if ([int]$reg.('R_' + $suffix) -eq 100 -and [int]$reg.('G_' + $suffix) -eq 0 -and
                    [int]$reg.('B_' + $suffix) -eq 0) {
                    $restored = $true
                    break
                }
                Start-Sleep -Milliseconds 500
            }
            if (-not $restored) { throw 'resetting the threshold did not restore the captured side' }
            if ((Get-LiveValue (Get-Snap).snapshot $sideColorItem) -ne $cutColor) {
                throw 'the snapshot did not follow the restore'
            }
            Pass 'idle lightbar: a zero threshold restores the captured side and the snapshot agrees'

            # A user write that touches only the other side must still carry the captured side
            # back (the read-modify-write base is de-cut), not persist black.
            $null = Invoke-PerfSet $sideIdleItem '5'
            if (-not (Wait-LbCut $suffix 20)) { throw 'the second idle cut did not land' }
            $null = Invoke-PerfSet $otherColorItem '0|0|100'
            $recutRestored = $false
            $deadline = (Get-Date).AddSeconds(15)
            while ((Get-Date) -lt $deadline) {
                $reg = Get-ItemProperty 'HKLM:\SOFTWARE\Uniwill\RGBLightbar'
                if ([int]$reg.('R_' + $suffix) -eq 100 -and [int]$reg.('G_' + $suffix) -eq 0 -and
                    [int]$reg.('B_' + $suffix) -eq 0) {
                    $recutRestored = $true
                    break
                }
                Start-Sleep -Milliseconds 500
            }
            if (-not $recutRestored) {
                throw 'a write to the other side carried the cut black into the captured side'
            }
            $null = Invoke-PerfSet $otherColorItem $otherColorBefore
            Pass 'idle lightbar: an other-side write restores the captured side instead of persisting black'

            if ($coreLog -and (Test-Path $coreLog)) {
                $cutLines = @(Select-String -Path $coreLog -SimpleMatch 'idle lightbar cut off=True' -ErrorAction SilentlyContinue).Count
                $restoreLines = @(Select-String -Path $coreLog -SimpleMatch 'idle lightbar cut off=False' -ErrorAction SilentlyContinue).Count
                if ($cutLines -ne 1 -or $restoreLines -ne 1) {
                    throw ('idle lightbar log is not one line per direction: cut=' + $cutLines + ' restore=' + $restoreLines)
                }
                Pass 'idle lightbar: the log keeps one successful cut and one successful restore'
            }

            # Takeover: with the vendor console back in place the self clock must stand down.
            $null = Invoke-PerfSet $sideIdleItem '0'
            try {
                $console = Invoke-PerfSet vendorConsole 'true'
                if ([string]$console.observed -ne 'true') { throw 'the vendor console did not come back' }
                Start-Sleep -Seconds 8
                $consoleSnap = (Get-Snap).snapshot
                if ([bool]$consoleSnap.vendorConsoleRunning) {
                    Write-Host 'skip: the vendor console process is running; the stand-down cut check is skipped'
                } else {
                    $null = Invoke-PerfSet $sideIdleItem '5'
                    if (Wait-LbCut $suffix 12) {
                        throw 'the self clock cut while the vendor console was in place'
                    }
                    Pass 'takeover: the self clock stands down while the vendor console is in place'
                }
                if ($coreLog -and (Test-Path $coreLog)) {
                    if (@(Select-String -Path $coreLog -SimpleMatch 'takeover=vendor' -ErrorAction SilentlyContinue).Count -lt 1) {
                        throw 'the idle clock did not report takeover=vendor'
                    }
                    Pass 'takeover: the state line reports the hand-back to the vendor'
                }
            } finally {
                $null = Invoke-PerfSet vendorConsole 'false'
                $null = Invoke-PerfSet $sideIdleItem '0'
            }
        }

        $null = Invoke-PerfSet lightbarEffectAc $lbEffectAcOriginal
        $null = Invoke-PerfSet lightbarEffectDc $lbEffectDcOriginal
        $null = Invoke-PerfSet lightbarColorAc $lbAcOriginal
        $null = Invoke-PerfSet lightbarColorDc $lbDcOriginal
        $null = Invoke-PerfSet lightbarBreathing $lbBreathingOriginal
        $null = Invoke-PerfSet lightbarIdleTimerAc $lbIdleAcOriginal
        $null = Invoke-PerfSet lightbarIdleTimerDc $lbIdleDcOriginal
        $lbSnap = (Get-Snap).snapshot
        if ((Get-LiveValue $lbSnap 'lightbarColorAc') -ne $lbAcOriginal -or
            (Get-LiveValue $lbSnap 'lightbarColorDc') -ne $lbDcOriginal -or
            [string]$lbSnap.lightbarEffectAc -ne $lbEffectAcOriginal -or
            [string]$lbSnap.lightbarEffectDc -ne $lbEffectDcOriginal -or
            (Get-LiveValue $lbSnap 'lightbarBreathing') -ne $lbBreathingOriginal -or
            (Get-LiveValue $lbSnap 'lightbarIdleTimerAc') -ne $lbIdleAcOriginal -or
            (Get-LiveValue $lbSnap 'lightbarIdleTimerDc') -ne $lbIdleDcOriginal) {
            throw 'lightbar originals were not restored'
        }
        Pass 'lightbar restored to its original profile, effects and timers'

        $null = Invoke-PerfSet keyboardColor $lightColorInputOriginal
        $null = Invoke-PerfSet keyboardBrightnessAc $lightAcOriginal
        $null = Invoke-PerfSet keyboardBrightnessDc $lightDcOriginal
        $null = Invoke-PerfSet keyboardIdleTimerAc $idleAcOriginal
        $null = Invoke-PerfSet keyboardIdleTimerDc $idleDcOriginal
        $response = Invoke-PerfSet keyboardLedsEnabled $lightEnabledOriginal
        $lightSnap = (Get-Snap).snapshot
        $lightPower = Get-VendorPower
        $lightPowerExpected = 0
        if ($lightEnabledOriginal -eq 'true') { $lightPowerExpected = 1 }
        if ((Get-LiveValue $lightSnap 'keyboardLedsEnabled') -ne $lightEnabledOriginal -or
            (Get-LiveValue $lightSnap 'keyboardColor') -ne $lightColorOriginal -or
            (Get-LiveValue $lightSnap 'keyboardBrightnessAc') -ne $lightAcOriginal -or
            (Get-LiveValue $lightSnap 'keyboardBrightnessDc') -ne $lightDcOriginal -or
            (Get-LiveValue $lightSnap 'keyboardIdleTimerAc') -ne $idleAcOriginal -or
            (Get-LiveValue $lightSnap 'keyboardIdleTimerDc') -ne $idleDcOriginal -or
            $lightPower -eq $null -or [int]$lightPower -ne $lightPowerExpected) {
            throw 'keyboard lighting or idle timers did not restore their original state'
        }
        Pass ('keyboard lighting restored: ' + $lightEnabledOriginal + '/' + $lightColorOriginal +
            '/' + $lightAcOriginal + '/' + $lightDcOriginal + ' idle=' + $idleAcOriginal + '/' + $idleDcOriginal)

        $svcNow = @(Get-Process -Name 'UniwillService' -ErrorAction SilentlyContinue)
        if ($svcNow.Count -ne 1 -or $svcNow[0].Id -ne $servicePid) {
            throw 'UniwillService pid changed during writes'
        }
        Pass 'service pid unchanged after writes'
    }
    finally {
        if (-not (Restore-Perf)) { throw 'performance restore failed' }
    }

    $perfAfter = (Get-Snap).snapshot
    $mismatch = @(Test-PerfRestored $perfAfter)
    if ($mismatch.Count -eq 0) { Pass 'performance state restored to pre-test values' }
    else { throw ('performance state after restore: ' + ($mismatch -join '; ')) }

    Step 'fan curve reaches EC and survives a vendor restart'
    $fanEcSnap = (Get-Snap).snapshot
    if ((Normalize-Bool $fanEcSnap.fanCurveKnown) -ne 'true') { throw 'fan curve state is not known' }
    $activeProfile = [string]$fanEcSnap.profile
    $fanSide = 'dc'
    if ((Normalize-Bool $fanEcSnap.powerPluggedIn) -eq 'true') { $fanSide = 'ac' }
    # Every profile ships fan mode 1 here, so switching profiles never changes the fan mode and
    # never re-pushes a table. The push only happens when the ACTIVE profile's fan mode moves,
    # so drive that switch through profileConfig, which re-applies the active profile.
    $activeCfg = [string]$script:perfOriginals.profiles[$activeProfile]
    $cfgParts = $activeCfg.Split('|')
    if ($cfgParts.Count -ne 5) { throw ('active profileConfig is malformed: ' + $activeCfg) }
    $currentFan = [int]$cfgParts[2]
    if ($fanSide -eq 'dc') { $currentFan = [int]$cfgParts[4] }
    if ($currentFan -lt 1 -or $currentFan -gt 3) { throw ('active fan mode unknown: ' + $currentFan) }
    $pushFanMode = 2
    if ($currentFan -eq 2) { $pushFanMode = 1 }
    $pushBase = Get-FanCurveEntry $fanEcSnap 'fanCurveBaseline' $pushFanMode 'Cpu'
    if ($pushBase -eq $null) { throw 'push target fan curve baseline is missing' }
    $pushOverrides = @{}
    $pushRows = 0
    while ($pushRows -lt 16 -and [int]$pushBase.up[$pushRows] -ne 255) {
        $pushOverrides[$pushRows] = @{ up = 40; duty = 200 }
        $pushRows++
    }
    if ($pushRows -lt 1) { throw 'push target fan curve has no editable rows' }
    $pushTarget = Format-FanCurveText $pushBase $pushOverrides
    $pushCfg = $cfgParts[0] + '|' + $cfgParts[1] + '|' + $pushFanMode + '|' + $cfgParts[3] + '|' + $pushFanMode
    $dutyBefore = Get-FanDuty $fanEcSnap
    if ($dutyBefore -lt 0) { throw 'fan duty metric is missing before the curve write' }
    $response = Invoke-PerfSet fanCurve $pushTarget
    if ([string]$response.observed -ne $pushTarget) { throw ('push fanCurve observed: ' + [string]$response.observed) }
    # At idle the EC holds a flat low duty whatever the table says, so the curve only shows up
    # while the CPU is hot. Hold a fixed CPU load across the switch and the poll; the burners
    # die before the service restart below.
    $burners = @()
    $dutyPeak = -1
    try {
        for ($i = 0; $i -lt 8; $i++) {
            $burners += Start-Process -FilePath 'pwsh.exe' -ArgumentList '-NoProfile', '-Command', '"for(;;){}"' `
                -WindowStyle Hidden -PassThru
        }
        Start-Sleep -Seconds 12
        Invoke-CoreRefresh
        $dutyBefore = Get-FanDuty (Get-Snap).snapshot
        if ($dutyBefore -lt 0) { throw 'fan duty metric is missing before the mode switch' }
        $response = Invoke-PerfSet profileConfig $pushCfg
        if ([string]$response.observed -ne $pushCfg) { throw ('fan mode switch observed: ' + [string]$response.observed) }
        Pass ('fan mode ' + $currentFan + ' -> ' + $pushFanMode + ' on the active profile staged the vendor push under load')
        $dutyPeak = $dutyBefore
        for ($i = 0; $i -lt 30; $i++) {
            Start-Sleep -Seconds 2
            Invoke-CoreRefresh
            $dutyNow = Get-FanDuty (Get-Snap).snapshot
            if ($dutyNow -gt $dutyPeak) { $dutyPeak = $dutyNow }
        }
    }
    finally {
        foreach ($b in $burners) {
            if (-not $b.HasExited) { Stop-Process -Id $b.Id -Force -ErrorAction SilentlyContinue }
        }
    }
    if ($dutyPeak -ge $dutyBefore + 15) {
        Pass ('the custom table held a higher duty under load: ' + $dutyBefore + ' -> ' + $dutyPeak)
    }
    else {
        Fail ('the custom table did not raise the duty under load: ' + $dutyBefore + ' -> ' + $dutyPeak +
            ' side=' + $fanSide + ' profile=' + $activeProfile)
    }
    # EC RAM persistence: restart the vendor service while the custom rows sit in EC. A fresh
    # Core process re-reads Default_Curve_Table, which Init rebuilt from EC RAM at start.
    Stop-Service -Name 'UniwillService' -Force
    if (-not (Wait-ServiceState 'Stopped' 30)) { throw 'service did not stop for the fan persistence probe' }
    Start-Sleep -Seconds 1
    Start-Service -Name 'UniwillService'
    if (-not (Wait-ServiceState 'Running' 30)) { throw 'service did not restart for the fan persistence probe' }
    $servicePid = (Get-Process -Name 'UniwillService').Id
    $coreAfterFanRestart = Wait-CoreConnected 40
    if ($coreAfterFanRestart -eq $null) { throw 'core did not reconnect after the fan persistence restart' }
    $persistState = Join-Path $staging 'p3-fan-persist-state.json'
    if (Test-Path $persistState) { Remove-Item $persistState -Force }
    $fanProbeCore = $null
    try {
        $fanProbeCore = Start-ReplayCore 'NUCFix.Core.fanprobe' $persistState (Join-Path $staging 'p3-fanprobe-core.log')
        $probeSnap = Wait-Snap 'NUCFix.Core.fanprobe' { param($s) (Normalize-Bool $s.fanCurveDefaultsKnown) -eq 'true' } 30
        if ($probeSnap -eq $null) { throw 'fresh core did not read the fan curve defaults' }
        $probeTable = Get-FanCurveEntry $probeSnap 'fanCurveDefaults' $pushFanMode 'Cpu'
        if ($probeTable -eq $null) { throw 'fresh core default table is missing' }
        $persisted = (Format-FanCurveText $probeTable) -ne (Format-FanCurveText $pushBase)
        $probeRow = ([string]$probeTable.up[0] + '/' + [string]$probeTable.down[0] + '/' + [string]$probeTable.duty[0])
        if ($persisted) {
            Pass ('custom rows survived the vendor restart as the new defaults: row0=' + $probeRow)
        }
        else {
            Pass ('vendor restart reloaded the factory rows into EC RAM: row0=' + $probeRow)
        }
    }
    finally {
        if ($fanProbeCore -ne $null) { Stop-Proc $fanProbeCore }
        if (Test-Path $persistState) { Remove-Item $persistState -Force }
    }
    # A client that goes away can freeze the vendor-wide push; the watchdog resubscribes.
    $pushAfterProbe = Get-Notifications
    $pushRecovered = -1
    for ($i = 0; $i -lt 30; $i++) {
        Start-Sleep -Seconds 3
        $pushRecovered = Get-Notifications
        if ($pushRecovered -gt $pushAfterProbe) { break }
    }
    if ($pushRecovered -gt $pushAfterProbe) {
        Pass ('sysmon push flowed again after the persistence probe: ' + $pushAfterProbe + ' -> ' + $pushRecovered)
    }
    else {
        Fail ('sysmon push stayed frozen after the persistence probe: ' + $pushAfterProbe + ' -> ' + $pushRecovered)
    }
    # The restore re-applies the active profile again: the vendor switches the fan mode back
    # and re-pushes the table, which now reads the restored blob.
    $response = Invoke-PerfSet fanCurve (Format-FanCurveText $pushBase)
    if ([string]$response.observed -ne (Format-FanCurveText $pushBase)) { throw ('fan curve restore observed: ' + [string]$response.observed) }
    Set-FanCurveBlob $script:perfOriginals.fanCurveBlob
    Invoke-CoreRefresh
    $response = Invoke-PerfSet profileConfig $activeCfg
    if ([string]$response.observed -ne $activeCfg) { throw ('profileConfig restore observed: ' + [string]$response.observed) }
    if ($dutyPeak -ge $dutyBefore + 15) {
        $dutyBack = $dutyPeak
        for ($i = 0; $i -lt 45; $i++) {
            Start-Sleep -Seconds 2
            Invoke-CoreRefresh
            $dutyBack = Get-FanDuty (Get-Snap).snapshot
            if ($dutyBack -le $dutyPeak - 15) { break }
        }
        if ($dutyBack -le $dutyPeak - 15) {
            Pass ('factory rows pulled the running fan duty back: ' + $dutyPeak + ' -> ' + $dutyBack)
        }
        else {
            Fail ('factory rows did not pull the running duty back within 90s: peak=' + $dutyPeak + ' now=' + $dutyBack)
        }
    }
    $fanFinalSnap = (Get-Snap).snapshot
    $finalExpected = Format-FanCurveText $pushBase
    $startBlob = $script:perfOriginals.fanCurveBlob
    if ($startBlob -ne $null -and ($startBlob[1] -band (1 -shl (($pushFanMode - 1) * 2))) -ne 0) {
        $finalExpected = Format-FanCurveText (Get-FanCurveBlobTable $startBlob $pushFanMode 'Cpu')
    }
    if ((Get-FanCurveText $fanFinalSnap 'fanCurve' $pushFanMode 'Cpu') -eq $finalExpected) {
        Pass 'the pushed fan curve reads back on the gate-start rows'
    }
    else {
        Fail ('pushed fan curve did not return to the gate-start rows: ' +
            (Get-FanCurveText $fanFinalSnap 'fanCurve' $pushFanMode 'Cpu'))
    }

    Step 'ui writes new items through set-once'
    # The colour edit must go through the UI write path too: CoreCli alone never exercises
    # MainWindow's local canonicalization, which is where the displayModeConfig gap hid.
    $uiColorLive = Get-SavedMode (Get-Snap).snapshot $displayTarget
    if ($uiColorLive -eq $null) { throw ('no saved mode for the ui colour write: ' + $displayTarget) }
    $displayConfigTarget = $displayTarget + '|' + (([int]$uiColorLive.brightnessAc + 1) % 101) + '|' +
        [int]$uiColorLive.brightnessDc + '|' + [int]$uiColorLive.contrast + '|' + [int]$uiColorLive.colorTemp + '|' +
        [int]$uiColorLive.red + '|' + [int]$uiColorLive.green + '|' + [int]$uiColorLive.blue
    # A non-active row, so the commit also proves the other three pairs survive untouched.
    $wallTarget = 'BatterySaver|35|65'
    $gpuWallTarget = 'BatterySaver|10|5'
    $uiEffectAcTarget = 'Rainbow'
    if ([string]$script:perfOriginals.lightbarEffectAc -eq 'Rainbow') { $uiEffectAcTarget = 'Monocolor' }
    $uiEffectDcTarget = 'Rainbow'
    if ([string]$script:perfOriginals.lightbarEffectDc -eq 'Rainbow') { $uiEffectDcTarget = 'Monocolor' }
    $uiTargets = [ordered]@{
        profileConfig = $pcTarget
        profile = $nextProfile
        profileNext = 'true'
        benchmarkToggle = 'true'
        benchmarkMode = 'false'
        cpuPower = $wallTarget
        gpuPower = $gpuWallTarget
        whisperMode = 'Balanced'
        whisperFps = '45'
        batteryMode = 'Custom'
        batteryChargeLimit = '90'
        keyWinLock = $keyWinTarget
        keyFnLock = $keyFnTarget
        keyOsd = 'true'
        displayMode = $displayTarget
        displayModeManagement = $(if ([string]$script:perfOriginals.displayModeManagement -eq 'true') { 'false' } else { 'true' })
        displayModeConfig = $displayConfigTarget
        keyboardLedsEnabled = 'true'
        keyboardColor = $lightColorTarget
        keyboardBrightnessAc = [string]$lightAcTarget
        keyboardBrightnessDc = [string]$lightDcTarget
        keyboardIdleTimerAc = [string]$idleAcTarget
        keyboardIdleTimerDc = [string]$idleDcTarget
        lightbarColorAc = $lbAcTarget
        lightbarColorDc = $lbDcTarget
        lightbarEffectAc = $uiEffectAcTarget
        lightbarEffectDc = $uiEffectDcTarget
        lightbarBreathing = $lbBreathingTarget
        lightbarIdleTimerAc = [string]$lbIdleAcTarget
        lightbarIdleTimerDc = [string]$lbIdleDcTarget
    }
    # profileNext runs before the profile target so the batch still ends on the expected profile;
    # benchmarkToggle turns benchmark on and the benchmarkMode write right after turns it back off.
    # cpuPower and gpuPower sit between benchmarkMode and whisperMode because their guards refuse both states.
    $uiOrder = @('profileConfig', 'profileNext', 'profile', 'benchmarkToggle', 'benchmarkMode', 'cpuPower', 'gpuPower', 'whisperMode', 'whisperFps', 'batteryMode', 'batteryChargeLimit', 'keyWinLock', 'keyFnLock', 'keyOsd', 'displayMode', 'displayModeManagement', 'displayModeConfig', 'keyboardLedsEnabled', 'keyboardColor', 'keyboardBrightnessAc', 'keyboardBrightnessDc', 'keyboardIdleTimerAc', 'keyboardIdleTimerDc', 'lightbarColorAc', 'lightbarColorDc', 'lightbarEffectAc', 'lightbarEffectDc', 'lightbarBreathing', 'lightbarIdleTimerAc', 'lightbarIdleTimerDc')
    if (Test-Path $dumpWrite) { Remove-Item $dumpWrite -Force }
    $setOnceArgs = ''
    foreach ($item in $uiOrder) {
        $setOnceArgs += ' --set-once ' + $item + '=' + [string]$uiTargets[$item]
    }
    $uiWrite = $null
    try {
        $uiWrite = Start-Process -FilePath $ui -ArgumentList ($setOnceArgs + ' --dump-state "' + $dumpWrite + '"') -PassThru
        $dw = Wait-Dump $dumpWrite { param($d) $d.phase -eq 'watching' -and $d.connected -eq $true -and $d.setOnceDone -eq $true } 30
        if ($dw -eq $null) {
            $dwLast = Read-Dump $dumpWrite
            Fail ('ui set-once did not finish within 30s: phase=' + [string]$dwLast.phase + ' setOnceDone=' + [string]$dwLast.setOnceDone + ' writeState=' + [string]$dwLast.writeState + ' message=' + [string]$dwLast.lastMessage)
        }
        else {
            $resultOk = $true
            foreach ($item in $uiOrder) {
                $expected = [string]$uiTargets[$item]
                $rows = @($dw.setOnceResults | Where-Object { $_.item -eq $item })
                # A command item computes its target from live state, so the observed value is
                # the resulting profile or benchmark flag, not the trigger.
                $observedOk = if ($item -eq 'profileNext' -or $item -eq 'benchmarkToggle') {
                    [string]$rows[0].observed -ne ''
                } else {
                    [string]$rows[0].observed -eq $expected
                }
                if ($rows.Count -ne 1 -or $rows[0].confirmed -ne $true -or [string]$rows[0].requested -ne $expected -or -not $observedOk) {
                    $resultOk = $false
                }
            }
            if ($resultOk -and [int]$dw.setOnceTotal -eq $uiOrder.Count -and [int]$dw.setOnceConfirmed -eq $uiOrder.Count -and [int]$dw.setOnceFailed -eq 0 -and $dw.writeState -eq 'done') {
                Pass ('ui set-once confirmed ' + $uiOrder.Count + ' items')
            }
            else {
                Fail ('ui set-once results: total=' + [string]$dw.setOnceTotal + ' confirmed=' + [string]$dw.setOnceConfirmed + ' failed=' + [string]$dw.setOnceFailed + ' writeState=' + [string]$dw.writeState + ' message=' + [string]$dw.lastMessage)
            }
            if ([string]$dw.keyboardColorRequested -eq [string]$uiTargets.keyboardColor -and
                [string]$dw.lightingSelectedColor -eq [string]$uiTargets.keyboardColor -and
                [int]$dw.lightingRowCount -eq 13) {
                Pass 'ui shows the requested color and thirteen lighting rows'
            }
            else {
                Fail ('ui lighting page: requested=' + [string]$dw.keyboardColorRequested +
                    ' selected=' + [string]$dw.lightingSelectedColor + ' expected=' + [string]$uiTargets.keyboardColor +
                    ' rows=' + [string]$dw.lightingRowCount)
            }
            if ((Normalize-Bool $dw.osdRunKeyPresent) -eq 'true' -and
                (Normalize-Bool $dw.osdProcessRunning) -eq 'true' -and
                [string]$dw.osdSyncError -eq '' -and
                (Get-OsdRunValue) -ne $null -and (Get-OsdProcessRunning)) {
                Pass 'ui turns the OSD flag into a run value and a live renderer'
            }
            else {
                Fail ('ui osd autostart: runKey=' + [string]$dw.osdRunKeyPresent +
                    ' process=' + [string]$dw.osdProcessRunning + ' error=' + [string]$dw.osdSyncError +
                    ' liveRunValue=' + [string](Get-OsdRunValue) + ' liveProcess=' + [string](Get-OsdProcessRunning))
            }

            # The renderer can exit on its own (Core restart, exhausted backoff) while the flag
            # stays on, so the UI must reconcile the process, not just the last click.
            Get-Process -Name 'NUCFix.Osd' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
            $null = Wait-Dump $dumpWrite { param($d) $d.osdProcessRunning -eq $false } 8
            $relaunch = Wait-Dump $dumpWrite { param($d) $d.osdProcessRunning -eq $true } 20
            if ($relaunch -ne $null -and (Get-OsdProcessRunning) -and (Get-OsdRunValue) -ne $null) {
                Pass 'ui relaunches a renderer that exited while the OSD flag stayed on'
            }
            else {
                $rl = Read-Dump $dumpWrite
                Fail ('ui did not relaunch the renderer: dumpProcess=' + [string]$rl.osdProcessRunning +
                    ' liveProcess=' + [string](Get-OsdProcessRunning) + ' error=' + [string]$rl.osdSyncError)
            }
        }
    }
    finally {
        if ($uiWrite -ne $null -and -not $uiWrite.HasExited) {
            try {
                $uiWrite.CloseMainWindow() | Out-Null
                $uiWrite.WaitForExit(3000) | Out-Null
            } catch {
            }
            if (-not $uiWrite.HasExited) { Stop-Proc $uiWrite }
        }
    }
    if ($uiWrite -ne $null -and $uiWrite.HasExited -and $uiWrite.ExitCode -eq 0) { Pass 'ui write process closed cleanly' } else { Fail 'ui write process did not close cleanly' }
    $uiWrite = $null

    Start-Sleep -Seconds 1
    Invoke-CoreRefresh
    $uiSnap = (Get-Snap).snapshot
    $desiredOk = $true
    $liveOk = $true
    foreach ($item in $uiOrder) {
        $expected = [string]$uiTargets[$item]
        if ([string]$uiSnap.desired.$item -ne $expected) { $desiredOk = $false }
    }
    if ((Get-LiveValue $uiSnap 'profile') -ne [string]$uiTargets.profile) { $liveOk = $false }
    if ((Get-LiveValue $uiSnap 'whisperMode') -ne [string]$uiTargets.whisperMode) { $liveOk = $false }
    if ((Get-LiveValue $uiSnap 'whisperFps') -ne [string]$uiTargets.whisperFps) { $liveOk = $false }
    if ((Get-LiveValue $uiSnap 'batteryMode') -ne [string]$uiTargets.batteryMode) { $liveOk = $false }
    if ((Get-LiveValue $uiSnap 'batteryChargeLimit') -ne [string]$uiTargets.batteryChargeLimit) { $liveOk = $false }
    if ((Get-ProfileValue $uiSnap 'Balanced') -ne [string]$uiTargets.profileConfig) { $liveOk = $false }
    if ((Get-PowerWallValue $uiSnap 'BatterySaver') -ne [string]$uiTargets.cpuPower) { $liveOk = $false }
    if ((Get-GpuPowerWallValue $uiSnap 'BatterySaver') -ne [string]$uiTargets.gpuPower) { $liveOk = $false }
    if ((Get-LiveValue $uiSnap 'keyWinLock') -ne [string]$uiTargets.keyWinLock) { $liveOk = $false }
    if ((Get-LiveValue $uiSnap 'keyFnLock') -ne [string]$uiTargets.keyFnLock) { $liveOk = $false }
    if ((Get-LiveValue $uiSnap 'keyOsd') -ne [string]$uiTargets.keyOsd) { $liveOk = $false }
    if ((Get-LiveValue $uiSnap 'displayMode') -ne [string]$uiTargets.displayMode) { $liveOk = $false }
    if ((Get-LiveValue $uiSnap 'displayModeManagement') -ne [string]$uiTargets.displayModeManagement) { $liveOk = $false }
    if ((Get-LiveValue $uiSnap 'keyboardLedsEnabled') -ne [string]$uiTargets.keyboardLedsEnabled) { $liveOk = $false }
    if ((Get-LiveValue $uiSnap 'keyboardColor') -ne [string]$uiTargets.keyboardColor) { $liveOk = $false }
    if ((Get-LiveValue $uiSnap 'keyboardBrightnessAc') -ne [string]$uiTargets.keyboardBrightnessAc) { $liveOk = $false }
    if ((Get-LiveValue $uiSnap 'keyboardBrightnessDc') -ne [string]$uiTargets.keyboardBrightnessDc) { $liveOk = $false }
    if ((Get-LiveValue $uiSnap 'keyboardIdleTimerAc') -ne [string]$uiTargets.keyboardIdleTimerAc) { $liveOk = $false }
    if ((Get-LiveValue $uiSnap 'keyboardIdleTimerDc') -ne [string]$uiTargets.keyboardIdleTimerDc) { $liveOk = $false }
    if ((Get-LiveValue $uiSnap 'lightbarColorAc') -ne [string]$uiTargets.lightbarColorAc) { $liveOk = $false }
    if ((Get-LiveValue $uiSnap 'lightbarColorDc') -ne [string]$uiTargets.lightbarColorDc) { $liveOk = $false }
    if ([string]$uiSnap.lightbarEffectAc -ne [string]$uiTargets.lightbarEffectAc) { $liveOk = $false }
    if ([string]$uiSnap.lightbarEffectDc -ne [string]$uiTargets.lightbarEffectDc) { $liveOk = $false }
    if ((Get-LiveValue $uiSnap 'lightbarBreathing') -ne [string]$uiTargets.lightbarBreathing) { $liveOk = $false }
    if ((Get-LiveValue $uiSnap 'lightbarIdleTimerAc') -ne [string]$uiTargets.lightbarIdleTimerAc) { $liveOk = $false }
    if ((Get-LiveValue $uiSnap 'lightbarIdleTimerDc') -ne [string]$uiTargets.lightbarIdleTimerDc) { $liveOk = $false }
    $uiPower = Get-VendorPower
    if ($uiPower -eq $null -or [int]$uiPower -ne 1) { $liveOk = $false }
    if ($desiredOk -and $liveOk) {
        Pass 'ui writes updated desired state, profiles, custom battery limit, keys, display mode and keyboard lighting'
    }
    else {
        Fail ('ui write state: desiredOk=' + [string]$desiredOk + ' liveOk=' + [string]$liveOk + ' profile=' + [string]$uiSnap.profile + ' whisper=' + [string]$uiSnap.whisperMode + '/' + [string]$uiSnap.whisperFps + ' battery=' + [string]$uiSnap.batteryMode + '/' + [string]$uiSnap.batteryCharge + ' balanced=' + (Get-ProfileValue $uiSnap 'Balanced') + ' keys=' + (Get-LiveValue $uiSnap 'keyWinLock') + '/' + (Get-LiveValue $uiSnap 'keyFnLock') + ' display=' + (Get-LiveValue $uiSnap 'displayMode') + ' displayExpected=' + [string]$uiTargets.displayMode + ' lighting=' + (Get-LiveValue $uiSnap 'keyboardLedsEnabled') + '/' + (Get-LiveValue $uiSnap 'keyboardColor') + '/' + (Get-LiveValue $uiSnap 'keyboardBrightnessAc') + '/' + (Get-LiveValue $uiSnap 'keyboardBrightnessDc') + ' Power=' + [string]$uiPower)
    }

    if (-not (Restore-Perf)) { throw 'performance restore after ui writes failed' }
    $afterUi = (Get-Snap).snapshot
    $restoreMismatch = @(Test-PerfRestored $afterUi)
    if ($restoreMismatch.Count -eq 0) { Pass 'performance restored after ui writes' }
    else { throw ('performance state after ui writes: ' + ($restoreMismatch -join '; ')) }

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
        if ([string]$d1.metricsStaleNote -eq '') { Pass 'a live push carries no stale banner' }
        else { Fail ('stale banner on a live push: ' + [string]$d1.metricsStaleNote) }
        if ($d1.page -eq 'control' -and [int]$d1.tiles -eq 6 -and [int]$d1.tilePending -eq 0 -and [int]$d1.tileReady -eq 6 -and [int]$d1.tileUnsupported -eq 0 -and [int]$d1.tileUnknown -eq 0 -and [int]$d1.catalogItems -eq 24 -and [int]$d1.catalogTakenOver -eq 21 -and [int]$d1.profileCount -eq 3 -and [int]$d1.profileConfigRows -eq 3 -and [int]$d1.lightingRowCount -eq 13 -and $d1.profileConfigLocked -eq $false) {
            Pass 'ui control page shows six ready groups and no pending group'
        }
        else {
            Fail ('ui control page structure: page=' + [string]$d1.page + ' tiles=' + [string]$d1.tiles + ' pending=' + [string]$d1.tilePending + ' ready=' + [string]$d1.tileReady + ' unsupported=' + [string]$d1.tileUnsupported + ' unknown=' + [string]$d1.tileUnknown + ' catalog=' + [string]$d1.catalogItems + '/' + [string]$d1.catalogTakenOver + ' lightingRows=' + [string]$d1.lightingRowCount + ' profileConfigRows=' + [string]$d1.profileConfigRows)
        }
        if ((Normalize-Bool $d1.keyWinLockKnown) -eq 'true' -and (Normalize-Bool $d1.keyFnLockKnown) -eq 'true' -and
            (Normalize-Bool $d1.keyOsdKnown) -eq 'true' -and
            (Normalize-Bool $d1.keyWinLock) -eq [string]$script:perfOriginals.keyWinLock -and
            (Normalize-Bool $d1.keyFnLock) -eq [string]$script:perfOriginals.keyFnLock -and
            (Normalize-Bool $d1.keyOsd) -eq [string]$script:perfOriginals.keyOsd -and
            (Normalize-Bool $d1.displayModeKnown) -eq 'true' -and
            [string]$d1.displayMode -eq [string]$script:perfOriginals.displayMode) {
            Pass ('ui reports shortcut keys, OSD and display mode known and restored: keyWinLock=' + (Normalize-Bool $d1.keyWinLock) + ' keyFnLock=' + (Normalize-Bool $d1.keyFnLock) + ' keyOsd=' + (Normalize-Bool $d1.keyOsd) + ' display=' + [string]$d1.displayMode)
        }
        else {
            Fail ('ui shortcut key and display state: keyWinLock=' + [string]$d1.keyWinLock + '/' + [string]$d1.keyWinLockKnown + ' keyFnLock=' + [string]$d1.keyFnLock + '/' + [string]$d1.keyFnLockKnown + ' keyOsd=' + [string]$d1.keyOsd + '/' + [string]$d1.keyOsdKnown + ' display=' + [string]$d1.displayMode + '/' + [string]$d1.displayModeKnown + ' expected=' + [string]$script:perfOriginals.keyWinLock + '/' + [string]$script:perfOriginals.keyFnLock + '/' + [string]$script:perfOriginals.keyOsd + '/' + [string]$script:perfOriginals.displayMode)
        }
        $osdRunNow = Get-OsdRunValue
        $osdRunExpected = $script:perfOriginals.osdRunValue
        $osdRunMatches = ($osdRunNow -eq $null -and $osdRunExpected -eq $null) -or
            ($osdRunNow -ne $null -and $osdRunExpected -ne $null -and [string]$osdRunNow -eq [string]$osdRunExpected)
        if ($osdRunMatches -and (Get-OsdProcessRunning) -eq [bool]$script:perfOriginals.osdProcessRunning) {
            Pass 'ui left the OSD run value and renderer exactly as it found them'
        }
        else {
            Fail ('osd autostart restore: runValue=' + [string]$osdRunNow + ' expected=' + [string]$osdRunExpected +
                ' process=' + [string](Get-OsdProcessRunning) + ' expected=' + [string]$script:perfOriginals.osdProcessRunning)
        }
        if ((Normalize-Bool $d1.keyboardLedsEnabledKnown) -eq 'true' -and
            (Normalize-Bool $d1.keyboardColorKnown) -eq 'true' -and
            (Normalize-Bool $d1.keyboardBrightnessKnown) -eq 'true' -and
            (Normalize-Bool $d1.keyboardIdleTimerKnown) -eq 'true' -and
            (Normalize-Bool $d1.keyboardLedsEnabled) -eq [string]$script:perfOriginals.keyboardLedsEnabled -and
            [string]$d1.keyboardColor -eq [string]$script:perfOriginals.keyboardColor -and
            [string]$d1.keyboardColorRequested -eq [string]$script:perfOriginals.keyboardColorInput -and
            [string]$d1.lightingSelectedColor -eq [string]$script:perfOriginals.keyboardColorInput -and
            [string]$d1.keyboardBrightnessAc -eq [string]$script:perfOriginals.keyboardBrightnessAc -and
            [string]$d1.keyboardBrightnessDc -eq [string]$script:perfOriginals.keyboardBrightnessDc -and
            [string]$d1.keyboardIdleTimerAc -eq [string]$script:perfOriginals.keyboardIdleTimerAc -and
            [string]$d1.keyboardIdleTimerDc -eq [string]$script:perfOriginals.keyboardIdleTimerDc -and
            (Normalize-Bool $d1.keyboardEffectKnown) -eq 'true' -and
            (Normalize-Bool $d1.powerKnown) -eq 'true') {
            Pass ('ui reports keyboard lighting/idle known and restored: ' +
                (Normalize-Bool $d1.keyboardLedsEnabled) + '/' + [string]$d1.keyboardColor +
                '/' + [string]$d1.keyboardBrightnessAc + '/' + [string]$d1.keyboardBrightnessDc +
                '/idle=' + [string]$d1.keyboardIdleTimerAc + '/' + [string]$d1.keyboardIdleTimerDc +
                '/input=' + [string]$d1.keyboardColorRequested +
                ' plugged=' + (Normalize-Bool $d1.powerPluggedIn))
        }
        else {
            Fail ('ui keyboard lighting state: enabled=' + [string]$d1.keyboardLedsEnabled + '/' + [string]$d1.keyboardLedsEnabledKnown +
                ' color=' + [string]$d1.keyboardColor + '/' + [string]$d1.keyboardColorKnown +
                ' input=' + [string]$d1.keyboardColorRequested + '/' + [string]$d1.lightingSelectedColor +
                ' brightness=' + [string]$d1.keyboardBrightnessAc + '/' + [string]$d1.keyboardBrightnessDc + '/' + [string]$d1.keyboardBrightnessKnown +
                ' idle=' + [string]$d1.keyboardIdleTimerAc + '/' + [string]$d1.keyboardIdleTimerDc + '/' + [string]$d1.keyboardIdleTimerKnown +
                ' effect=' + [string]$d1.keyboardEffect + '/' + [string]$d1.keyboardEffectKnown +
                ' plugged=' + [string]$d1.powerPluggedIn + '/' + [string]$d1.powerKnown +
                ' expected=' + [string]$script:perfOriginals.keyboardLedsEnabled + '/' +
                [string]$script:perfOriginals.keyboardColor + '/' + [string]$script:perfOriginals.keyboardColorInput +
                '/' + [string]$script:perfOriginals.keyboardBrightnessAc + '/' + [string]$script:perfOriginals.keyboardBrightnessDc +
                '/idle=' + [string]$script:perfOriginals.keyboardIdleTimerAc + '/' + [string]$script:perfOriginals.keyboardIdleTimerDc)
        }
        if ([int]$d1.messageCount -ge 1 -and -not [string]::IsNullOrEmpty([string]$d1.lastMessage) -and (@('Ok', 'Wait', 'Error') -contains [string]$d1.lastMessageLevel)) {
            Pass 'ui message bar carries a live backend message'
        }
        else {
            Fail ('ui message bar: count=' + [string]$d1.messageCount + ' last=' + [string]$d1.lastMessage + ' level=' + [string]$d1.lastMessageLevel)
        }
        if ($d1.defaultsState -eq 'ready' -and [int]$d1.defaultsEntries -eq 10 -and [int]$d1.defaultsConfirmations -eq 0) {
            Pass 'ui defaults file is ready and untouched'
        }
        else {
            Fail ('ui defaults state: state=' + [string]$d1.defaultsState + ' entries=' + [string]$d1.defaultsEntries + ' confirmations=' + [string]$d1.defaultsConfirmations)
        }
        $snapBefore = [int]$d1.snapshots
        Start-Sleep -Seconds 3
        $d1b = Read-Dump $dump1
        if ($d1b -ne $null -and [int]$d1b.snapshots -gt $snapBefore) { Pass 'snapshots keep arriving' }
        else { Fail 'snapshots did not advance' }
    }
    if ($ui1 -ne $null -and -not $ui1.HasExited) { Pass 'ui process alive while streaming' } else { Fail 'ui process exited while streaming' }

    Step 'ui monitor page shows hardware telemetry'
    if ($ui1 -eq $null -or $ui1.HasExited) {
        Fail 'monitor page skipped: no ui'
    }
    else {
        if (-not (Invoke-UiElement $ui1.Id 'OpenMonitorButton')) {
            Fail 'could not open the monitor page'
        }
        else {
            $dm = Wait-Dump $dump1 { param($d) $d.page -eq 'monitor' -and [int]$d.monitorCells -eq 32 } 10
            if ($dm -eq $null) {
                $dmLast = Read-Dump $dump1
                Fail ('monitor page did not expose hardware cells: page=' + [string]$dmLast.page + ' cells=' + [string]$dmLast.monitorCells)
            }
            else {
                if ([int]$dm.monitorFilled -ge 6 -and $dm.monitorRawExpanded -eq $false) {
                    Pass ('monitor hardware: ' + [string]$dm.monitorFilled + '/' + [string]$dm.monitorCells + ' cells, raw collapsed')
                }
                else {
                    Fail ('monitor hardware: filled=' + [string]$dm.monitorFilled + '/' + [string]$dm.monitorCells + ' raw=' + [string]$dm.monitorRawExpanded)
                }
                if ([string]::IsNullOrEmpty([string]$dm.monitorMemUsage) -or [string]$dm.monitorMemUsage -eq '—') {
                    Fail ('monitor memory usage missing: ' + [string]$dm.monitorMemUsage)
                }
                else { Pass ('monitor memory usage: ' + [string]$dm.monitorMemUsage) }
                if (-not (Invoke-UiElement $ui1.Id 'MonitorRawToggle')) {
                    Fail 'could not toggle the raw dump'
                }
                else {
                    $dt = Wait-Dump $dump1 { param($d) $d.monitorRawExpanded -eq $true } 5
                    if ($dt -eq $null) { Fail 'monitor raw toggle did not expand' }
                    else { Pass 'monitor raw dump expands on demand' }
                }
                $null = Invoke-UiElement $ui1.Id 'MonitorBack'
                $db = Wait-Dump $dump1 { param($d) $d.page -eq 'control' } 5
                if ($db -eq $null) { Fail 'monitor page did not return to control' }
            }
        }
    }

    if ($d1 -ne $null -and (Capture-Ui $ui1.Id $shot)) { Pass ('screenshot saved (control page): ' + $shot) } else { Fail 'screenshot failed' }

    Step 'ui opens the lighting page from the control grid'
    if ($ui1 -eq $null) {
        Fail 'lighting page navigation skipped: no ui'
    }
    else {
        if (-not (Invoke-UiElement $ui1.Id 'Tile.lighting')) {
            Fail 'could not invoke the lighting tile'
        }
        else {
            $dl = Wait-Dump $dump1 { param($d) $d.page -eq 'lighting' -and $d.group -eq 'lighting' -and [int]$d.lightingRowCount -eq 13 } 10
            if ($dl -eq $null) {
                $dlLast = Read-Dump $dump1
                Fail ('lighting page did not open: page=' + [string]$dlLast.page + ' group=' + [string]$dlLast.group + ' rows=' + [string]$dlLast.lightingRowCount)
            }
            else {
                $lbMasterExpected = 'true'
                if ([string]$script:perfOriginals.lightbarColorAc -eq '0|0|0' -and
                    [string]$script:perfOriginals.lightbarEffectAc -eq 'Monocolor' -and
                    [string]$script:perfOriginals.lightbarColorDc -eq '0|0|0' -and
                    [string]$script:perfOriginals.lightbarEffectDc -eq 'Monocolor') { $lbMasterExpected = 'false' }
                if ((Normalize-Bool $dl.keyboardLedsEnabledKnown) -eq 'true' -and
                    (Normalize-Bool $dl.keyboardColorKnown) -eq 'true' -and
                    (Normalize-Bool $dl.keyboardBrightnessKnown) -eq 'true' -and
                    (Normalize-Bool $dl.keyboardIdleTimerKnown) -eq 'true' -and
                    (Normalize-Bool $dl.keyboardLedsEnabled) -eq [string]$script:perfOriginals.keyboardLedsEnabled -and
                    [string]$dl.keyboardColor -eq [string]$script:perfOriginals.keyboardColor -and
                    [string]$dl.keyboardColorRequested -eq [string]$script:perfOriginals.keyboardColorInput -and
                    [string]$dl.lightingSelectedColor -eq [string]$script:perfOriginals.keyboardColorInput -and
                    [string]$dl.keyboardBrightnessAc -eq [string]$script:perfOriginals.keyboardBrightnessAc -and
                    [string]$dl.keyboardBrightnessDc -eq [string]$script:perfOriginals.keyboardBrightnessDc -and
                    [string]$dl.keyboardIdleTimerAc -eq [string]$script:perfOriginals.keyboardIdleTimerAc -and
                    [string]$dl.keyboardIdleTimerDc -eq [string]$script:perfOriginals.keyboardIdleTimerDc -and
                    (Normalize-Bool $dl.lightbarProfileKnown) -eq 'true' -and
                    [string]$dl.lightbarColorAc -eq [string]$script:perfOriginals.lightbarColorAc -and
                    [string]$dl.lightbarColorDc -eq [string]$script:perfOriginals.lightbarColorDc -and
                    [string]$dl.lightbarEffectAc -eq [string]$script:perfOriginals.lightbarEffectAc -and
                    [string]$dl.lightbarEffectDc -eq [string]$script:perfOriginals.lightbarEffectDc -and
                    [string]$dl.lightbarSwitchEnabled -eq $lbMasterExpected) {
                    Pass ('lighting page shows the restored state and saved color request: ' +
                        (Normalize-Bool $dl.keyboardLedsEnabled) + '/' + [string]$dl.keyboardColor +
                        '/' + [string]$dl.keyboardBrightnessAc + '/' + [string]$dl.keyboardBrightnessDc +
                        '/idle=' + [string]$dl.keyboardIdleTimerAc + '/' + [string]$dl.keyboardIdleTimerDc +
                        '/input=' + [string]$dl.keyboardColorRequested +
                        ' lightbar=' + [string]$dl.lightbarColorAc + '/' + [string]$dl.lightbarColorDc +
                        '/' + [string]$dl.lightbarEffectAc + '/' + [string]$dl.lightbarEffectDc +
                        '/master=' + [string]$dl.lightbarSwitchEnabled)
                }
                else {
                    Fail ('lighting page state: enabled=' + [string]$dl.keyboardLedsEnabled + '/' + [string]$dl.keyboardLedsEnabledKnown +
                        ' color=' + [string]$dl.keyboardColor + ' input=' + [string]$dl.keyboardColorRequested + '/' + [string]$dl.lightingSelectedColor +
                        ' brightness=' + [string]$dl.keyboardBrightnessAc + '/' + [string]$dl.keyboardBrightnessDc +
                        ' idle=' + [string]$dl.keyboardIdleTimerAc + '/' + [string]$dl.keyboardIdleTimerDc +
                        ' lightbar=' + [string]$dl.lightbarColorAc + '/' + [string]$dl.lightbarColorDc +
                        '/' + [string]$dl.lightbarEffectAc + '/' + [string]$dl.lightbarEffectDc +
                        '/master=' + [string]$dl.lightbarSwitchEnabled + ' expected=' + [string]$script:perfOriginals.keyboardLedsEnabled + '/' +
                        [string]$script:perfOriginals.keyboardColor + '/' + [string]$script:perfOriginals.keyboardColorInput + '/' +
                        [string]$script:perfOriginals.keyboardBrightnessAc + '/' + [string]$script:perfOriginals.keyboardBrightnessDc +
                        '/idle=' + [string]$script:perfOriginals.keyboardIdleTimerAc + '/' + [string]$script:perfOriginals.keyboardIdleTimerDc +
                        '/lightbar=' + [string]$script:perfOriginals.lightbarColorAc + '/' + [string]$script:perfOriginals.lightbarColorDc +
                        '/' + [string]$script:perfOriginals.lightbarEffectAc + '/' + [string]$script:perfOriginals.lightbarEffectDc +
                        '/master=' + $lbMasterExpected)
                }
                if (Capture-Ui $ui1.Id $shotLighting) { Pass ('screenshot saved (lighting page): ' + $shotLighting) } else { Fail 'lighting page screenshot failed' }
                if (Scroll-UiToBottom $ui1.Id) {
                    if (Capture-Ui $ui1.Id $shotLightbar) { Pass ('screenshot saved (lightbar section): ' + $shotLightbar) } else { Fail 'lightbar section screenshot failed' }
                }
                else { Fail 'could not scroll the lighting page to the lightbar section' }
                $null = Invoke-UiElement $ui1.Id 'SettingsBack'
                $null = Wait-Dump $dump1 { param($d) $d.page -eq 'control' } 5
            }
        }
    }

    Step 'ui opens the shortcuts page from the control grid'
    if ($ui1 -eq $null) {
        Fail 'shortcuts page navigation skipped: no ui'
    }
    else {
        if (-not (Invoke-UiElement $ui1.Id 'Tile.shortcuts')) {
            Fail 'could not invoke the shortcuts tile'
        }
        else {
            $ds = Wait-Dump $dump1 { param($d) $d.page -eq 'settings' -and $d.group -eq 'shortcuts' -and [int]$d.shortcutRowCount -eq 9 } 10
            if ($ds -eq $null) {
                $dsLast = Read-Dump $dump1
                Fail ('shortcuts page did not open with nine rows: page=' + [string]$dsLast.page +
                    ' group=' + [string]$dsLast.group + ' rows=' + [string]$dsLast.shortcutRowCount)
            }
            else {
                if ((Normalize-Bool $ds.keyWinLockKnown) -eq 'true' -and
                    (Normalize-Bool $ds.keyFnLockKnown) -eq 'true' -and
                    (Normalize-Bool $ds.keyTouchpadLockKnown) -eq 'true' -and
                    (Normalize-Bool $ds.keyOsdKnown) -eq 'true' -and
                    (Normalize-Bool $ds.keyWinLock) -eq [string]$script:perfOriginals.keyWinLock -and
                    (Normalize-Bool $ds.keyFnLock) -eq [string]$script:perfOriginals.keyFnLock -and
                    (Normalize-Bool $ds.keyTouchpadLock) -eq [string]$script:perfOriginals.keyTouchpadLock -and
                    (Normalize-Bool $ds.keyOsd) -eq [string]$script:perfOriginals.keyOsd) {
                    Pass ('shortcuts page shows four restored switches: ' +
                        (Normalize-Bool $ds.keyWinLock) + '/' + (Normalize-Bool $ds.keyFnLock) + '/' +
                        (Normalize-Bool $ds.keyTouchpadLock) + '/' + (Normalize-Bool $ds.keyOsd))
                }
                else {
                    Fail ('shortcuts page state: keys=' + [string]$ds.keyWinLock + '/' + [string]$ds.keyFnLock +
                        '/' + [string]$ds.keyTouchpadLock +
                        ' osd=' + [string]$ds.keyOsd + '/' + [string]$ds.keyOsdKnown +
                        ' expected=' + [string]$script:perfOriginals.keyWinLock + '/' +
                        [string]$script:perfOriginals.keyFnLock + '/' + [string]$script:perfOriginals.keyTouchpadLock +
                        '/' + [string]$script:perfOriginals.keyOsd)
                }
                $null = Invoke-UiElement $ui1.Id 'Setting.osdFullscreen.true'
                $null = Invoke-UiElement $ui1.Id 'SettingsApply'
                $pfOn = Wait-Dump $dump1 { param($d) $d.osdShowInFullscreen -eq $true } 10
                $regOn = Get-ItemProperty -Path 'HKCU:\Software\NUCFix' -Name 'OsdShowInFullscreen' -ErrorAction SilentlyContinue
                if ($pfOn -ne $null -and $regOn -ne $null -and [int]$regOn.OsdShowInFullscreen -eq 1) {
                    Pass 'fullscreen preference applies to HKCU and the dump follows'
                } else {
                    Fail 'fullscreen preference did not reach HKCU or the dump'
                }
                $null = Invoke-UiElement $ui1.Id 'Setting.osdFullscreen.false'
                $null = Invoke-UiElement $ui1.Id 'SettingsApply'
                $pfOff = Wait-Dump $dump1 { param($d) $d.osdShowInFullscreen -eq $false } 10
                $regOff = Get-ItemProperty -Path 'HKCU:\Software\NUCFix' -Name 'OsdShowInFullscreen' -ErrorAction SilentlyContinue
                if ($pfOff -ne $null -and $regOff -ne $null -and [int]$regOff.OsdShowInFullscreen -eq 0) {
                    Pass 'fullscreen preference off writes dword 0'
                } else {
                    Fail 'fullscreen preference off did not reach HKCU or the dump'
                }
                # The touchpad toggle-key row is a Core write with enable-switch polarity:
                # buttons carry UI semantics, the dump carries lock semantics.
                $tpLockOriginal = ((Normalize-Bool $ds.keyTouchpadLock) -eq 'true')
                $tpUiOriginal = 'true'
                if ($tpLockOriginal) { $tpUiOriginal = 'false' }
                $tpUiTarget = 'false'
                if ($tpUiOriginal -eq 'false') { $tpUiTarget = 'true' }
                $tpWantLock = '$true'
                if ($tpUiTarget -eq 'true') { $tpWantLock = '$false' }
                $tpBlock = [scriptblock]::Create('param($d) $d.keyTouchpadLock -eq ' + $tpWantLock)
                $null = Invoke-UiElement $ui1.Id ('Setting.keyTouchpadLock.' + $tpUiTarget)
                $null = Invoke-UiElement $ui1.Id 'SettingsApply'
                $tpDone = Wait-Dump $dump1 $tpBlock 10
                if ($tpDone -ne $null) {
                    Pass 'touchpad toggle-key write reaches the vendor and the dump follows'
                } else {
                    Fail 'touchpad toggle-key write did not reach the dump'
                }
                # Same-key vendor debounce: keep the restore write a full second apart.
                Start-Sleep -Milliseconds 1100
                $tpBackBlock = [scriptblock]::Create('param($d) $d.keyTouchpadLock -eq $' + $tpLockOriginal.ToString().ToLowerInvariant())
                $null = Invoke-UiElement $ui1.Id ('Setting.keyTouchpadLock.' + $tpUiOriginal)
                $null = Invoke-UiElement $ui1.Id 'SettingsApply'
                $tpBack = Wait-Dump $dump1 $tpBackBlock 10
                if ($tpBack -ne $null) {
                    Pass 'touchpad toggle-key restored to its original lock state'
                } else {
                    Fail 'touchpad toggle-key restore did not reach the dump'
                }
                # The numpad row is a local system effect, so the verdict is the real NumLock
                # toggle read independently of the UI, not a vendor flag.
                $script:numLockOriginal = Get-SystemNumLock
                $numLockOriginal = $script:numLockOriginal
                $numLockTarget = 'true'
                if ($numLockOriginal) { $numLockTarget = 'false' }
                $numLockWant = ($numLockTarget -eq 'true')
                $nlClick = Invoke-UiElement $ui1.Id ('Setting.numLock.' + $numLockTarget)
                $nlApply = Invoke-UiElement $ui1.Id 'SettingsApply'
                $nlDone = $false
                $deadline = (Get-Date).AddSeconds(10)
                while ((Get-Date) -lt $deadline) {
                    if ((Get-SystemNumLock) -eq $numLockWant) { $nlDone = $true; break }
                    Start-Sleep -Milliseconds 200
                }
                $nlDumpOk = $false
                $deadline = (Get-Date).AddSeconds(5)
                while ((Get-Date) -lt $deadline) {
                    $nlDump = Read-Dump $dump1
                    if ((Normalize-Bool $nlDump.numLock) -eq $numLockTarget) { $nlDumpOk = $true; break }
                    Start-Sleep -Milliseconds 200
                }
                if ($nlClick -and $nlApply -and $nlDone -and $nlDumpOk) {
                    Pass ('numpad row flips the system NumLock toggle: ' + $numLockOriginal + ' -> ' + $numLockTarget)
                } else {
                    Fail ('numpad row did not flip the system toggle: click=' + $nlClick + ' apply=' + $nlApply +
                        ' live=' + (Get-SystemNumLock) + ' dump=' + [string]$nlDump.numLock +
                        ' dumpOk=' + $nlDumpOk + ' expected=' + $numLockTarget)
                }
                $numLockBack = 'false'
                if ($numLockOriginal) { $numLockBack = 'true' }
                $null = Invoke-UiElement $ui1.Id ('Setting.numLock.' + $numLockBack)
                $null = Invoke-UiElement $ui1.Id 'SettingsApply'
                $nlBack = $false
                $deadline = (Get-Date).AddSeconds(10)
                while ((Get-Date) -lt $deadline) {
                    if ((Get-SystemNumLock) -eq $numLockOriginal) { $nlBack = $true; break }
                    Start-Sleep -Milliseconds 200
                }
                # A missed click must not leave the machine's toggle flipped for the rest of the run.
                if (-not $nlBack) { $nlBack = Set-SystemNumLock $numLockOriginal }
                if ($nlBack) {
                    Pass ('numpad row restored the system NumLock toggle to ' + $numLockOriginal)
                } else {
                    Fail ('numpad row left the system toggle at ' + (Get-SystemNumLock) +
                        ' expected=' + $numLockOriginal)
                }
                if (Capture-Ui $ui1.Id $shotShortcuts) { Pass ('screenshot saved (shortcuts page): ' + $shotShortcuts) } else { Fail 'shortcuts page screenshot failed' }
                $null = Invoke-UiElement $ui1.Id 'SettingsBack'
                $null = Wait-Dump $dump1 { param($d) $d.page -eq 'control' } 5
            }
        }
    }

    Step 'ui opens the display page from the control grid'
    if ($ui1 -eq $null) {
        Fail 'display page navigation skipped: no ui'
    }
    else {
        if (-not (Invoke-UiElement $ui1.Id 'Tile.display')) {
            Fail 'could not invoke the display tile'
        }
        else {
            $dd = Wait-Dump $dump1 { param($d) $d.page -eq 'display' -and $d.group -eq 'display' -and [int]$d.displayRowCount -eq 6 } 10
            if ($dd -eq $null) {
                $ddLast = Read-Dump $dump1
                Fail ('display page did not open with six sections: page=' + [string]$ddLast.page +
                    ' group=' + [string]$ddLast.group + ' rows=' + [string]$ddLast.displayRowCount)
            }
            else {
                $consoleNow = Get-ConsoleState
                $consoleExpected = 'false'
                if ($consoleNow.EnabledPresent) { $consoleExpected = 'true' }
                if ((Normalize-Bool $dd.vendorConsoleKnown) -eq 'true' -and
                    (Normalize-Bool $dd.displayVendorConsole) -eq $consoleExpected -and
                    (Normalize-Bool $dd.displayVendorConsoleRunning) -eq (Normalize-Bool $consoleNow.Running) -and
                    (Normalize-Bool $dd.displayManagementKnown) -eq 'true' -and
                    (Normalize-Bool $dd.displayModeKnown) -eq 'true' -and
                    [string]$dd.displayEditMode -ne '') {
                    Pass ('display page shows component, management, mode and editor: console=' +
                        (Normalize-Bool $dd.displayVendorConsole) + ' running=' + (Normalize-Bool $dd.displayVendorConsoleRunning) +
                        ' edit=' + [string]$dd.displayEditMode)
                }
                else {
                    Fail ('display page state: console=' + [string]$dd.displayVendorConsole + '/' + [string]$dd.vendorConsoleKnown +
                        ' running=' + [string]$dd.displayVendorConsoleRunning + ' expected=' + $consoleExpected +
                        '/' + [string]$consoleNow.Running + ' managementKnown=' + [string]$dd.displayManagementKnown +
                        ' edit=' + [string]$dd.displayEditMode)
                }
                $effectExpected = 'active'
                if ((Normalize-Bool $dd.vendorConsoleKnown) -ne 'true') { $effectExpected = 'unknown' }
                elseif ($consoleExpected -ne 'true') { $effectExpected = 'blocked' }
                elseif ((Normalize-Bool $dd.displayManagement) -ne 'true') { $effectExpected = 'management-off' }
                elseif ((Normalize-Bool $consoleNow.Running) -ne 'true') { $effectExpected = 'enabled-idle' }
                if ([string]$dd.displayEffectState -eq $effectExpected -and [string]$dd.displayEffectText -ne '') {
                    Pass ('display effect state matches the live component and management: ' + [string]$dd.displayEffectState)
                }
                else {
                    Fail ('display effect state: got=' + [string]$dd.displayEffectState + ' expected=' + $effectExpected +
                        ' text=' + [string]$dd.displayEffectText)
                }
                if (Capture-Ui $ui1.Id $shotDisplay) { Pass ('screenshot saved (display page): ' + $shotDisplay) } else { Fail 'display page screenshot failed' }
                $null = Scroll-UiToBottom $ui1.Id
                if ((Test-UiElementVisible $ui1.Id 'Display.Recover') -and (Capture-Ui $ui1.Id $shotDisplayRecover)) {
                    Pass ('screenshot saved (display recover section): ' + $shotDisplayRecover)
                }
                else { Fail 'display recover button is not on screen after scrolling' }
                $null = Invoke-UiElement $ui1.Id 'SettingsBack'
                $null = Wait-Dump $dump1 { param($d) $d.page -eq 'control' } 5
            }
        }
    }

    Step 'ui opens the fan page from the control grid'
    if ($ui1 -eq $null) {
        Fail 'fan page navigation skipped: no ui'
    }
    else {
        $refreshBeforeFan = [int](Read-Dump $dump1).refreshCount
        if (-not (Invoke-UiElement $ui1.Id 'Tile.fan')) {
            Fail 'could not invoke the fan tile'
        }
        else {
            $df = Wait-Dump $dump1 { param($d) $d.page -eq 'fan' -and $d.group -eq 'fan' -and -not [string]::IsNullOrEmpty([string]$d.fanProfileSummary) } 10
            $fanRefresh = Wait-Dump $dump1 {
                param($d) [int]$d.refreshCount -ge $refreshBeforeFan + 1 -and $d.lastRefreshOutcome -eq 'fresh'
            } 10
            if ($fanRefresh -eq $null) { Fail 'fan page open did not refresh the curve blob' }
            else { Pass ('fan page open refreshed the curve blob: ' + $refreshBeforeFan + ' -> ' + [int]$fanRefresh.refreshCount) }
            if ($df -eq $null) {
                $dfLast = Read-Dump $dump1
                Fail ('fan page did not open: page=' + [string]$dfLast.page + ' group=' + [string]$dfLast.group + ' summary=' + [string]$dfLast.fanProfileSummary)
            }
            else {
                $fanSummary = [string]$df.fanProfileSummary
                $fanPowerStr = [string]$df.fanPower
                $fanPowerUnknown = ($fanPowerStr.IndexOf('未知') -ge 0)
                $useDcSummary = ($fanPowerStr.IndexOf('电池') -ge 0)
                $fanModeLabel = {
                    param([int]$m)
                    if ($m -eq 1) { return '性能' }
                    if ($m -eq 2) { return '标准' }
                    if ($m -eq 3) { return '静音' }
                    return '—'
                }
                $fanRowsOk = -not [string]::IsNullOrEmpty($fanSummary)
                $fanDetail = @()
                foreach ($idx in @('Performance', 'Balanced', 'BatterySaver')) {
                    $orig = [string]$script:perfOriginals.profiles[$idx]
                    $parts = $orig.Split('|')
                    $title = if ($idx -eq 'Performance') { '性能' } elseif ($idx -eq 'Balanced') { '平衡' } else { '省电' }
                    if ($parts.Count -ne 5) {
                        $fanRowsOk = $false
                    }
                    else {
                        $expectedToken = if ($fanPowerUnknown) {
                            $title + '：' + (& $fanModeLabel ([int]$parts[2])) + '/' + (& $fanModeLabel ([int]$parts[4]))
                        }
                        else {
                            $modeVal = if ($useDcSummary) { [int]$parts[4] } else { [int]$parts[2] }
                            $title + '：' + (& $fanModeLabel $modeVal)
                        }
                        $fanDetail += $expectedToken
                        if ($fanSummary.IndexOf($expectedToken) -lt 0) { $fanRowsOk = $false }
                    }
                }
                if ($fanRowsOk -and (Normalize-Bool $df.fanCurveDefaultsKnown) -eq 'true' -and
                    [int]$df.fanCurveTableCount -eq 12) {
                    Pass ('fan page shows the restored fan strategy summary and the vendor default curve: ' + $fanSummary)
                }
                else {
                    Fail ('fan page state: summary=' + $fanSummary + ' expected=' + ($fanDetail -join ' · ') + ' curveKnown=' + [string]$df.fanCurveDefaultsKnown +
                        ' tables=' + [string]$df.fanCurveTableCount)
                }
                if ([string]$df.fanRpm -ne '风扇转速 —') { Pass ('fan page shows live rpm: ' + [string]$df.fanRpm) }
                else { Fail 'fan page rpm is unknown' }

                # The UI holds the single pipe slot, so the expectations come from the registry
                # blobs and the dump; CoreCli calls are impossible until the UI exits.
                $uiBaseBlob = Get-FanCurveBaselineBlob
                $uiBase1 = Get-FanCurveBlobTable $uiBaseBlob 1 'Cpu'
                $uiBlobNow = Get-FanCurveBlob
                $uiCustomText = 'false'
                if ($uiBlobNow -ne $null -and ($uiBlobNow[1] -band 1) -ne 0) { $uiCustomText = 'true' }
                $uiLive = $uiBase1
                if ($uiCustomText -eq 'true') { $uiLive = Get-FanCurveBlobTable $uiBlobNow 1 'Cpu' }
                if ($uiLive -eq $null -or $uiBase1 -eq $null) {
                    Fail 'fan curve baseline value is missing from the registry'
                }
                else {
                    # The page hides row 0 and the all-sentinel padding rows; its table row count
                    # is the last row that still carries a threshold or duty value.
                    $uiVisible = 0
                    for ($i = 15; $i -ge 1; $i--) {
                        if ([int]$uiLive.up[$i] -ne 255 -or [int]$uiLive.down[$i] -ne 255) { $uiVisible = $i; break }
                    }
                    $uiValidRows = 0
                    while ($uiValidRows -lt 16 -and [int]$uiLive.up[$uiValidRows] -ne 255) { $uiValidRows++ }
                    $uiRow1Text = Format-FanCurveRowText $uiLive 1
                    if ((Normalize-Bool $df.fanCurveKnown) -eq 'true' -and
                        [int]$df.fanCurveMode -eq 1 -and [string]$df.fanCurveType -eq 'Cpu' -and
                        [int]$df.fanCurveRowCount -eq $uiVisible -and
                        [int]$df.fanCurveSelectedRow -eq 1 -and [int]$df.fanCurveStaged -eq 0 -and
                        (Normalize-Bool $df.fanCurveLocked) -eq 'false' -and
                        (Normalize-Bool $df.fanCurveCustomized) -eq $uiCustomText -and
                        [string]$df.fanCurveRowText -eq $uiRow1Text) {
                        Pass ('fan page opens on mode 1 CPU at the first visible point: ' + [string]$df.fanCurveRowText)
                    }
                    else {
                        Fail ('fan page curve state: known=' + [string]$df.fanCurveKnown + ' mode=' + [string]$df.fanCurveMode +
                            ' type=' + [string]$df.fanCurveType + ' rows=' + [string]$df.fanCurveRowCount +
                            ' row=' + [string]$df.fanCurveSelectedRow + ' staged=' + [string]$df.fanCurveStaged +
                            ' locked=' + [string]$df.fanCurveLocked + ' customized=' + [string]$df.fanCurveCustomized +
                            ' text=' + [string]$df.fanCurveRowText + ' expected=' + $uiRow1Text)
                    }
                    # The stepper moves one duty step, so it needs a point whose next neighbour
                    # still sits above it; the screen-side rule clamps equal neighbours.
                    $uiStepRow = -1
                    for ($i = 1; $i -lt $uiValidRows; $i++) {
                        if ([int]$uiLive.duty[$i] -lt [int]$uiLive.duty[$i + 1]) { $uiStepRow = $i; break }
                    }
                    if ($uiStepRow -lt 0) {
                        Fail 'fan curve has no row with duty headroom for the stepper test'
                    }
                    else {
                        $uiStepDuty = [int]$uiLive.duty[$uiStepRow]
                        $uiStepText = Format-FanCurveRowText $uiLive $uiStepRow
                        $uiIncDuty = $uiStepDuty + 1
                        $uiIncText = ([string]$uiLive.up[$uiStepRow] + ' / ' + [string]$uiLive.down[$uiStepRow] +
                            ' / ' + (Format-DutyPercent $uiIncDuty))
                        $uiSelectRow = 1
                        if ($uiValidRows -gt 2) { $uiSelectRow = 2 }
                        if ($uiSelectRow -ne 1) {
                            $uiSelectText = Format-FanCurveRowText $uiLive $uiSelectRow
                            if (-not (Invoke-UiElement $ui1.Id ('Fan.Curve.Row.' + $uiSelectRow))) {
                                Fail 'could not invoke the fan curve row button'
                            }
                            else {
                                $drow = Wait-Dump $dump1 { param($d) [int]$d.fanCurveSelectedRow -eq 2 } 5
                                if ($drow -eq $null -or [string]$drow.fanCurveRowText -ne $uiSelectText) {
                                    Fail ('fan curve row select: selected=' + [string]$drow.fanCurveSelectedRow +
                                        ' text=' + [string]$drow.fanCurveRowText + ' expected=' + $uiSelectText)
                                }
                                else {
                                    Pass ('fan curve row button selects point 2: ' + $uiSelectText)
                                }
                            }
                        }
                        if ($uiStepRow -ne $uiSelectRow) {
                            $null = Invoke-UiElement $ui1.Id ('Fan.Curve.Row.' + $uiStepRow)
                            $uiStepSelect = Wait-Dump $dump1 { param($d) [int]$d.fanCurveSelectedRow -eq $uiStepRow } 5
                            if ($uiStepSelect -eq $null) { Fail ('could not select the fan curve stepper row ' + $uiStepRow) }
                        }
                        if (-not (Invoke-UiElement $ui1.Id 'Fan.Curve.Duty.Inc')) {
                            Fail 'could not invoke the duty stepper'
                        }
                        else {
                            $dinc = Wait-Dump $dump1 { param($d) [int]$d.fanCurveStaged -ge 1 } 5
                            if ($dinc -eq $null -or [string]$dinc.fanCurveRowText -ne $uiIncText) {
                                Fail ('fan curve stepper: staged=' + [string]$dinc.fanCurveStaged + ' text=' + [string]$dinc.fanCurveRowText +
                                    ' expected=' + $uiIncText)
                            }
                            else {
                                Pass ('duty stepper stages point ' + $uiStepRow + ': staged=' + [string]$dinc.fanCurveStaged + ' ' + $uiIncText)
                            }
                            $null = Invoke-UiElement $ui1.Id 'Fan.Curve.Duty.Dec'
                            $ddec = Wait-Dump $dump1 { param($d) [int]$d.fanCurveStaged -eq 0 } 5
                            if ($ddec -eq $null -or [string]$ddec.fanCurveRowText -ne $uiStepText) {
                                Fail ('fan curve stepper back: staged=' + [string]$ddec.fanCurveStaged + ' text=' + [string]$ddec.fanCurveRowText)
                            }
                            else {
                                Pass 'stepping duty back to the live value clears the stage'
                            }
                            $null = Invoke-UiElement $ui1.Id 'Fan.Curve.Duty.Inc'
                            $dinc2 = Wait-Dump $dump1 { param($d) [int]$d.fanCurveStaged -ge 1 } 5
                            if ($dinc2 -eq $null) { Fail 'could not restage the duty step' }
                            else {
                                $null = Invoke-UiElement $ui1.Id 'SettingsApply'
                                $dapplyCurve = Wait-Dump $dump1 {
                                    param($d) $d.writeState -eq 'done' -and [int]$d.fanCurveStaged -eq 0 -and
                                        (Normalize-Bool $d.fanCurveCustomized) -eq 'true' -and
                                        [string]$d.fanCurveRowText -eq $uiIncText
                                } 20
                                if ($dapplyCurve -eq $null) {
                                    $dacLast = Read-Dump $dump1
                                    Fail ('fan curve apply did not finish: writeState=' + [string]$dacLast.writeState +
                                        ' staged=' + [string]$dacLast.fanCurveStaged + ' customized=' + [string]$dacLast.fanCurveCustomized +
                                        ' text=' + [string]$dacLast.fanCurveRowText)
                                }
                                else {
                                    Pass 'the fan page apply commits the curve and keeps it on screen'
                                }
                                $uiCurveBlob = Get-FanCurveBlob
                                if ($uiCurveBlob -ne $null -and (($uiCurveBlob[1] -band 1) -eq 1) -and
                                    [int]$uiCurveBlob[2 + 0 * 48 + $uiStepRow * 3 + 2] -eq $uiIncDuty) {
                                    Pass ('the page apply pinned the mode 1 CPU row in the registry blob: duty=' + $uiIncDuty)
                                }
                                else {
                                    Fail ('fan curve blob after the ui apply: ' + (Format-FanCurveBlob $uiCurveBlob) +
                                        ' expected duty=' + $uiIncDuty)
                                }
                                $null = Invoke-UiElement $ui1.Id 'Fan.Curve.Restore'
                                $drestoreCurve = Wait-Dump $dump1 {
                                    param($d) [int]$d.fanCurveStaged -ge 1 -and [string]$d.fanCurveRowText -eq $uiStepText
                                } 5
                                if ($drestoreCurve -eq $null) {
                                    $drcLast = Read-Dump $dump1
                                    Fail ('fan curve restore stage: staged=' + [string]$drcLast.fanCurveStaged +
                                        ' text=' + [string]$drcLast.fanCurveRowText + ' expected=' + $uiStepText)
                                }
                                else {
                                    Pass 'the restore button stages the factory row again'
                                    $null = Invoke-UiElement $ui1.Id 'SettingsApply'
                                    $drestoreApply = Wait-Dump $dump1 {
                                        param($d) $d.writeState -eq 'done' -and [int]$d.fanCurveStaged -eq 0 -and
                                            [string]$d.fanCurveRowText -eq $uiStepText
                                    } 20
                                    if ($drestoreApply -eq $null) {
                                        $draLast = Read-Dump $dump1
                                        Fail ('fan curve restore apply: writeState=' + [string]$draLast.writeState +
                                            ' staged=' + [string]$draLast.fanCurveStaged + ' text=' + [string]$draLast.fanCurveRowText)
                                    }
                                    else {
                                        $restoredBlob = Get-FanCurveBlob
                                        if ($restoredBlob -ne $null -and
                                            [int]$restoredBlob[2 + 0 * 48 + $uiStepRow * 3 + 2] -eq $uiStepDuty) {
                                            Pass 'the restored row is back on the factory duty in the registry blob'
                                        }
                                        else {
                                            Fail ('fan curve blob after the restore apply: ' + (Format-FanCurveBlob $restoredBlob))
                                        }
                                        if ($restoredBlob -ne $null -and ($restoredBlob[1] -band 1) -eq 0) {
                                            Pass 'the restore apply cleared the mode 1 CPU custom mask bit'
                                        }
                                        else {
                                            Fail ('fan curve mask after the restore apply: ' + (Format-FanCurveBlob $restoredBlob))
                                        }
                                        $dRestoreMask = Wait-Dump $dump1 {
                                            param($d) (Normalize-Bool $d.fanCurveCustomized) -eq 'false'
                                        } 10
                                        if ($dRestoreMask -ne $null) { Pass 'the customised flag clears after the restore apply' }
                                        else { Fail 'the customised flag did not clear after the restore apply' }
                                        $desiredAfterRestore = Get-Content -Raw $stateMain | ConvertFrom-Json
                                        if (@($desiredAfterRestore.items | Where-Object { $_.key -eq 'fanCurve.Performance.Cpu' }).Count -eq 0) {
                                            Pass 'the restored factory table leaves no fan curve key in the desired state'
                                        }
                                        else { Fail 'the desired state still lists fanCurve.Performance.Cpu after the restore' }
                                    }
                                }
                            }
                        }
                    }
                    # The pipe slot is the UI's, so the cleanup writes the registry blob directly
                    # and only compares bytes; the next page-open refresh lets Core pick it up.
                    Set-FanCurveBlob $script:perfOriginals.fanCurveBlob
                    $curveFinal = Format-FanCurveBlob (Get-FanCurveBlob)
                    $curveWant = Format-FanCurveBlob $script:perfOriginals.fanCurveBlob
                    if ($curveFinal -eq $curveWant) {
                        Pass ('fan curve blob restored to the gate-start value: ' + $curveWant)
                    }
                    else {
                        Fail ('fan curve blob after cleanup: ' + $curveFinal + ' expected=' + $curveWant)
                    }
                }
                if (Capture-Ui $ui1.Id $shotFan) { Pass ('screenshot saved (fan page): ' + $shotFan) } else { Fail 'fan page screenshot failed' }
                $null = Invoke-UiElement $ui1.Id 'SettingsBack'
                $null = Wait-Dump $dump1 { param($d) $d.page -eq 'control' } 5
            }
        }
    }

    Step 'ui opens the power wall page from the performance group'
    if ($ui1 -eq $null) {
        Fail 'power wall page navigation skipped: no ui'
    }
    else {
        # A non-default pair on one row, planted behind the running UI: the pipe slot belongs to
        # the UI here, so the page can only learn about it by refreshing when it opens.
        Set-PowerWallBlob ([byte[]]@(55, 85, 45, 65, 30, 60, 100, 110))
        # Only Performance differs from its factory pair: the page locks Balanced's TGP and both
        # BatterySaver knobs, so those rows must already sit on factory for reset to be observable.
        Set-GpuPowerWallBlob ([byte[]]@(35, 15, 0, 20, 0, 0, 45, 20))
        if (-not (Invoke-UiElement $ui1.Id 'Tile.performance')) {
            Fail 'could not invoke the performance tile'
        }
        else {
            $dperf = Wait-Dump $dump1 { param($d) $d.page -eq 'settings' -and $d.group -eq 'performance' } 10
            if ($dperf -eq $null) {
                Fail 'performance group did not open'
            }
            elseif (-not (Invoke-UiElement $ui1.Id 'Setting.cpuPower.Config')) {
                Fail 'could not invoke the power wall config button'
            }
            else {
                $dwall = Wait-Dump $dump1 { param($d) $d.page -eq 'powerWall' -and $d.group -eq 'performance' -and [int]$d.powerWallRows -eq 4 } 10
                if ($dwall -eq $null) {
                    $dwLast = Read-Dump $dump1
                    Fail ('power wall page did not open with four rows: page=' + [string]$dwLast.page +
                        ' group=' + [string]$dwLast.group + ' rows=' + [string]$dwLast.powerWallRows)
                }
                else {
                    $wallLabels = @('性能', '平衡', '省电', '狂暴')
                    $wallEnterExpected = @('55/85', '45/65', '30/60', '100/110')
                    $wallRowsOk = $true
                    $wallDetail = @()
                    for ($i = 0; $i -lt 4; $i++) {
                        $row = @($dwall.powerWallRowDetail)[$i]
                        $wallDetail += ([string]$row.label + '=' + [string]$row.values)
                        if ([string]$row.label -ne $wallLabels[$i] -or [string]$row.values -ne $wallEnterExpected[$i] -or
                            $row.changed -ne $false -or $row.locked -ne $false) { $wallRowsOk = $false }
                    }
                    if ($wallRowsOk -and (Normalize-Bool $dwall.powerWallLocked) -eq 'false' -and
                        [int]$dwall.powerWallStaged -eq 0) {
                        Pass ('power wall page enters at the committed pairs, not the factory table: ' + ($wallDetail -join ' '))
                    }
                    else {
                        Fail ('power wall page state: rows=' + ($wallDetail -join ' ') +
                            ' locked=' + [string]$dwall.powerWallLocked + ' staged=' + [string]$dwall.powerWallStaged +
                            ' expected=' + ($wallEnterExpected -join ' '))
                    }
                    $gpuEnterExpected = @('35/15', '0/20', '0/0', '45/20')
                    $gpuRowsOk = $true
                    $gpuDetail = @()
                    for ($i = 0; $i -lt 4; $i++) {
                        $row = @($dwall.powerWallRowDetail)[$i]
                        $gpuDetail += ([string]$row.label + '=' + [string]$row.gpuValues)
                        if ([string]$row.gpuValues -ne $gpuEnterExpected[$i] -or $row.gpuChanged -ne $false) { $gpuRowsOk = $false }
                    }
                    if ($gpuRowsOk) {
                        Pass ('power wall page enters at the committed GPU offsets too: ' + ($gpuDetail -join ' '))
                    }
                    else {
                        Fail ('power wall gpu rows: ' + ($gpuDetail -join ' ') + ' expected=' + ($gpuEnterExpected -join ' '))
                    }
                    if (-not (Invoke-UiElement $ui1.Id 'PowerWallReset')) {
                        Fail 'could not invoke the power wall reset button'
                    }
                    else {
                        $dreset = Wait-Dump $dump1 { param($d) [int]$d.powerWallStaged -ge 1 } 5
                        if ($dreset -eq $null) {
                            Fail 'reset did not stage the factory pairs'
                        }
                        else {
                            $resetRow = @($dreset.powerWallRowDetail)[0]
                            if ([string]$resetRow.values -eq '65/90' -and $resetRow.changed -eq $true) {
                                Pass ('reset stages the factory pairs without writing: staged=' + [string]$dreset.powerWallStaged)
                            }
                            else {
                                Fail ('reset staged row: values=' + [string]$resetRow.values + ' changed=' + [string]$resetRow.changed)
                            }
                            if ([string]$resetRow.gpuValues -eq '25/20' -and $resetRow.gpuChanged -eq $true) {
                                Pass 'reset stages the factory GPU offsets alongside the CPU pairs'
                            }
                            else {
                                Fail ('reset staged gpu row: values=' + [string]$resetRow.gpuValues +
                                    ' changed=' + [string]$resetRow.gpuChanged + ' expected=25/20/true')
                            }
                            $null = Invoke-UiElement $ui1.Id 'PowerWallApply'
                            $dapplied = Wait-Dump $dump1 { param($d) $d.writeState -eq 'done' -and [int]$d.powerWallStaged -eq 0 } 20
                            if ($dapplied -eq $null) {
                                $daLast = Read-Dump $dump1
                                Fail ('reset apply did not finish: writeState=' + [string]$daLast.writeState +
                                    ' staged=' + [string]$daLast.powerWallStaged)
                            }
                            else {
                                $appliedRow = @($dapplied.powerWallRowDetail)[0]
                                if ([string]$appliedRow.values -eq '65/90' -and $appliedRow.changed -eq $false) {
                                    Pass 'the sliders stay on the committed pair after apply instead of snapping back'
                                }
                                else {
                                    Fail ('post-apply row: values=' + [string]$appliedRow.values +
                                        ' changed=' + [string]$appliedRow.changed + ' expected=65/90/false')
                                }
                                $gpuAppliedBlob = Get-GpuPowerWallBlob
                                if ((Format-PowerWallBlob $gpuAppliedBlob) -eq (Format-PowerWallBlob ([byte[]]@(25, 20, 0, 20, 0, 0, 45, 20)))) {
                                    Pass 'the page apply committed all four GPU pairs to the registry blob'
                                }
                                else {
                                    Fail ('post-apply gpu blob: ' + (Format-PowerWallBlob $gpuAppliedBlob))
                                }
                            }
                        }
                    }
                    $null = Invoke-UiElement $ui1.Id 'PowerWallBack'
                    $backToSettings = Wait-Dump $dump1 { param($d) $d.page -eq 'settings' -and $d.group -eq 'performance' } 5
                    if ($backToSettings -ne $null) { Pass 'power wall back returns to the performance group' }
                    else { Fail 'power wall back did not return to the performance group' }
                    $null = Invoke-UiElement $ui1.Id 'SettingsBack'
                    $null = Wait-Dump $dump1 { param($d) $d.page -eq 'control' } 5
                }
            }
        }
    }

    Step 'second ui retries while the pipe is busy'
    if (Test-Path $dump2) { Remove-Item $dump2 -Force }
    $ui2 = Start-Process -FilePath $ui -ArgumentList ('--dump-state "' + $dump2 + '"') -PassThru
    $d2 = Wait-Dump $dump2 { param($d) $d.phase -eq 'busy' -and $d.level -eq 'Wait' } 15
    if ($d2 -eq $null) { Fail 'second ui did not report busy within 15s' } else { Pass 'second ui reports busy and keeps retrying' }
    if ($d2 -ne $null -and $d2.page -eq 'control') { Pass 'second ui stays on the control page' } else { Fail ('second ui page: ' + [string]$d2.page) }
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
        if ($d2b.page -eq 'control') { Pass 'second ui remains on the control page after takeover' } else { Fail ('second ui page after takeover: ' + [string]$d2b.page) }
    }

    Step 'first screen: probe core with an unreachable backend'
    if (Test-Path $dump3) { Remove-Item $dump3 -Force }
    if (Test-Path $stateProbe) { Remove-Item $stateProbe -Force }
    $probeArgs = '--console --pipe ' + $probePipe + ' --osd-pipe ' + $probePipe + '.Osd --address ws://127.0.0.1:59999 --no-service-start --state "' + $stateProbe + '"'
    $probeCore = Start-Process -FilePath $core -ArgumentList $probeArgs -RedirectStandardOutput $probeLog -WindowStyle Hidden -PassThru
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

    Step 'resident console parks on close and wakes on relaunch'
    $residentRoot = 'HKCU:\Software\NUCFix'
    $residentOriginal = $null
    if (Test-Path $residentRoot) {
        $residentValue = (Get-ItemProperty -Path $residentRoot -Name UiResident -ErrorAction SilentlyContinue).UiResident
        if ($null -ne $residentValue) { $residentOriginal = [int]$residentValue }
    }
    if (-not (Test-Path $residentRoot)) { New-Item -ItemType Directory -Path $residentRoot -Force | Out-Null }
    Set-ItemProperty -Path $residentRoot -Name UiResident -Value 1 -Type DWord
    $uiRes = $null
    $waker = $null
    try {
        $dumpRes = Join-Path $staging 'p3-resident.json'
        if (Test-Path $dumpRes) { Remove-Item $dumpRes -Force }
        $uiRes = Start-Process -FilePath $ui -ArgumentList ('--dump-state "' + $dumpRes + '"') -PassThru
        $dres = Wait-Dump $dumpRes { param($d) $d.phase -eq 'watching' } 30
        if ($dres -eq $null) {
            Fail 'resident ui did not connect before close'
        }
        else {
            $closeAsked = $false
            try { $closeAsked = $uiRes.CloseMainWindow() } catch { $closeAsked = $false }
            Start-Sleep -Seconds 3
            $uiRes.Refresh()
            if ($closeAsked -and -not $uiRes.HasExited -and $uiRes.MainWindowHandle -eq [IntPtr]::Zero) {
                Pass 'resident console keeps its process with no window after close'
            }
            else {
                Fail ('resident console after close: asked=' + [string]$closeAsked +
                    ' exited=' + [string]$uiRes.HasExited + ' window=' + [string]$uiRes.MainWindowHandle)
            }
            if (-not $uiRes.HasExited) {
                # Parking drops the backend connection, so the single-client slot must be free.
                $dumpSlot = Join-Path $staging 'p3-resident-slot.json'
                if (Test-Path $dumpSlot) { Remove-Item $dumpSlot -Force }
                $uiSlot = Start-Process -FilePath $ui -ArgumentList ('--dump-state "' + $dumpSlot + '"') -PassThru
                try {
                    $dslot = Wait-Dump $dumpSlot { param($d) $d.phase -eq 'watching' } 30
                    if ($dslot -ne $null) { Pass 'resident parking releases the core client slot' }
                    else { Fail 'a second console could not connect while one was resident' }
                }
                finally {
                    Stop-Proc $uiSlot
                }
                # A plain relaunch signals the wake event instead of starting a second console.
                $waker = Start-Process -FilePath $ui -PassThru
                if (-not $waker.WaitForExit(5000)) { Stop-Proc $waker }
                $woke = $false
                for ($i = 0; $i -lt 80; $i++) {
                    $uiRes.Refresh()
                    if ($uiRes.HasExited) { break }
                    if ($uiRes.MainWindowHandle -ne [IntPtr]::Zero) { $woke = $true; break }
                    Start-Sleep -Milliseconds 100
                }
                if ($woke) { Pass 'a relaunch wakes the parked console window' }
                else { Fail 'the parked console did not wake on relaunch' }
                if ($woke -and -not $uiRes.HasExited) {
                    $null = Invoke-UiElement $uiRes.Id 'ConsoleSettingsButton'
                    $null = Wait-Dump $dumpRes { param($d) $d.page -eq 'appSettings' } 10
                    $exitClicked = Invoke-UiElement $uiRes.Id 'ExitConsoleButton'
                    if ($exitClicked -and $uiRes.WaitForExit(5000)) {
                        Pass 'the settings page exit button ends the resident console'
                    }
                    else {
                        Fail ('exit button: clicked=' + [string]$exitClicked + ' exited=' + [string]$uiRes.HasExited)
                    }
                }
            }
        }
    }
    finally {
        if ($waker -ne $null -and -not $waker.HasExited) { Stop-Proc $waker }
        if ($uiRes -ne $null -and -not $uiRes.HasExited) { Stop-Proc $uiRes }
        if ($residentOriginal -ne $null) {
            Set-ItemProperty -Path $residentRoot -Name UiResident -Value $residentOriginal -Type DWord
        }
        else {
            Remove-ItemProperty -Path $residentRoot -Name UiResident -ErrorAction SilentlyContinue
        }
    }

    Step 'home restore defaults drives every domain through one button'
    $dumpHr = Join-Path $staging 'p3-home-restore.json'
    if (Test-Path $dumpHr) { Remove-Item $dumpHr -Force }
    $uiHr = $null
    $hrConsoleOriginal = Get-ConsoleState
    $residentRoot = 'HKCU:\Software\NUCFix'
    $hrResidentOriginal = (Get-ItemProperty -Path $residentRoot -Name UiResident -ErrorAction SilentlyContinue).UiResident
    $hrOk = $true
    $hrFanRow = -1
    $hrBase1 = $null
    try {
        $uiHr = Start-Process -FilePath $ui -ArgumentList ('--dump-state "' + $dumpHr + '"') -PassThru
        $hrReady = Wait-Dump $dumpHr { param($d) $d.phase -eq 'watching' -and $d.connected -eq $true -and $d.page -eq 'control' } 30
        if ($hrReady -eq $null) {
            Fail ('home restore ui did not attach: ' + [string](Read-Dump $dumpHr).phase)
            $hrOk = $false
        }
        # Plant non-native walls and a custom fan row behind the running ui so every domain
        # starts away from its factory value; the ui learns them only on its next refresh.
        Set-PowerWallBlob ([byte[]]@(55, 85, 45, 65, 30, 60, 100, 110))
        Set-GpuPowerWallBlob ([byte[]]@(35, 15, 0, 20, 0, 0, 45, 20))
        $hrBase = Get-FanCurveBaselineBlob
        $hrBase1 = Get-FanCurveBlobTable $hrBase 1 'Cpu'
        if ($hrBase1 -ne $null) {
            for ($i = 1; $i -lt 16; $i++) {
                if ([int]$hrBase1.up[$i] -ne 255 -and [int]$hrBase1.duty[$i] -lt 200) { $hrFanRow = $i; break }
            }
        }
        if ($hrBase -eq $null -or $hrBase1 -eq $null -or $hrFanRow -lt 0) {
            Fail ('home restore fixture unavailable: base=' + ($hrBase -ne $null) + ' row=' + $hrFanRow)
            $hrOk = $false
        }
        else {
            # The gate's cleanup deletes Curves when the start state carried none, so build
            # the custom blob from the frozen baseline instead of a live value.
            $hrCustom = New-Object byte[] 290
            $hrCustom[0] = 1
            $hrCustom[1] = 1
            [Array]::Copy($hrBase, 0, $hrCustom, 2, 288)
            $hrCustom[2 + $hrFanRow * 3 + 2] = [byte]([int]$hrBase1.duty[$hrFanRow] + 1)
            Set-FanCurveBlob $hrCustom
        }

        if ($hrOk -and (-not (Invoke-UiElement $uiHr.Id 'ConsoleSettingsButton') -or
            (Wait-Dump $dumpHr { param($d) $d.page -eq 'appSettings' } 10) -eq $null -or
            -not (Invoke-UiElement $uiHr.Id 'RestoreDefaultsButton'))) {
            Fail 'could not invoke the restore button in settings'
            $hrOk = $false
        }
        if ($hrOk -and -not (Invoke-UiElementAnyWindow $uiHr.Id 'ConfirmDefaults')) {
            # Dismiss a dialog that appeared without an invokable confirm button so the modal
            # cannot block the remaining steps.
            $null = Invoke-UiElementAnyWindow $uiHr.Id 'CancelDefaults'
            Fail 'home restore confirm dialog did not accept the click'
            $hrOk = $false
        }
        if ($hrOk) {
            $hrDone = Wait-Dump $dumpHr {
                param($d) $d.writeSource -eq 'defaults' -and $d.writeState -eq 'done' -and
                    [int]$d.defaultsFailed -eq 0 -and [int]$d.defaultsApplied -ge 30
            } 150
            if ($hrDone -eq $null) {
                $hrLast = Read-Dump $dumpHr
                Fail ('home restore did not finish cleanly: state=' + [string]$hrLast.writeState +
                    ' source=' + [string]$hrLast.writeSource + ' applied=' + [string]$hrLast.defaultsApplied +
                    ' failed=' + [string]$hrLast.defaultsFailed + ' current=' + [string]$hrLast.writeCurrentItem +
                    ' error=' + [string]$hrLast.defaultsLastError)
                $hrOk = $false
            }
            else {
                Pass ('home restore applied ' + [string]$hrDone.defaultsApplied + ' items and skipped ' +
                    [string]$hrDone.defaultsSkipped)
            }
        }

        if ($hrOk) {
            $hrCpu = Format-PowerWallBlob (Get-PowerWallBlob)
            if ($hrCpu -eq (Format-PowerWallBlob ([byte[]]@(65, 90, 45, 65, 30, 60, 100, 110)))) {
                Pass 'home restore returns the CPU wall blob to the factory pairs'
            }
            else { Fail ('home restore cpu wall blob: ' + $hrCpu) }
            $hrGpu = Format-PowerWallBlob (Get-GpuPowerWallBlob)
            if ($hrGpu -eq (Format-PowerWallBlob ([byte[]]@(25, 20, 0, 20, 0, 0, 45, 20)))) {
                Pass 'home restore returns the GPU wall blob to the factory pairs'
            }
            else { Fail ('home restore gpu wall blob: ' + $hrGpu) }

            $hrFan = Get-FanCurveBlob
            $hrFan1 = Get-FanCurveBlobTable $hrFan 1 'Cpu'
            $hrFanMask = '<absent>'
            $hrFanDuty = '<absent>'
            if ($hrFan -ne $null) {
                $hrFanMask = [string]$hrFan[1]
                if ($hrFan1 -ne $null) { $hrFanDuty = [string]$hrFan1.duty[$hrFanRow] }
            }
            if ($hrFan -ne $null -and ($hrFan[1] -band 1) -eq 0 -and $hrFan1 -ne $null -and
                [int]$hrFan1.duty[$hrFanRow] -eq [int]$hrBase1.duty[$hrFanRow]) {
                Pass ('home restore writes the factory curve and clears the custom mask: row=' + $hrFanRow +
                    ' duty=' + $hrFanDuty)
            }
            else { Fail ('home restore fan curve: mask=' + $hrFanMask + ' duty=' + $hrFanDuty +
                ' expected=' + [string]$hrBase1.duty[$hrFanRow]) }

            $hrState = Get-Content -Raw $stateMain | ConvertFrom-Json
            $hrKeys = @($hrState.items | ForEach-Object { [string]$_.key })
            $hrFanKeys = @($hrKeys | Where-Object { $_ -like 'fanCurve.*' })
            if ($hrFanKeys.Count -eq 0) {
                Pass 'the factory tables leave no fan curve keys in the desired state'
            }
            else { Fail ('desired fan curve keys remain: ' + ($hrFanKeys -join ',')) }
            $hrColorsLeft = @('Gaming', 'Video', 'Reading', 'Custom' | Where-Object { $hrKeys -contains ('displayModeConfig.' + $_) })
            if ($hrColorsLeft.Count -eq 0) {
                Pass 'the recovered modes drop their persisted color keys from the desired state'
            }
            else { Fail ('recovered modes still persisted: ' + ($hrColorsLeft -join ',')) }

            $hrLive = Wait-Dump $dumpHr {
                param($d) (Normalize-Bool $d.keyWinLock) -eq 'false' -and
                    (Normalize-Bool $d.keyFnLock) -eq 'true' -and
                    (Normalize-Bool $d.keyOsd) -eq 'false' -and
                    (Normalize-Bool $d.displayVendorConsole) -eq 'false' -and
                    (Normalize-Bool $d.displayManagement) -eq 'false' -and
                    [string]$d.displayMode -eq 'Video' -and
                    (Normalize-Bool $d.keyboardLedsEnabled) -eq 'true' -and
                    [string]$d.keyboardColorRequested -eq 'FF0000' -and
                    [int]$d.keyboardBrightnessAc -eq 50 -and [int]$d.keyboardBrightnessDc -eq 50 -and
                    [int]$d.keyboardIdleTimerAc -eq 0 -and [int]$d.keyboardIdleTimerDc -eq 0 -and
                    [string]$d.lightbarEffectAc -eq 'Rainbow' -and [string]$d.lightbarColorAc -eq '100|100|100' -and
                    [string]$d.lightbarEffectDc -eq 'Rainbow' -and [string]$d.lightbarColorDc -eq '100|100|100' -and
                    (Normalize-Bool $d.lightbarBreathing) -eq 'false' -and
                    [int]$d.lightbarIdleTimerAc -eq 0 -and [int]$d.lightbarIdleTimerDc -eq 0 -and
                    (Normalize-Bool $d.osdShowInFullscreen) -eq 'false'
            } 20
            if ($hrLive -ne $null) {
                Pass ('home restore settles keys, display, keyboard and lightbar on the factory defaults; last=' +
                    [string]$hrLive.lastMessage)
            }
            else {
                $hrLive = Read-Dump $dumpHr
                Fail ('home restore live state: win=' + [string]$hrLive.keyWinLock + ' fn=' + [string]$hrLive.keyFnLock +
                    ' osd=' + [string]$hrLive.keyOsd + ' console=' + [string]$hrLive.displayVendorConsole +
                    ' mgmt=' + [string]$hrLive.displayManagement + ' mode=' + [string]$hrLive.displayMode +
                    ' kbd=' + [string]$hrLive.keyboardLedsEnabled +
                    '/' + [string]$hrLive.keyboardColorRequested + '/' + [string]$hrLive.keyboardBrightnessAc +
                    '/' + [string]$hrLive.keyboardBrightnessDc + ' idle=' + [string]$hrLive.keyboardIdleTimerAc +
                    '/' + [string]$hrLive.keyboardIdleTimerDc + ' lb=' + [string]$hrLive.lightbarColorAc +
                    '/' + [string]$hrLive.lightbarEffectAc + '/' + [string]$hrLive.lightbarColorDc +
                    '/' + [string]$hrLive.lightbarEffectDc + ' breathe=' + [string]$hrLive.lightbarBreathing)
            }

            $hrHotkey = (Get-ItemProperty -Path $residentRoot -Name HotkeyEnabled -ErrorAction SilentlyContinue).HotkeyEnabled
            if ($hrHotkey -ne $null -and [int]$hrHotkey -eq 0) {
                Pass 'home restore disables the global hotkeys'
            }
            else { Fail ('HotkeyEnabled after home restore: ' + [string]$hrHotkey) }
            $hrResident = (Get-ItemProperty -Path $residentRoot -Name UiResident -ErrorAction SilentlyContinue).UiResident
            if ($hrResident -ne $null -and [int]$hrResident -eq 0) {
                Pass 'home restore turns the console residency boost off'
            }
            else { Fail ('UiResident after home restore: ' + [string]$hrResident) }
        }
    }
    finally {
        Stop-Proc $uiHr
        # The replay section needs the gate-start live state (its target profile must differ),
        # and Restore-Perf owns walls, curves, profile, keys, display, keyboard and lightbar.
        $null = Wait-CoreConnected 10
        if (-not (Restore-Perf)) { Fail 'home restore left the performance state unrestored' }
        if ($hrResidentOriginal -eq $null) {
            Remove-ItemProperty -Path $residentRoot -Name UiResident -ErrorAction SilentlyContinue
        }
        else {
            Set-ItemProperty -Path $residentRoot -Name UiResident -Value $hrResidentOriginal -Type DWord
        }
        $hrConsoleNow = Get-ConsoleState
        $hrPaths = Get-ConsolePaths
        if ($hrConsoleOriginal.EnabledPresent -ne $hrConsoleNow.EnabledPresent) {
            if ($hrConsoleOriginal.EnabledPresent) {
                if ((Test-Path -LiteralPath $hrPaths.Blocked) -and -not (Test-Path -LiteralPath $hrPaths.Enabled)) {
                    try { Move-Item -LiteralPath $hrPaths.Blocked -Destination $hrPaths.Enabled -Force }
                    catch { Fail ('console rename restore failed: ' + $_.Exception.Message) }
                }
            }
            else {
                if ((Test-Path -LiteralPath $hrPaths.Enabled) -and -not (Test-Path -LiteralPath $hrPaths.Blocked)) {
                    try { Move-Item -LiteralPath $hrPaths.Enabled -Destination $hrPaths.Blocked -Force }
                    catch { Fail ('console rename restore failed: ' + $_.Exception.Message) }
                }
            }
        }
    }

    Step 'startup replay waits for a stable window'
    $null = Invoke-PerfSet benchmarkMode false
    Stop-Proc $coreProc
    $coreProc = $null
    Stop-OldConsole
    Ensure-ServiceRunning
    if (Test-Path $replayDir) { Remove-Item $replayDir -Recurse -Force }
    New-Item -ItemType Directory -Path $replayDir | Out-Null

    $replay1 = $null
    $replay2 = $null
    $replay3 = $null
    $replay4 = $null
    $pipe1 = 'NUCFix.P33Replay1.v1'
    $pipe2 = 'NUCFix.P33Replay2.v1'
    $pipe3 = 'NUCFix.P33Replay3.v1'
    $pipe4 = 'NUCFix.P33Replay4.v1'

    try {
        $state1 = Join-Path $replayDir 'state-1.json'
        if (Test-Path $state1) { Remove-Item $state1 -Force }
        Write-ReplayState $state1 @(@{ key = 'profile'; value = $nextProfile })
        $replay1 = Start-ReplayCore $pipe1 $state1 (Join-Path $staging 'p3-replay1.log')

        Start-Sleep -Seconds 10
        $s10 = (Get-Snap $pipe1).snapshot
        Start-Sleep -Seconds 10
        $s20 = (Get-Snap $pipe1).snapshot
        $originalProfile = [string]$script:perfOriginals.profile
        if ($s10.restore.state -eq 'waiting' -and [int]$s10.restore.done -eq 0 -and
            (Get-LiveValue $s10 'profile') -eq $originalProfile -and
            $s20.restore.state -eq 'waiting' -and [int]$s20.restore.done -eq 0 -and
            (Get-LiveValue $s20 'profile') -eq $originalProfile -and
            [string]$s20.restore.startedUtc -eq '') {
            Pass 'startup replay writes nothing within the first 20 seconds'
        }
        else {
            Fail ('startup replay ran early: t10=' + [string]$s10.restore.state + '/' + [string]$s10.restore.done +
                ' live=' + (Get-LiveValue $s10 'profile') + ' t20=' + [string]$s20.restore.state +
                '/' + [string]$s20.restore.done + ' live=' + (Get-LiveValue $s20 'profile'))
        }

        $r1Done = Wait-Snap $pipe1 { param($s) $s.restore.state -eq 'complete' } 20
        if ($r1Done -eq $null) {
            Fail 'startup replay did not complete after the stable window'
        }
        else {
            $r1Item = Get-ReplayItem $r1Done 'profile'
            if ((Get-LiveValue $r1Done 'profile') -eq $nextProfile -and
                [int]$r1Done.restore.done -eq 1 -and [int]$r1Done.restore.failed -eq 0 -and
                $r1Item -ne $null -and [int]$r1Item.attempts -eq 1 -and
                [string]$r1Done.restore.startedUtc -ne '' -and
                [string]$r1Done.restore.finishedUtc -ne '') {
                Pass 'startup replay applies the saved profile after 30 stable seconds'
            }
            else {
                Fail ('startup replay result: state=' + [string]$r1Done.restore.state +
                    ' done=' + [string]$r1Done.restore.done + ' failed=' + [string]$r1Done.restore.failed +
                    ' live=' + (Get-LiveValue $r1Done 'profile') + ' expected=' + $nextProfile)
            }
        }

        $dumpReplay = Join-Path $staging 'p3-replay-ui.json'
        if (Test-Path $dumpReplay) { Remove-Item $dumpReplay -Force }
        $uiReplay = Start-Process -FilePath $ui -ArgumentList ('--pipe ' + $pipe1 + ' --refresh-once --dump-state "' + $dumpReplay + '"') -PassThru
        $dr = Wait-Dump $dumpReplay { param($d) $d.phase -eq 'watching' -and $d.connected -eq $true } 30
        if ($dr -eq $null) {
            Fail 'replay ui did not watch the core'
        }
        else {
            if ($dr.restoreState -eq 'complete' -and [int]$dr.restoreDone -eq 1) {
                Pass 'ui shows the completed startup restore'
            }
            else {
                Fail ('ui restore state: state=' + [string]$dr.restoreState + ' done=' + [string]$dr.restoreDone)
            }
        }
        $uiClosed = $false
        if ($uiReplay -ne $null) {
            try { $uiClosed = $uiReplay.CloseMainWindow() } catch { $uiClosed = $false }
            if ($uiClosed) { $uiClosed = $uiReplay.WaitForExit(3000) }
            if (-not $uiClosed) { Stop-Proc $uiReplay }
        }
        if ($uiClosed) { Pass 'replay ui closed cleanly' } else { Fail 'replay ui did not close cleanly' }
        Start-Sleep -Seconds 1
        $afterUi = (Get-Snap $pipe1).snapshot
        if ([string]$afterUi.restore.state -eq 'complete' -and [int]$afterUi.restore.done -eq 1 -and
            [int]$afterUi.restore.attempts -eq 1 -and
            (Get-LiveValue $afterUi 'profile') -eq $nextProfile) {
            Pass 'opening and closing the ui does not repeat the startup restore'
        }
        else {
            Fail ('ui changed replay state: state=' + [string]$afterUi.restore.state +
                ' done=' + [string]$afterUi.restore.done + ' attempts=' + [string]$afterUi.restore.attempts +
                ' live=' + (Get-LiveValue $afterUi 'profile'))
        }
    }
    finally {
        Stop-Proc $replay1
        $replay1 = $null
    }

    Step 'a disconnect resets the stable window'
    try {
        $state2 = Join-Path $replayDir 'state-2.json'
        if (Test-Path $state2) { Remove-Item $state2 -Force }
        Write-ReplayState $state2 @(@{ key = 'profile'; value = $nextProfile2 })
        $replay2 = Start-ReplayCore $pipe2 $state2 (Join-Path $staging 'p3-replay2.log')

        Start-Sleep -Seconds 10
        Stop-Service -Name 'UniwillService' -Force
        if (-not (Wait-ServiceState 'Stopped' 30)) { throw 'service did not stop for the first outage' }
        $down1 = Wait-Snap $pipe2 { param($s) -not $s.connected } 30
        if ($down1 -eq $null) { throw 'core did not notice the first disconnect' }
        Start-Sleep -Seconds 1
        Start-Service -Name 'UniwillService'
        if (-not (Wait-ServiceState 'Running' 30)) { throw 'service did not restart after the first outage' }
        $up1 = Wait-Snap $pipe2 { param($s) $s.connected } 40
        if ($up1 -eq $null) { throw 'core did not reconnect after the first outage' }
        Pass 'core reported the first outage and reconnected'

        Start-Sleep -Seconds 10
        Stop-Service -Name 'UniwillService' -Force
        if (-not (Wait-ServiceState 'Stopped' 30)) { throw 'service did not stop for the second outage' }
        $down2 = Wait-Snap $pipe2 { param($s) -not $s.connected } 30
        if ($down2 -eq $null) { throw 'core did not notice the second disconnect' }
        Start-Sleep -Seconds 1
        Start-Service -Name 'UniwillService'
        if (-not (Wait-ServiceState 'Running' 30)) { throw 'service did not restart after the second outage' }
        $up2 = Wait-Snap $pipe2 { param($s) $s.connected } 40
        if ($up2 -eq $null) { throw 'core did not reconnect after the second outage' }
        Pass 'core reported the second outage and reconnected'

        $liveBefore = Get-LiveValue $up2 'profile'
        Start-Sleep -Seconds 20
        $s20b = (Get-Snap $pipe2).snapshot
        if ($s20b.restore.state -eq 'waiting' -and [int]$s20b.restore.done -eq 0 -and
            (Get-LiveValue $s20b 'profile') -eq $liveBefore) {
            Pass 'the stable window restarts after each disconnect'
        }
        else {
            Fail ('stable window did not reset: state=' + [string]$s20b.restore.state +
                ' done=' + [string]$s20b.restore.done + ' live=' + (Get-LiveValue $s20b 'profile') +
                ' before=' + $liveBefore)
        }
        $r2Done = Wait-Snap $pipe2 { param($s) $s.restore.state -eq 'complete' } 20
        if ($r2Done -ne $null -and (Get-LiveValue $r2Done 'profile') -eq $nextProfile2 -and
            [int]$r2Done.restore.done -eq 1 -and [int]$r2Done.restore.failed -eq 0) {
            Pass 'replay applies the saved profile after the final stable window'
        }
        else {
            Fail ('replay after outages: state=' + [string]$r2Done.restore.state +
                ' live=' + (Get-LiveValue $r2Done 'profile') + ' expected=' + $nextProfile2)
        }
    }
    finally {
        Stop-Proc $replay2
        $replay2 = $null
        Ensure-ServiceRunning
    }

    Step 'killing the service during replay resumes the remaining items'
    try {
        $altConfigs = @{
            Performance = Get-AltProfileConfig ([string]$script:perfOriginals.profiles['Performance'])
            Balanced = Get-AltProfileConfig ([string]$script:perfOriginals.profiles['Balanced'])
            BatterySaver = Get-AltProfileConfig ([string]$script:perfOriginals.profiles['BatterySaver'])
        }
        $passiveTarget = 'true'
        if ([string]$script:perfOriginals.passiveCooling -eq 'true') { $passiveTarget = 'false' }
        $state3 = Join-Path $replayDir 'state-3.json'
        if (Test-Path $state3) { Remove-Item $state3 -Force }
        Write-ReplayState $state3 @(
            @{ key = 'cpuPower.Performance'; value = 'Performance|55|85' }
            @{ key = 'cpuPower.Balanced'; value = 'Balanced|40|70' }
            @{ key = 'cpuPower.BatterySaver'; value = 'BatterySaver|25|55' }
            @{ key = 'cpuPower.Benchmark'; value = 'Benchmark|90|100' }
            @{ key = 'gpuPower.Performance'; value = 'Performance|30|15' }
            @{ key = 'gpuPower.Balanced'; value = 'Balanced|20|10' }
            @{ key = 'gpuPower.BatterySaver'; value = 'BatterySaver|0|0' }
            @{ key = 'gpuPower.Benchmark'; value = 'Benchmark|40|20' }
            @{ key = 'profileConfig.Performance'; value = $altConfigs.Performance }
            @{ key = 'profileConfig.Balanced'; value = $altConfigs.Balanced }
            @{ key = 'profileConfig.BatterySaver'; value = $altConfigs.BatterySaver }
            @{ key = 'profile'; value = $nextProfile }
            @{ key = 'passiveCooling'; value = $passiveTarget }
            @{ key = 'whisperMode'; value = 'Balanced' }
            @{ key = 'whisperFps'; value = '45' }
            @{ key = 'keyWinLock'; value = $keyWinTarget }
            @{ key = 'keyFnLock'; value = $keyFnTarget }
            @{ key = 'keyOsd'; value = $keyOsdTarget }
            @{ key = 'displayMode'; value = $displayTarget }
            @{ key = 'displayModeManagement'; value = $(if ([string]$script:perfOriginals.displayModeManagement -eq 'true') { 'false' } else { 'true' }) }
            @{ key = ('displayModeConfig.' + $displayTarget); value = ($displayTarget + '|40|55|60|6000|120|130|140') }
            @{ key = 'keyboardLedsEnabled'; value = 'true' }
            @{ key = 'keyboardColor'; value = $lightColorTarget }
            @{ key = 'keyboardBrightnessAc'; value = [string]$lightAcTarget }
            @{ key = 'keyboardBrightnessDc'; value = [string]$lightDcTarget }
            @{ key = 'keyboardIdleTimerAc'; value = [string]$idleAcTarget }
            @{ key = 'keyboardIdleTimerDc'; value = [string]$idleDcTarget }
        )
        $replay3 = Start-ReplayCore $pipe3 $state3 (Join-Path $staging 'p3-replay3.log')

        $deadline = (Get-Date).AddSeconds(70)
        $firstDone = $null
        while ((Get-Date) -lt $deadline) {
            $snap = $null
            try { $snap = (Get-Snap $pipe3).snapshot } catch { $snap = $null }
            if ($snap -ne $null) {
                if ($snap.restore.state -eq 'complete') { break }
                if ([int]$snap.restore.done -ge 1) { $firstDone = $snap; break }
            }
            Start-Sleep -Milliseconds 100
        }
        if ($firstDone -eq $null) { throw 'replay finished before the service could be killed' }

        $firstKey = ''
        $firstAttempts = 0
        foreach ($it in @($firstDone.restore.items)) {
            if ($it -ne $null -and $it.state -eq 'done') {
                if ($firstKey -eq '') {
                    $firstKey = [string]$it.key
                    $firstAttempts = [int]$it.attempts
                }
            }
        }

        Stop-Process -Name 'UniwillService' -Force -ErrorAction SilentlyContinue
        $gone = $false
        for ($i = 0; $i -lt 100; $i++) {
            if (@(Get-Process -Name 'UniwillService' -ErrorAction SilentlyContinue).Count -eq 0) { $gone = $true; break }
            Start-Sleep -Milliseconds 100
        }
        if (-not $gone) { throw 'UniwillService did not die from the forced kill' }

        $down3 = Wait-Snap $pipe3 { param($s) -not $s.connected } 30
        if ($down3 -eq $null) { throw 'core did not notice the killed service' }
        $doneAfterKill = [int]$down3.restore.done
        if ($doneAfterKill -lt [int]$down3.restore.total) {
            Pass ('service killed during replay with ' + $doneAfterKill + ' completed item(s)')
        }
        else {
            Fail 'replay completed before the service was killed'
        }

        Ensure-ServiceRunning
        $up3 = Wait-Snap $pipe3 { param($s) $s.connected } 40
        if ($up3 -eq $null) { throw 'core did not reconnect after the killed service' }
        $liveBefore3 = Get-LiveValue $up3 'profile'
        Start-Sleep -Seconds 20
        $s20c = (Get-Snap $pipe3).snapshot
        if ($s20c.restore.state -eq 'waiting' -and [int]$s20c.restore.done -eq $doneAfterKill -and
            (Get-LiveValue $s20c 'profile') -eq $liveBefore3) {
            Pass 'the resumed replay waits for a fresh stable window'
        }
        else {
            Fail ('resumed replay did not wait: state=' + [string]$s20c.restore.state +
                ' done=' + [string]$s20c.restore.done + ' expectedDone=' + [string]$doneAfterKill)
        }

        $r3Done = Wait-Snap $pipe3 { param($s) $s.restore.state -eq 'complete' } 30
        if ($r3Done -eq $null) {
            Fail 'replay did not finish after the service was killed'
        }
        else {
            $liveOk = $true
            foreach ($it in @($down3.restore.items)) {
                if ($it -eq $null) { continue }
                if ($it.state -eq 'pending' -or $it.state -eq 'writing') {
                    if (-not (Test-ReplayLive $r3Done ([string]$it.key) ([string]$it.value))) { $liveOk = $false }
                }
            }
            $repeatOk = $true
            foreach ($it in @($down3.restore.items)) {
                if ($it -eq $null -or $it.state -ne 'done') { continue }
                $after = Get-ReplayItem $r3Done ([string]$it.key)
                if ($after -eq $null -or [int]$after.attempts -ne [int]$it.attempts) { $repeatOk = $false }
            }
            $firstAfter = Get-ReplayItem $r3Done $firstKey
            $firstOk = $firstKey -eq '' -or ($firstAfter -ne $null -and [int]$firstAfter.attempts -eq $firstAttempts)
            if ([int]$r3Done.restore.done -eq [int]$r3Done.restore.total -and
                [int]$r3Done.restore.failed -eq 0 -and $liveOk -and $repeatOk -and $firstOk) {
                Pass ('replay resumed and applied the remaining items without repeating confirmed ones (' +
                    [string]$r3Done.restore.total + ' items)')
            }
            else {
                Fail ('resumed replay mismatch: done=' + [string]$r3Done.restore.done +
                    '/' + [string]$r3Done.restore.total + ' failed=' + [string]$r3Done.restore.failed +
                    ' liveOk=' + [string]$liveOk + ' repeatOk=' + [string]$repeatOk + ' firstOk=' + [string]$firstOk)
            }
            Start-Sleep -Seconds 5
            $again = (Get-Snap $pipe3).snapshot
            if ([string]$again.restore.state -eq 'complete' -and
                [int]$again.restore.attempts -eq [int]$r3Done.restore.attempts) {
                Pass 'a resumed replay does not loop after completion'
            }
            else {
                Fail ('resumed replay kept running: state=' + [string]$again.restore.state +
                    ' attempts=' + [string]$again.restore.attempts)
            }

            # profileConfig re-applies the active profile, and the patched service reads the
            # blob during that write, so every wall pair has to be in place first.
            $lastWall = -1
            $firstProfileConfig = -1
            $wallKeysSeen = 0
            $gpuWallKeysSeen = 0
            $lastGpuWall = -1
            for ($i = 0; $i -lt @($r3Done.restore.items).Count; $i++) {
                $key = [string]@($r3Done.restore.items)[$i].key
                if ($key.StartsWith('cpuPower.')) { $lastWall = $i; $wallKeysSeen++ }
                if ($key.StartsWith('gpuPower.')) { $lastGpuWall = $i; $gpuWallKeysSeen++ }
                if ($key.StartsWith('profileConfig.') -and $firstProfileConfig -lt 0) { $firstProfileConfig = $i }
            }
            if ($wallKeysSeen -eq 4 -and $firstProfileConfig -ge 0 -and $lastWall -lt $firstProfileConfig) {
                Pass 'replay puts all four power wall pairs before the profile config writes'
            }
            else {
                Fail ('replay order: wallKeys=' + $wallKeysSeen + ' lastWall=' + $lastWall +
                    ' firstProfileConfig=' + $firstProfileConfig)
            }
            if ($gpuWallKeysSeen -eq 4 -and $firstProfileConfig -ge 0 -and $lastGpuWall -lt $firstProfileConfig) {
                Pass 'replay puts all four GPU wall pairs before the profile config writes'
            }
            else {
                Fail ('gpu replay order: wallKeys=' + $gpuWallKeysSeen + ' lastGpuWall=' + $lastGpuWall +
                    ' firstProfileConfig=' + $firstProfileConfig)
            }
            $wallReplayBlob = Get-PowerWallBlob
            if ((Format-PowerWallBlob $wallReplayBlob) -eq (Format-PowerWallBlob ([byte[]]@(55, 85, 40, 70, 25, 55, 90, 100)))) {
                Pass 'replay rebuilt the whole eight-byte blob from the four desired keys'
            }
            else {
                Fail ('replay blob: ' + (Format-PowerWallBlob $wallReplayBlob))
            }
            $gpuReplayBlob = Get-GpuPowerWallBlob
            if ((Format-PowerWallBlob $gpuReplayBlob) -eq (Format-PowerWallBlob ([byte[]]@(30, 15, 20, 10, 0, 0, 40, 20)))) {
                Pass 'replay rebuilt the whole eight-byte GPU blob from the four desired keys'
            }
            else {
                Fail ('gpu replay blob: ' + (Format-PowerWallBlob $gpuReplayBlob))
            }
        }

        # The on-state replay above exercised the lighting items; put the user's original
        # values back before the off-state gating test below.
        $null = Invoke-PerfSet keyboardColor ([string]$script:perfOriginals.keyboardColorInput) $pipe3
        $null = Invoke-PerfSet keyboardBrightnessAc ([string]$script:perfOriginals.keyboardBrightnessAc) $pipe3
        $null = Invoke-PerfSet keyboardBrightnessDc ([string]$script:perfOriginals.keyboardBrightnessDc) $pipe3
        $null = Invoke-PerfSet keyboardIdleTimerAc ([string]$script:perfOriginals.keyboardIdleTimerAc) $pipe3
        $null = Invoke-PerfSet keyboardIdleTimerDc ([string]$script:perfOriginals.keyboardIdleTimerDc) $pipe3
        $null = Invoke-PerfSet keyboardLedsEnabled ([string]$script:perfOriginals.keyboardLedsEnabled) $pipe3
        Pass 'keyboard lighting and idle timers restored after the on-state replay'

        Step 'replay failures are bounded and reported as partial'
        $null = Invoke-PerfSet whisperMode Off $pipe3
        $null = Invoke-PerfSet passiveCooling false $pipe3
        $null = Invoke-PerfSet benchmarkMode true $pipe3

        $state4 = Join-Path $replayDir 'state-4.json'
        if (Test-Path $state4) { Remove-Item $state4 -Force }
        Write-ReplayState $state4 @(
            @{ key = 'profile'; value = $nextProfile2 }
            @{ key = 'whisperMode'; value = 'Balanced' }
        )
        $replay4 = Start-ReplayCore $pipe4 $state4 (Join-Path $staging 'p3-replay4.log')

        $partial = Wait-Snap $pipe4 { param($s) $s.restore.state -eq 'partial' } 50
        if ($partial -eq $null) {
            Fail 'replay did not report a partial round while benchmark mode was on'
        }
        else {
            $attemptsOk = $true
            $items = @($partial.restore.items)
            if ($items.Count -ne 2) { $attemptsOk = $false }
            foreach ($it in $items) {
                if ($it -eq $null -or [int]$it.attempts -ne 3) { $attemptsOk = $false }
            }
            if ([int]$partial.restore.failed -eq 2 -and [int]$partial.restore.done -eq 0 -and
                $attemptsOk -and ([string]$partial.restore.error).IndexOf('benchmark mode is on') -ge 0) {
                Pass 'guarded replay failures stop after three attempts and report partial'
            }
            else {
                Fail ('partial replay state: failed=' + [string]$partial.restore.failed +
                    ' done=' + [string]$partial.restore.done + ' attemptsOk=' + [string]$attemptsOk +
                    ' error=' + [string]$partial.restore.error)
            }
            $attemptsBefore = [int]$partial.restore.attempts
            Start-Sleep -Seconds 8
            $later = (Get-Snap $pipe4).snapshot
            if ([string]$later.restore.state -eq 'partial' -and
                [int]$later.restore.attempts -eq $attemptsBefore) {
                Pass 'a partial replay does not retry forever'
            }
            else {
                Fail ('partial replay changed after completion: state=' + [string]$later.restore.state +
                    ' attempts=' + [string]$later.restore.attempts + ' before=' + [string]$attemptsBefore)
            }
        }
        $null = Invoke-PerfSet benchmarkMode false $pipe4
    }
    finally {
        Stop-Proc $replay4
        $replay4 = $null
        Stop-Proc $replay3
        $replay3 = $null
        Ensure-ServiceRunning
    }

    Step 'startup replay never turns an off keyboard on'
    $pipe5 = 'NUCFix.P33Replay5.v1'
    $replay5 = $null
    try {
        $state5 = Join-Path $replayDir 'state-5.json'
        if (Test-Path $state5) { Remove-Item $state5 -Force }
        Write-ReplayState $state5 @(
            @{ key = 'keyboardLedsEnabled'; value = 'false' }
            @{ key = 'keyboardColor'; value = $lightColorTarget }
            @{ key = 'keyboardBrightnessAc'; value = [string]$lightAcTarget }
            @{ key = 'keyboardBrightnessDc'; value = [string]$lightDcTarget }
            @{ key = 'keyboardIdleTimerAc'; value = [string]$idleAcTarget }
            @{ key = 'keyboardIdleTimerDc'; value = [string]$idleDcTarget }
        )
        $replay5 = Start-ReplayCore $pipe5 $state5 (Join-Path $staging 'p3-replay5.log')

        $r5 = Wait-Snap $pipe5 { param($s) $s.restore.state -eq 'complete' } 50
        if ($r5 -eq $null) {
            Fail 'off-state lighting replay did not complete'
        }
        else {
            $enabledItem = Get-ReplayItem $r5 'keyboardLedsEnabled'
            $colorItem = Get-ReplayItem $r5 'keyboardColor'
            $acItem = Get-ReplayItem $r5 'keyboardBrightnessAc'
            $dcItem = Get-ReplayItem $r5 'keyboardBrightnessDc'
            $idleAcItem = Get-ReplayItem $r5 'keyboardIdleTimerAc'
            $idleDcItem = Get-ReplayItem $r5 'keyboardIdleTimerDc'
            $skippedOk = $colorItem -ne $null -and [string]$colorItem.state -eq 'skipped' -and [int]$colorItem.attempts -eq 0 -and
                $acItem -ne $null -and [string]$acItem.state -eq 'skipped' -and [int]$acItem.attempts -eq 0 -and
                $dcItem -ne $null -and [string]$dcItem.state -eq 'skipped' -and [int]$dcItem.attempts -eq 0
            $enabledOk = $enabledItem -ne $null -and [string]$enabledItem.state -eq 'done' -and [int]$enabledItem.attempts -eq 1
            $idleOk = $idleAcItem -ne $null -and [string]$idleAcItem.state -eq 'done' -and [int]$idleAcItem.attempts -eq 1 -and
                $idleDcItem -ne $null -and [string]$idleDcItem.state -eq 'done' -and [int]$idleDcItem.attempts -eq 1
            $power = Get-VendorPower
            if ([int]$r5.restore.total -eq 6 -and [int]$r5.restore.done -eq 6 -and [int]$r5.restore.failed -eq 0 -and
                $enabledOk -and $skippedOk -and $idleOk -and
                (Get-LiveValue $r5 'keyboardLedsEnabled') -eq 'false' -and
                (Get-LiveValue $r5 'keyboardColor') -eq [string]$script:perfOriginals.keyboardColor -and
                (Get-LiveValue $r5 'keyboardBrightnessAc') -eq [string]$script:perfOriginals.keyboardBrightnessAc -and
                (Get-LiveValue $r5 'keyboardBrightnessDc') -eq [string]$script:perfOriginals.keyboardBrightnessDc -and
                (Get-LiveValue $r5 'keyboardIdleTimerAc') -eq [string]$idleAcTarget -and
                (Get-LiveValue $r5 'keyboardIdleTimerDc') -eq [string]$idleDcTarget -and
                [int](Get-VendorTimer 'Timer_AC') -eq [int]$idleAcTarget -and
                [int](Get-VendorTimer 'Timer_DC') -eq [int]$idleDcTarget -and
                $power -ne $null -and [int]$power -eq 0) {
                Pass 'an off switch replays alone; color/brightness skip, idle timers apply and Power stays 0'
            }
            else {
                Fail ('off-state lighting replay: total=' + [string]$r5.restore.total +
                    ' done=' + [string]$r5.restore.done + ' failed=' + [string]$r5.restore.failed +
                    ' enabled=' + $(if ($enabledItem -eq $null) { 'missing' } else { [string]$enabledItem.state + '/' + [string]$enabledItem.attempts }) +
                    ' color=' + $(if ($colorItem -eq $null) { 'missing' } else { [string]$colorItem.state + '/' + [string]$colorItem.attempts }) +
                    ' idle=' + $(if ($idleAcItem -eq $null) { 'missing' } else { [string]$idleAcItem.state + '/' + [string]$idleAcItem.attempts }) +
                    '/' + $(if ($idleDcItem -eq $null) { 'missing' } else { [string]$idleDcItem.state + '/' + [string]$idleDcItem.attempts }) +
                    ' Power=' + [string]$power +
                    ' live=' + (Get-LiveValue $r5 'keyboardLedsEnabled') + '/' +
                    (Get-LiveValue $r5 'keyboardColor') + '/' +
                    (Get-LiveValue $r5 'keyboardBrightnessAc') + '/' + (Get-LiveValue $r5 'keyboardBrightnessDc') +
                    '/idle=' + (Get-LiveValue $r5 'keyboardIdleTimerAc') + '/' + (Get-LiveValue $r5 'keyboardIdleTimerDc') +
                    ' timer=' + [string](Get-VendorTimer 'Timer_AC') + '/' + [string](Get-VendorTimer 'Timer_DC'))
            }
        }

        $null = Invoke-PerfSet keyboardIdleTimerAc ([string]$script:perfOriginals.keyboardIdleTimerAc) $pipe5
        $null = Invoke-PerfSet keyboardIdleTimerDc ([string]$script:perfOriginals.keyboardIdleTimerDc) $pipe5
        $null = Invoke-PerfSet keyboardLedsEnabled ([string]$script:perfOriginals.keyboardLedsEnabled) $pipe5
    }
    finally {
        Stop-Proc $replay5
        $replay5 = $null
        Ensure-ServiceRunning
    }

    Step 'a desired state carrying one unreplayable key is discarded whole'
    # This is the rollback hazard: an older Core that does not know cpuPower.* reads a newer
    # desired.json and loses every item, not just the unknown one.
    $pipe6 = 'NUCFix.P33Replay6.v1'
    $replay6 = $null
    try {
        $state6 = Join-Path $replayDir 'state-6.json'
        if (Test-Path $state6) { Remove-Item $state6 -Force }
        Write-ReplayState $state6 @(
            @{ key = 'cpuPower.Performance'; value = 'Performance|55|85' }
            @{ key = 'keyWinLock'; value = $keyWinTarget }
            @{ key = 'cpuPower.NoSuchMode'; value = 'NoSuchMode|55|85' }
        )
        $replay6 = Start-ReplayCore $pipe6 $state6 (Join-Path $staging 'p3-replay6.log')
        $r6 = (Get-Snap $pipe6).snapshot
        if ([int]$r6.restore.total -eq 0 -and @($r6.restore.items).Count -eq 0 -and
            ([string]$r6.restore.error).IndexOf('state file is invalid') -ge 0) {
            Pass 'one unreplayable key discards the whole desired state, including the valid keys'
        }
        else {
            Fail ('foreign-key desired state: total=' + [string]$r6.restore.total +
                ' items=' + @($r6.restore.items).Count + ' error=' + [string]$r6.restore.error)
        }
    }
    finally {
        Stop-Proc $replay6
        $replay6 = $null
        Ensure-ServiceRunning
    }

    # Same hazard for the GPU keys: an older Core that predates gpuPower.* discards everything.
    $pipe7 = 'NUCFix.P33Replay7.v1'
    $replay7 = $null
    try {
        $state7 = Join-Path $replayDir 'state-7.json'
        if (Test-Path $state7) { Remove-Item $state7 -Force }
        Write-ReplayState $state7 @(
            @{ key = 'gpuPower.Performance'; value = 'Performance|30|15' }
            @{ key = 'keyWinLock'; value = $keyWinTarget }
            @{ key = 'gpuPower.NoSuchMode'; value = 'NoSuchMode|30|15' }
        )
        $replay7 = Start-ReplayCore $pipe7 $state7 (Join-Path $staging 'p3-replay7.log')
        $r7 = (Get-Snap $pipe7).snapshot
        if ([int]$r7.restore.total -eq 0 -and @($r7.restore.items).Count -eq 0 -and
            ([string]$r7.restore.error).IndexOf('state file is invalid') -ge 0) {
            Pass 'one unreplayable gpuPower key discards the whole desired state too'
        }
        else {
            Fail ('foreign gpu key desired state: total=' + [string]$r7.restore.total +
                ' items=' + @($r7.restore.items).Count + ' error=' + [string]$r7.restore.error)
        }
    }
    finally {
        Stop-Proc $replay7
        $replay7 = $null
        Ensure-ServiceRunning
    }

    Step 'restore original binary'
    Stop-Proc $coreProc
    $coreProc = $null
    & $patcher restore --manifest $manifest --stop-service --start-service | Out-Null
    if ($LASTEXITCODE -ne 0) { Fail ("restore failed: " + $LASTEXITCODE) } else { $patched = $false; Pass 'original binary restored' }

    & $patcher verify --manifest $manifest | Out-Null
    if ($LASTEXITCODE -ne 0) { Fail ("verify after restore: " + $LASTEXITCODE) } else { Pass 'baseline matches after restore' }

    Step 'reapply performance state after the final service restart'
    $finalPipe = 'NUCFix.P32Final.v1'
    $finalLog = Join-Path $staging 'p3-final-restore-core.log'
    $svcBeforeFinal = @(Get-Process -Name 'UniwillService' -ErrorAction SilentlyContinue)
    if (Test-Path $stateFinal) { Remove-Item $stateFinal -Force }
    $finalArgs = '--console --pipe ' + $finalPipe + ' --osd-pipe ' + $finalPipe + '.Osd --no-service-start --exit-after-ms 30000 --state "' + $stateFinal + '"'
    $script:restoreCore = Start-Process -FilePath $core -ArgumentList $finalArgs -RedirectStandardOutput $finalLog -WindowStyle Hidden -PassThru
    $finalSnap = Wait-CoreConnectedPipe $finalPipe 20
    if ($finalSnap -eq $null) {
        Fail 'core did not connect to the restored service for the final performance restore'
        Stop-RestoreCore
    }
    else {
        $finalOk = $false
        try {
            if (Restore-Perf $finalPipe) {
                $finalState = (Get-Snap $finalPipe).snapshot
                $finalMismatch = @(Test-PerfRestored $finalState)
                if ($finalMismatch.Count -eq 0) {
                    $finalOk = $true
                    Pass 'performance state restored after the final service restart'
                }
                else {
                    Fail ('final performance state mismatch: ' + ($finalMismatch -join '; '))
                }
            }
        }
        finally {
            if ($finalOk) { $script:perfOriginals = $null }
            Stop-RestoreCore
        }
    }

    $svcAfterFinal = @(Get-Process -Name 'UniwillService' -ErrorAction SilentlyContinue)
    if ($svcAfterFinal.Count -eq 1 -and $svcBeforeFinal.Count -eq 1 -and $svcAfterFinal[0].Id -eq $svcBeforeFinal[0].Id) {
        Pass 'service pid unchanged after the final performance restore'
    }
    else {
        $beforeId = $(if ($svcBeforeFinal.Count -gt 0) { $svcBeforeFinal[0].Id } else { 0 })
        $afterId = $(if ($svcAfterFinal.Count -gt 0) { $svcAfterFinal[0].Id } else { 0 })
        Fail ('service pid changed after the final performance restore: before=' + $beforeId + ' after=' + $afterId)
    }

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
    if ($script:numLockOriginal -ne $null) {
        if (-not (Set-SystemNumLock ([bool]$script:numLockOriginal))) {
            Fail ('system NumLock toggle not restored: live=' + (Get-SystemNumLock) +
                ' expected=' + $script:numLockOriginal)
        }
    }
    if ($script:hotkeyPinned) {
        $hotkeyRestore = $script:hotkeyOriginal
        try { Set-HotkeyFlag $hotkeyRestore }
        catch { Fail ('hotkey preference restore failed: ' + $_.Exception.Message) }
        $script:hotkeyPinned = $false
        # Verify after the pin is lifted: during the run the gate holds it at 0 on purpose.
        $hotkeyAfter = Get-HotkeyFlag
        if (($hotkeyAfter -eq $null -and $hotkeyRestore -eq $null) -or
            ($hotkeyAfter -ne $null -and $hotkeyRestore -ne $null -and [int]$hotkeyAfter -eq [int]$hotkeyRestore)) {
            Pass 'hotkey preference restored to the pre-gate value'
        }
        else {
            Fail ('hotkey preference restore: now=' + [string]$hotkeyAfter + ' expected=' + [string]$hotkeyRestore)
        }
    }
    if ($script:perfOriginals -ne $null) {
        try {
            if (-not (Ensure-CoreForRestore)) {
                Fail 'core unavailable; cannot restore performance settings'
                Write-Host ('perf originals: ' + ($script:perfOriginals | ConvertTo-Json -Compress))
            } elseif (-not (Restore-Perf)) {
                Fail 'performance restore failed in finally'
            }
        } catch {
            Fail ('performance restore in finally: ' + $_.Exception.Message)
        }
    }
    Stop-RestoreCore
    Stop-Proc $ui1
    Stop-Proc $ui2
    Stop-Proc $ui3
    Stop-Proc $probeCore
    Stop-Proc $coreProc

    Remove-ItemProperty -Path 'HKCU:\Software\NUCFix' -Name 'OsdShowInFullscreen' -ErrorAction SilentlyContinue
    if (Test-Path 'HKCU:\Software\NUCFix') {
        $prefKey = Get-Item 'HKCU:\Software\NUCFix'
        if ($prefKey.ValueCount -eq 0) { Remove-Item 'HKCU:\Software\NUCFix' -Force }
    }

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
