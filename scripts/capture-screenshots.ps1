# Captures fresh OttenHost screenshots using an isolated temporary demo data directory.
$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$outDir = Join-Path $repoRoot "docs\screenshots"

Write-Host "Building OttenHost.App (Release)..."
dotnet build (Join-Path $repoRoot "src\OttenHost.App\OttenHost.App.csproj") -c Release
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "Capturing demo screenshots into $outDir ..."
dotnet run --project (Join-Path $repoRoot "src\OttenHost.App\OttenHost.App.csproj") -c Release --no-build -- "--demo-screenshots=$outDir"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "Done:"
Get-ChildItem $outDir -Filter "*.png" | Select-Object Name, Length, LastWriteTime
