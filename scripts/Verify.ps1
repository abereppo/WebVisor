param(
    [string]$Dotnet = 'dotnet',
    [string]$Screens,
    [string]$Portable
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$runArgs = @('run', '--project', (Join-Path $root 'tests/WherePath.Checks.csproj'))
if ($Screens) { $runArgs += @('--', $Screens) }
& $Dotnet @runArgs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
if ($Portable) {
    $process = Start-Process -FilePath $Portable -WindowStyle Hidden -PassThru
    try {
        if (-not $process.WaitForInputIdle(20000) -or $process.HasExited) {
            throw 'O executável portátil não iniciou.'
        }
        'PASS ALFA-07'
    } finally {
        if (-not $process.HasExited) {
            if (-not $process.CloseMainWindow() -or -not $process.WaitForExit(3000)) {
                Stop-Process -InputObject $process -ErrorAction SilentlyContinue
            }
        }
    }
}
