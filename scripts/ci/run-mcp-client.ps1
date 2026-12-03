# Installs the locked MCP client into a new temporary directory and runs it. Used by smoke-app.ps1.
# No lifecycle scripts run, and a failed install stops here: no unlocked install and no earlier node_modules.
param([Parameter(Mandatory)][string]$Url, [Parameter(Mandatory)][string]$Token)
$ErrorActionPreference = "Stop"

$dir = Join-Path ([IO.Path]::GetTempPath()) "sysacta-mcp-client-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory $dir | Out-Null
try {
    foreach ($file in "mcp-client.mjs", "package.json", "package-lock.json") { Copy-Item (Join-Path $PSScriptRoot $file) $dir }
    Push-Location $dir
    try {
        npm ci --ignore-scripts --no-audit --no-fund --registry=https://registry.npmjs.org/
        if ($LASTEXITCODE -ne 0) { throw "npm ci failed ($LASTEXITCODE)." }
        node mcp-client.mjs $Url $Token
        if ($LASTEXITCODE -ne 0) { throw "TypeScript MCP client check failed." }
    } finally { Pop-Location }
} finally { Remove-Item -Recurse -Force $dir -ErrorAction SilentlyContinue }
