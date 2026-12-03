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
# silently left out of the build. So every locked package must be in what was actually restored.
foreach ($project in $projects) {
    $dir = Split-Path $project
    $lock = Get-Content (Join-Path $dir "packages.lock.json") -Raw | ConvertFrom-Json -AsHashtable
    $assets = Get-Content (Join-Path $dir "obj/project.assets.json") -Raw | ConvertFrom-Json -AsHashtable
    $restored = @($assets.libraries.Keys)
    foreach ($framework in $lock.dependencies.Values) {
        foreach ($package in $framework.GetEnumerator() | Where-Object { $_.Value.type -ne "Project" }) {
            $id = "$($package.Key)/$($package.Value.resolved)"
            if ($restored -notcontains $id) { throw "$project : locked package $id was not restored." }
        }
    }
}
