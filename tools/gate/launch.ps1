param(
    [Parameter(Mandatory = $true)][string]$Phase,
    [Parameter(Mandatory = $true)][ValidateSet('p2', 'p3', 'p4', 'e2e')][string]$Gate
)

$script = Join-Path $PSScriptRoot 'gate.ps1'
$argumentList = @(
    '-NoProfile',
    '-ExecutionPolicy', 'Bypass',
    '-File', ('"' + $script + '"'),
    '-Phase', ('"' + $Phase + '"'),
    '-Gate', $Gate
)
$engine = (Get-Command pwsh.exe -ErrorAction SilentlyContinue).Source
if (-not $engine) { Write-Error 'pwsh.exe (PowerShell 7) not found on PATH; refusing to launch with Windows PowerShell 5.1.'; exit 101 }
# 隐藏窗口：可见控制台一旦被点进 QuickEdit 标记模式，第一次 Write-Host 就会永久阻塞。
# 逐项结论看 staging\<门>.log，不依赖这个窗口。
$proc = Start-Process -FilePath $engine -Verb RunAs -Wait -PassThru -WindowStyle Hidden -ArgumentList $argumentList
Write-Host ("launcher exit: " + $proc.ExitCode)
exit $proc.ExitCode
