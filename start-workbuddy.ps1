param([string]$Adapter = $env:CS2_WORKBUDDY_COMMAND)
$ErrorActionPreference = 'Stop'
if (-not $Adapter) { throw 'Set CS2_WORKBUDDY_COMMAND or pass -Adapter with an executable JSONL adapter.' }
$env:CS2_WORKBUDDY_COMMAND = (Get-Command $Adapter -CommandType Application -ErrorAction Stop).Source
$env:CS2_AGENT_PROVIDER = 'WORKBUDDY'
& (Join-Path $PSScriptRoot 'start-agent-bridge.ps1')
