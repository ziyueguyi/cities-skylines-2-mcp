$ErrorActionPreference = 'Stop'
$env:CS2_AGENT_PROVIDER = 'CODEX'
if (-not $env:CS2_CODEX_COMMAND) {
    if (-not (Test-Path (Join-Path $PSScriptRoot 'mcp-server\dist\index.js'))) {
        throw 'Build the MCP server first with npm --prefix mcp-server run build.'
    }
    $shell = Get-Command pwsh.exe -ErrorAction SilentlyContinue
    if (-not $shell) { $shell = Get-Command powershell.exe }
    $env:CS2_CODEX_COMMAND = $shell.Source
    $env:CS2_CODEX_ARGS = '-NoProfile -NonInteractive -File src/codex.ps1'
    $env:CS2_CODEX_SCRIPT = (Get-Command codex.ps1 -ErrorAction Stop).Source
}
& (Join-Path $PSScriptRoot 'start-agent-bridge.ps1')
