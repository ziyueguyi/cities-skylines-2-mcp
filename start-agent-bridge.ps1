$ErrorActionPreference = 'Stop'
$agentDir = Join-Path $PSScriptRoot 'agent-bridge'
if (-not $env:CS2_AGENT_PROVIDER) { $env:CS2_AGENT_PROVIDER = 'CODEX' }
if (-not $env:CS2_AUTO_BACKUP) { $env:CS2_AUTO_BACKUP = 'true' }
Write-Host "Starting CS2 Agent Bridge with provider $env:CS2_AGENT_PROVIDER"
Push-Location $agentDir
try { node src/server.mjs } finally { Pop-Location }
