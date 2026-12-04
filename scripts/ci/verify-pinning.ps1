# Negative checks for the pinned restores, run on throw-away copies of the repository: a tampered or missing lock file
# fails, npm lifecycle scripts do not run, and a failed install stops before the MCP client.
$ErrorActionPreference = "Stop"
$repo = (Resolve-Path (Join-Path $PSScriptRoot "../..")).Path
$root = Join-Path ([IO.Path]::GetTempPath()) "sysacta-verify-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory $root | Out-Null

# The thrown message is printed as is: the default error view wraps it, which would break the matching.
function Invoke-Script([string]$Script, [string]$Arguments = "") {
    $out = pwsh -NoProfile -Command "try { & '$Script' $Arguments; exit 0 } catch { Write-Output `$_.Exception.Message; exit 1 }" 2>&1 | Out-String
    return @{ Code = $LASTEXITCODE; Output = $out }
}

function Assert-Fails($Result, [string]$Expected, [string]$What) {
    if ($Result.Code -eq 0 -or $Result.Output -notmatch $Expected) { throw "$What : expected a failure matching '$Expected', got exit $($Result.Code).`n$($Result.Output)" }
    Write-Host "ok: $What"
}

function Edit-Json([string]$Path, [scriptblock]$Change) {
    $json = Get-Content $Path -Raw | ConvertFrom-Json -AsHashtable
    & $Change $json
    $json | ConvertTo-Json -Depth 20 | Set-Content $Path
}

