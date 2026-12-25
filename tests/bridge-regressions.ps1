$ErrorActionPreference = 'Stop'
$taskRepo = Split-Path -Parent $PSScriptRoot
Add-Type -Path @(
    (Join-Path $taskRepo 'CS2MCP.Bridge/GridPlanValidation.cs'),
    (Join-Path $taskRepo 'CS2MCP.Bridge/SelectionGeometry.cs'),
    (Join-Path $PSScriptRoot 'SelectionGeometryTests.cs'),
    (Join-Path $PSScriptRoot 'GridPlanValidationTests.cs')
)
$taskChecks = [CS2MCP.GridPlanValidationTests]::Run()
Write-Output "$taskChecks grid planning regression checks passed."
[CS2MCP.SelectionGeometryTests]::Run()
Write-Output 'Selection geometry checks passed.'
