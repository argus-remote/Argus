# One-command check (Windows): builds the solution and runs the self-tests.
# Usage: .\packaging\verify.ps1 [-Publish linux-x64]
param([string]$Publish = "")
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

Write-Host '== Build =='
dotnet build "$root\RemoteAdmin.Linux.sln" -c Release --nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host ''
Write-Host '== Self-tests =='
dotnet run --project "$root\src\RemoteAdmin.SelfTest" -c Release --no-build
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

if ($Publish) {
  Write-Host ''
  Write-Host "== Publish $Publish =="
  dotnet publish "$root\src\RemoteAdmin.Agent.Linux" -c Release -r $Publish --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o "$root\dist\agent-$Publish"
  dotnet publish "$root\src\RemoteAdmin.Server.Linux" -c Release -r $Publish --self-contained true -o "$root\dist\server-$Publish"
}

Write-Host ''
Write-Host 'All checks passed.'
