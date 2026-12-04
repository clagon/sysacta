# Restores Sysacta.sln against the committed lock files, with no fallback to an unlocked restore.
# --locked-mode alone silently creates a lock file that is missing, so presence is checked first and any lock file the
# restore created or rewrote fails the run afterwards.
$ErrorActionPreference = "Stop"
Set-Location (Join-Path $PSScriptRoot "../..")

$projects = @(git ls-files -- "*.csproj")
if ($LASTEXITCODE -ne 0 -or $projects.Count -eq 0) { throw "Could not list the projects." }
$missing = @($projects | ForEach-Object { Join-Path (Split-Path $_) "packages.lock.json" } | Where-Object { -not (Test-Path $_) })
if ($missing.Count -gt 0) { throw "Missing lock file(s): $($missing -join ', ')" }

dotnet restore Sysacta.sln --locked-mode
if ($LASTEXITCODE -ne 0) { throw "Locked restore failed." }

$changed = @(git status --porcelain --untracked-files=all -- ":(glob)**/packages.lock.json")
if ($LASTEXITCODE -ne 0) { throw "Could not check the lock files." }
if ($changed.Count -gt 0) { throw "Lock files differ from the commit: $($changed -join '; ')" }

# A transitive "resolved" version edited below what its dependents require passes locked mode, and the package is then
# silently left out of the build. So within each lock file every dependency must be satisfied by the locked version.
# (Comparing with project.assets.json is not usable: on Windows it omits packages the shared framework provides.)
function Get-Version([string]$Text) { [version][regex]::Match($Text, "\d+(\.\d+)+").Value }
foreach ($project in $projects) {
    $lockFile = Join-Path (Split-Path $project) "packages.lock.json"
    $lock = Get-Content $lockFile -Raw | ConvertFrom-Json -AsHashtable
    foreach ($framework in $lock.dependencies.Values) {
        $entries = @{} # case-insensitive: project entries are lower-cased, their references are not
        foreach ($package in $framework.GetEnumerator()) { $entries[$package.Key] = $package.Value }
        foreach ($package in $framework.GetEnumerator()) {
            if (-not $package.Value.dependencies) { continue }
            foreach ($dependency in $package.Value.dependencies.GetEnumerator()) {
                $target = $entries[$dependency.Key]
                if (-not $target) { throw "$lockFile : $($package.Key) depends on $($dependency.Key), which is not locked." }
                if ($target.type -ne "Project" -and (Get-Version $target.resolved) -lt (Get-Version $dependency.Value)) {
                    throw "$lockFile : $($dependency.Key) $($target.resolved) is below what $($package.Key) requires."
                }
            }
        }
    }
}