try {
    # NuGet
    $copy = Join-Path $root "repo"
    git clone --quiet --no-hardlinks $repo $copy
    if ($LASTEXITCODE -ne 0) { throw "Could not clone the repository." }
    $guard = Join-Path $copy "scripts/ci/restore-locked.ps1"
    $lock = "src/Sysacta.Windows/packages.lock.json"
    function Reset-Copy { git -C $copy checkout --quiet -- . ; if ($LASTEXITCODE -ne 0) { throw "Could not reset the copy." } }

    $result = Invoke-Script $guard
    if ($result.Code -ne 0) { throw "The unchanged copy did not restore:`n$($result.Output)" }
    Write-Host "ok: the unchanged copy restores"

    $props = Join-Path $copy "Directory.Packages.props"
    (Get-Content $props -Raw).Replace('"NAudio.Wasapi" Version="3.3.0"', '"NAudio.Wasapi" Version="3.2.0"') | Set-Content $props
    Assert-Fails (Invoke-Script $guard) "NU1004" "a declared version that differs from the lock"
    Reset-Copy

    Remove-Item (Join-Path $copy $lock)
    Assert-Fails (Invoke-Script $guard) "Missing lock file" "a missing lock file"
    Reset-Copy

    Edit-Json (Join-Path $copy $lock) { param($j) foreach ($f in $j.dependencies.Values) { $f["NAudio.Wasapi"].contentHash = "A" * 86 + "==" } }
    Assert-Fails (Invoke-Script $guard) "NU1403" "an altered content hash"
    Reset-Copy

    Edit-Json (Join-Path $copy $lock) { param($j) foreach ($f in $j.dependencies.Values) { $f["NAudio.Core"].resolved = "3.2.0" } }
    git -C $copy -c user.name=verify -c user.email=verify@example.invalid commit --quiet -am tampered
    Assert-Fails (Invoke-Script $guard) "was not restored" "a committed transitive version lowered by hand"

    # The same with the dependent's reference removed too, so that the lock file is consistent with itself.
    Edit-Json (Join-Path $copy $lock) { param($j) foreach ($f in $j.dependencies.Values) { $f["NAudio.Wasapi"].Remove("dependencies") } }
    git -C $copy -c user.name=verify -c user.email=verify@example.invalid commit --quiet -am tampered-twice
    Assert-Fails (Invoke-Script $guard) "was not restored" "a lowered version with its reference removed"

    # npm: the real runner script with a stand-in client that leaves a marker when it is reached.
    $npm = Join-Path $root "npm"
    $marker = Join-Path $root "client-ran"
    function Reset-Npm {
        Remove-Item -Recurse -Force $npm, $marker -ErrorAction SilentlyContinue
        New-Item -ItemType Directory $npm | Out-Null
        foreach ($file in "run-mcp-client.ps1", "package.json", "package-lock.json") { Copy-Item (Join-Path $PSScriptRoot $file) $npm }
        Set-Content (Join-Path $npm "mcp-client.mjs") 'import { writeFileSync } from "node:fs"; writeFileSync(process.argv[2], "ran");'
    }
    function Invoke-Client { Invoke-Script (Join-Path $npm "run-mcp-client.ps1") "-Url '$marker' -Token synthetic" }

    Reset-Npm
    $result = Invoke-Client
    if ($result.Code -ne 0 -or -not (Test-Path $marker)) { throw "The locked install did not reach the client:`n$($result.Output)" }
    Write-Host "ok: the locked install reaches the client"

    Reset-Npm
    Edit-Json (Join-Path $npm "package.json") { param($j) $j.dependencies["@modelcontextprotocol/sdk"] = "1.32.1" }
    Assert-Fails (Invoke-Client) "npm ci failed" "package.json differing from package-lock.json"
    if (Test-Path $marker) { throw "The client ran after a failed install." }
    Write-Host "ok: the client did not run after the failed install"

    Reset-Npm
    Remove-Item (Join-Path $npm "package-lock.json")
    Assert-Fails (Invoke-Client) "package-lock.json" "a missing package-lock.json"
    if (Test-Path $marker) { throw "The client ran without a lock file." }

    # Lifecycle scripts, with a synthetic local package only. The fixture project's own preinstall is the control: it
    # leaves a marker under a plain "npm ci", and neither it nor the dependency's postinstall may under the runner.
    Reset-Npm
    $ran = Join-Path $root "scripts-ran"
    New-Item -ItemType Directory $ran | Out-Null
    function Get-Writer([string]$Name) { "node -e ""require('fs').writeFileSync('$((Join-Path $ran $Name).Replace('\', '/'))','x')""" }
    $dep = Join-Path $root "fixture"
    New-Item -ItemType Directory $dep | Out-Null
    @{ name = "sysacta-fixture"; version = "1.0.0"; scripts = @{ postinstall = (Get-Writer "dependency") } } |
        ConvertTo-Json | Set-Content (Join-Path $dep "package.json")
    Push-Location $npm
    try {
        npm pack $dep --ignore-scripts --silent | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Could not pack the fixture." }
        # An absolute path: the runner copies only its own three files into the directory it installs in.
        $tarball = (Join-Path $npm "sysacta-fixture-1.0.0.tgz").Replace('\', '/')
        @{ name = "fixture-root"; version = "0.0.0"; private = $true; scripts = @{ preinstall = (Get-Writer "root") }
           dependencies = @{ "sysacta-fixture" = "file:$tarball" } } | ConvertTo-Json | Set-Content package.json
        Remove-Item package-lock.json
        npm install --package-lock-only --ignore-scripts --no-audit --no-fund --silent
        if ($LASTEXITCODE -ne 0) { throw "Could not lock the fixture." }

        npm ci --no-audit --no-fund --silent
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path (Join-Path $ran "root")) -or -not (Test-Path (Join-Path $ran "dependency"))) {
            throw "Control failed: the fixture's scripts did not run."
        }
        Remove-Item (Join-Path $ran "*"), node_modules -Recurse -Force
    } finally { Pop-Location }
    $result = Invoke-Client
    if ($result.Code -ne 0 -or -not (Test-Path $marker)) { throw "The fixture install did not reach the client:`n$($result.Output)" }
    $leftovers = @(Get-ChildItem $ran)
    if ($leftovers.Count -gt 0) { throw "A lifecycle script ran: $($leftovers.Name -join ', ')" }
    Write-Host "ok: no lifecycle script ran"
} finally {
    Remove-Item -Recurse -Force $root -ErrorAction SilentlyContinue
}
