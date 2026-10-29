$script = Join-Path $PSScriptRoot 'e2e.ps1'
$argumentList = @(
    '-NoProfile',
    '-ExecutionPolicy', 'Bypass',
    '-File', ('"' + $script + '"')
)
$engine = (Get-Command pwsh.exe -ErrorAction SilentlyContinue).Source
if (-not $engine) { Write-Error 'pwsh.exe (PowerShell 7) not found on PATH; refusing to launch with Windows PowerShell 5.1.'; exit 101 }
$proc = Start-Process -FilePath $engine -Verb RunAs -Wait -PassThru -ArgumentList $argumentList
Write-Host ("launcher exit: " + $proc.ExitCode)
exit $proc.ExitCode
