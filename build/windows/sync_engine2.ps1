# Copies the frame generation engine (native/sbfe2) from one engine commit into this tree, as it ships.
#   powershell -ExecutionPolicy Bypass -File build\windows\sync_engine2.ps1 <commit>
# The commit must be in this repository's object store (any branch or worktree of it). Its native/sbfe2 replaces the
# folder here; build output (native/sbfe2/build) is kept. Left out of the copy:
#   harness/    the offline measurement program and its test scenes: not part of the shipped engine, and it compiles
#               the previous engine's sources, which this tree no longer builds
#   any file that is not source, build script or test source (see $keep below): pictures, data, model files
# CMakeLists.txt loses the harness target. The script stops when that edit no longer fits the file.
# Afterwards: build\windows\build.ps1 (or the steps in prerelease_check.ps1 "native") builds sb_framegen.exe from it.
param([Parameter(Mandatory = $true)][string]$Commit)
$ErrorActionPreference = "Stop"
$root = (Resolve-Path "$PSScriptRoot\..\..").Path
$dst = Join-Path $root "native\sbfe2"

$hash = (& git -C $root rev-parse --verify --quiet "$Commit^{commit}")
if ($LASTEXITCODE -ne 0 -or -not $hash) { throw "commit $Commit is not in this repository" }
$hash = $hash.Trim()
$files = @(& git -C $root -c core.quotepath=off ls-tree -r --name-only $hash -- native/sbfe2)
if (-not ($files -contains "native/sbfe2/CMakeLists.txt")) { throw "$hash has no native/sbfe2/CMakeLists.txt" }

# what is copied: source, shaders, build script, tests (C++ and the C# protocol test)
$keep = '\.(cpp|h|hpp|hlsl|hlsli|rc|cs|csproj|txt)$|(^|/)\.gitignore$'
$take = @(); $left = @()
foreach ($f in $files) {
  $rel = $f.Substring("native/sbfe2/".Length)
  if ($rel -like "harness/*" -or $rel -notmatch $keep) { $left += $rel } else { $take += $f }
}

$tmp = Join-Path ([IO.Path]::GetTempPath()) ("sb-engine-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force $tmp | Out-Null
try {
  $tar = Join-Path $tmp "engine.tar"
  & git -C $root archive --format=tar -o $tar $hash -- $take
  if ($LASTEXITCODE -ne 0) { throw "git archive failed" }
  & tar.exe -x -f $tar -C $tmp
  if ($LASTEXITCODE -ne 0) { throw "tar failed" }

  # CMakeLists.txt without the harness: its target, its shaders and the previous engine's folder it compiles
  $cm = Join-Path $tmp "native\sbfe2\CMakeLists.txt"
  $out = New-Object System.Collections.Generic.List[string]
  $out.Add("# Copied by build/windows/sync_engine2.ps1 from engine commit $hash (without the measurement harness).")
  $out.Add("# SB Frame Engine 2.0: the frame generation engine the app starts (sb_framegen.exe + shaders\*.cso).")
  foreach ($l in [IO.File]::ReadAllLines($cm)) {
    if ($l -match '^\s*foreach\(T .*\bsbfe2_harness\b') { $out.Add(($l -replace ' sbfe2_harness\b', '')); continue }
    if ($l -match '^\s*set\(HARNESS_SHADERS\b') { $out.Add("set(HARNESS_SHADERS)"); continue }
    if ($l -match 'sbfe2_harness|FRAMEGEN_DIR|FRAMEGEN_SHADERS') { continue }
    if ($l -match '^\s*#.*(harness|native/framegen|shipping (source|interpolation))') { continue }
    # a list in a comment whose last item was dropped ends with its comma; two blank lines become one
    if ($l -notmatch '^\s*#' -and $out.Count -and $out[$out.Count - 1] -match '^\s*#.*,\s*$') { $out[$out.Count - 1] = $out[$out.Count - 1].TrimEnd(' ', ',') }
    if ($l.Trim() -eq "" -and $out.Count -and $out[$out.Count - 1].Trim() -eq "") { continue }
    $out.Add($l)
  }
  $text = ($out -join "`n") + "`n"
  if ($text -match 'sbfe2_harness|FRAMEGEN_DIR|harness/(main|Metrics|Png|ShippingBridge)') {
    throw "CMakeLists.txt of $hash still names the harness after the edit: adapt this script"
  }
  [IO.File]::WriteAllText($cm, $text, (New-Object Text.UTF8Encoding($false)))

  # replace the folder, keeping build output
  if (Test-Path $dst) {
    Get-ChildItem $dst -Force | Where-Object { $_.Name -ne "build" } | Remove-Item -Recurse -Force
  } else { New-Item -ItemType Directory -Force $dst | Out-Null }
  Copy-Item -Recurse -Force (Join-Path $tmp "native\sbfe2\*") $dst
} finally { Remove-Item -Recurse -Force $tmp -ErrorAction SilentlyContinue }

Write-Host "native/sbfe2 <- $hash ($($take.Count) files)"
if ($left.Count) { Write-Host "left out ($($left.Count)):"; $left | ForEach-Object { Write-Host "  $_" } }
Write-Host "next: build\windows\prerelease_check.ps1 -Only native,app (engine tests, protocol test, app tests), then build.ps1"
