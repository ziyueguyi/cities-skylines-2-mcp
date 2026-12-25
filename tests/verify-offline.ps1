$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
function Invoke-Check([string]$Package, [string]$Script) {
    & npm --prefix $Package run $Script
    if ($LASTEXITCODE -ne 0) { throw "$Package $Script failed with exit code $LASTEXITCODE" }
}
Push-Location $repo
try {
    Invoke-Check 'mcp-server' 'test'
    Invoke-Check 'agent-bridge' 'test'
    Invoke-Check 'agent-bridge' 'test:codex'
    & (Join-Path $PSScriptRoot 'bridge-regressions.ps1')
} finally {
    Pop-Location
}
