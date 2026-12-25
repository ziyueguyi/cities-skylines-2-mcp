$ErrorActionPreference = 'Stop'
$utf8 = [Text.UTF8Encoding]::new($false)
[Console]::InputEncoding = $utf8
[Console]::OutputEncoding = $utf8
$OutputEncoding = $utf8
$request = [Console]::ReadLine() | ConvertFrom-Json
$prompt = [string]$request.message
if ($request.selection) {
    $prompt += "`nSelection: " + ($request.selection | ConvertTo-Json -Depth 10 -Compress)
}
$entry = (Resolve-Path (Join-Path $PSScriptRoot '..\..\mcp-server\dist\index.js')).Path
$node = (Get-Command node.exe -ErrorAction Stop).Source
$variables = @(
    'CS2_OPERATION_ID', 'CS2_AGENT_SESSION', 'CS2_SELECTION', 'CS2_TOOL_LOG_DIR',
    'CS2_MODE', 'CS2_AGENT_PORT', 'CS2_AGENT_TOKEN', 'CS2_BRIDGE_URL',
    'CS2MCP_TOKEN', 'CS2_ROAD_MARGIN', 'CS2_REQUIRE_CONFIRM'
)
$settings = @(
    'mcp_servers.cs2.command=' + ($node | ConvertTo-Json -Compress)
    'mcp_servers.cs2.args=' + (ConvertTo-Json -InputObject @($entry) -Compress)
    'mcp_servers.cs2.env_vars=' + (ConvertTo-Json -InputObject $variables -Compress)
)
# Preserve TOML quotes when passing arguments through Windows PowerShell.
$options = @()
foreach ($setting in $settings) {
    $options += '-c'
    if ($PSVersionTable.PSVersion -lt [version]'7.3' -or $PSNativeCommandArgumentPassing -eq 'Legacy') {
        $setting = $setting.Replace('"', '\"')
    }
    $options += $setting
}
$prompt | & $env:CS2_CODEX_SCRIPT exec --json --skip-git-repo-check @options -
exit $LASTEXITCODE
