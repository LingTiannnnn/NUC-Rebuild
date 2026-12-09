param(
    [Parameter(Mandatory = $true)][string]$Phase,
    [Parameter(Mandatory = $true)][ValidateSet('p2', 'p3', 'p4', 'e2e')][string]$Gate
)

$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
Set-Location $root

$gateScript = Join-Path $root ('tools\' + $Gate + '\' + $Gate + '.ps1')
$gateLog = Join-Path $root ('staging\' + $Gate + '.log')
$record = Join-Path $root 'docs\gate-runs.md'

function Step([string]$message) { Write-Host ''; Write-Host ('== ' + $message) }
function Pass([string]$message) { Write-Host ('PASS: ' + $message) }
function Fail([string]$message) { Write-Host ('FAIL: ' + $message) }

function Cell([string]$value) {
    return ($value -replace '[\r\n]+', ' ') -replace '\|', '/'
}

function Item([string]$text) {
    $value = Cell $text
    if ($value.Length -gt 120) { $value = $value.Substring(0, 117) + '...' }
    return $value
}

function Trim-Record([string]$path) {
    $lines = [IO.File]::ReadAllLines($path)
    $headerEnd = -1
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match '^\|\s*:?-{3}') { $headerEnd = $i; break }
    }
    if ($headerEnd -lt 0) { return }
    $latest = [ordered]@{}
    for ($i = $headerEnd + 1; $i -lt $lines.Count; $i++) {
        $cells = $lines[$i].Split('|')
        if ($cells.Count -lt 3) { continue }
        $name = $cells[2].Trim()
        if ($name.Length -gt 0) { $latest[$name] = $lines[$i] }
    }
    $kept = @($lines[0..$headerEnd]) + @($latest.Values)
    $text = ($kept -join "`n") + "`n"
    [IO.File]::WriteAllText($path, $text, (New-Object Text.UTF8Encoding($false)))
}

function Write-Record([string]$verdict, [string]$passed, [string]$failed, [string]$failedItems, [string]$command) {
    if (-not (Test-Path $record)) { throw ('acceptance record file is missing: ' + $record) }
    $rev = 'unknown'
    $out = @(& git -C $root rev-parse --short HEAD 2>&1)
    if ($LASTEXITCODE -eq 0 -and $out.Count -gt 0) { $rev = ([string]$out[0]).Trim() }
    $row = '| ' + (Cell $Phase) + ' | ' + $Gate + ' | ' + $rev + ' | ' + (Cell $verdict) + ' | ' + $passed + ' | ' + $failed + ' | ' + (Cell $failedItems) + ' | ' + $command + ' |'
    [IO.File]::AppendAllText($record, $row + "`n")
    Trim-Record $record
    Write-Host ('recorded: ' + $row)
}

$entryCommand = 'tools/gate/launch.ps1 -Phase ' + $Phase + ' -Gate ' + $Gate

$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'elevation required' }

if (-not (Test-Path $gateScript)) { throw ('gate script is missing: ' + $gateScript) }

Step 'build'
& cmd.exe /c 'build.cmd' 2>&1 | ForEach-Object { Write-Host $_ }
$buildExit = $LASTEXITCODE
if ($buildExit -ne 0) {
    Fail ('build.cmd exit ' + $buildExit + ', gate skipped')
    Write-Record ('FAIL (build exit ' + $buildExit + ')') '-' '-' ('build.cmd exit ' + $buildExit + ', ' + $Gate + ' gate skipped') $entryCommand
    exit 1
}
Pass 'build.cmd exit 0'

if (Test-Path $gateLog) { Remove-Item $gateLog -Force }

Step ($Gate + ' gate')
$engine = (Get-Command pwsh.exe -ErrorAction SilentlyContinue).Source
if (-not $engine) { throw 'pwsh.exe (PowerShell 7) not found on PATH' }
& $engine -NoProfile -ExecutionPolicy Bypass -File $gateScript
$gateExit = $LASTEXITCODE

$passed = '-'
$failed = '-'
$failedItems = '-'
$verdict = 'exit ' + $gateExit
if (Test-Path $gateLog) {
    $lines = [IO.File]::ReadAllLines($gateLog)
    $result = @($lines | Where-Object { $_ -match '^RESULT: ' }) | Select-Object -Last 1
    # 项数只在门按 RESULT 约定收尾时可比；e2e 只报单行 PASS/FAILED，保持 '-'
    if ($result) {
        $verdict = $result.Trim()
        $passed = (@($lines | Where-Object { $_ -match '^PASS: ' })).Count
        $failLines = @($lines | Where-Object { $_ -match '^FAIL: ' })
        $failed = $failLines.Count
        if ($failed -gt 0) {
            $shown = @($failLines | Select-Object -First 5 | ForEach-Object { Item ($_ -replace '^FAIL: ', '') })
            $failedItems = $shown -join '; '
            if ($failed -gt $shown.Count) { $failedItems = $failedItems + ('; (+ ' + ($failed - $shown.Count) + ' more)') }
        }
    }
}

if ($gateExit -eq 0) { Pass ($Gate + ' ' + $verdict + ', ' + $passed + ' checks passed') }
else { Fail ($Gate + ' ' + $verdict + ', ' + $failed + ' checks failed') }

Write-Record $verdict $passed $failed $failedItems $entryCommand
exit $gateExit
