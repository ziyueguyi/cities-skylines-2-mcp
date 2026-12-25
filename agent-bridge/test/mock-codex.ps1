$ErrorActionPreference = 'Stop'
$options = $args -join ' '
foreach ($key in @('CS2_SELECTION','CS2_AGENT_SESSION','CS2_OPERATION_ID','CS2_MODE','mcp-server')) {
    if (-not $options.Contains($key)) { throw "Missing $key" }
}
if ($options.Contains('test-secret')) { throw 'Token leaked into arguments' }
if ($PSVersionTable.PSVersion -ge [version]'7.3') {
    foreach ($setting in $args) {
        if ($setting -like 'mcp_servers.cs2.*') {
            $value = ($setting -split '=', 2)[1] | ConvertFrom-Json
            if ($setting -like '*.args=*' -and -not (Test-Path $value)) { throw 'Invalid MCP path' }
        }
    }
}
if ($input -join '' -ne 'hello') { throw 'Wrong prompt' }
exit 0
