# Pre-release checks: everything that must pass before a release is pushed. Run by the release .cmd
# (build\windows\templates\release.cmd.template) before anything leaves the PC, and by CI on every v* tag (build.yml).
#   powershell -ExecutionPolicy Bypass -File build\windows\prerelease_check.ps1 [-Version 0.9.0] [-SiteRef rc/0.9-site]
#              [-Terms dry|strict] [-Base v0.8.22] [-Ci]
#
#   version      csproj <Version> = -Version (when given) = the top section of RELEASE_NOTES.md (## SystemBoost <v>, no
#                "release candidate" wording left in it) = SBOM.json; the licence agreement constants agree (terms gate)
#   app tests    every app\SystemBoost.*.Tests project (dotnet run -c Release), and the app's Release build with 0 errors
#   server       every server\license-worker\test_*.mjs (PGlite: the version of package-lock.json, install_pinned.ps1)
#   SBOM         node tools\sbom\test_sbom.mjs
#   terms        build\windows\check_terms_gate.ps1 logic. -Terms strict: the gate must pass as the files are (after the
#                release-day stamp; CI uses this). -Terms dry (default): a version still "pending" passes when stamping it
#                today in a temporary copy passes the gate (the release .cmd stamps for real after these checks).
#   native       the native tests that need no GPU, built with the Visual Studio CMake into a temporary folder:
#                the frame generation engine (native\sbfe2): sbfe2_tests (its own modules), the protocol test (its sample
#                lines read by the app's own parsers, native\sbfe2\tests\app-parser) and, not with -Ci, sbfe2_livetest
#                (the whole engine on WARP, Windows' software renderer, on a desktop of its own: nothing on the screen);
#                validate_test, amd_test (helper). Skipped without Visual Studio.
#   site         -SiteRef: the site branch rebuilt from this release's eula.txt (src\build.py) equals what is committed
#                there (line endings aside). Without -SiteRef: skipped.
#   local paths  no tracked file names a folder of a person on this PC (C:\Users\<name>\...), part of "secrets"
#   secrets      added lines of the diff since the previous release tag (-Base, default: the newest v* tag before HEAD)
#                have no private keys, tokens or secret files
#   private      the release commit holds no work that stays on this PC: no path and no commit of a local-only branch.
#                What is local-only is listed outside the repository, in <git dir>\info\private-work.txt: lines
#                "path <regex>" (a file of the release tree) and "branch <branch or pattern/>". On the owner's PC a
#                missing list fails the check; -Ci (no local branches there) skips it.
# Exit code 1 when any check fails; a skipped check is listed but does not fail.
param(
  [string]$Version = "",
  [string]$SiteRef = "",
  [ValidateSet("dry", "strict")][string]$Terms = "dry",
  [string]$Base = "",
  [switch]$Ci,
  # only some checks (the release .cmd re-checks terms and site after stamping): version, app, server, sbom, terms,
  # native, site, secrets, private
  [string[]]$Only = @()
)
$ErrorActionPreference = "Continue"
$root = (Resolve-Path "$PSScriptRoot\..\..").Path
Set-Location $root
if ($Ci) { $Terms = "strict" }
else {
  # On the owner's PC: below normal priority (child processes inherit it) and two build jobs, so a game or anything
  # else in use stays smooth. Nothing here uses the GPU.
  try { (Get-Process -Id $PID).PriorityClass = "BelowNormal" } catch { }
  $env:MSBUILDDISABLENODEREUSE = "1"
}
$Only = @($Only -split ',' | ForEach-Object { $_.Trim() } | Where-Object { $_ })   # -File passes "a,b" as one string
function Test-Wanted([string]$n) { return ($Only.Count -eq 0) -or ($Only -contains $n) }
$results = New-Object System.Collections.Generic.List[object]
function Add-Result([string]$name, [string]$status, [string]$detail) {
  $results.Add([pscustomobject]@{ Check = $name; Status = $status; Detail = $detail })
  $color = switch ($status) { "PASS" { "Green" } "SKIP" { "Yellow" } default { "Red" } }
  Write-Host ("[{0}] {1}: {2}" -f $status, $name, $detail) -ForegroundColor $color
}
function Invoke-Native([string]$exe, [string[]]$argList, [string]$dir = $root, [string]$stdin = $null) {
  # Output as text; stderr joined (Windows PowerShell 5.1 would otherwise turn stderr lines into errors)
  $psi = New-Object System.Diagnostics.ProcessStartInfo
  $psi.FileName = $exe
  $psi.Arguments = ($argList | ForEach-Object { if ($_ -match '[\s"]') { '"' + ($_ -replace '"', '\"') + '"' } else { $_ } }) -join ' '
  $psi.WorkingDirectory = $dir
  $psi.UseShellExecute = $false
  $psi.RedirectStandardOutput = $true
  $psi.RedirectStandardError = $true
  $psi.StandardOutputEncoding = [Text.Encoding]::UTF8
  $psi.StandardErrorEncoding = [Text.Encoding]::UTF8
  if ($stdin) { $psi.RedirectStandardInput = $true }   # [string] turns $null into "": empty means no input
  $p = [Diagnostics.Process]::Start($psi)
  if ($stdin) {
    # UTF-8 without a byte order mark, whatever the console code page
    $bytes = (New-Object Text.UTF8Encoding($false)).GetBytes($stdin)
    $p.StandardInput.BaseStream.Write($bytes, 0, $bytes.Length)
    $p.StandardInput.Close()
  }
  $errTask = $p.StandardError.ReadToEndAsync()
  $out = $p.StandardOutput.ReadToEnd()
  $p.WaitForExit()
  return [pscustomobject]@{ Code = $p.ExitCode; Text = ($out + $errTask.Result) }
}
function Get-LastLines([string]$text, [int]$n = 15) { (($text -split "`r?`n") | Where-Object { $_ -ne "" } | Select-Object -Last $n) -join "`n" }
function Find-Exe([string]$name) { $c = Get-Command $name -ErrorAction SilentlyContinue; if ($c) { return $c.Source } return $null }

# The .NET SDK of global.json: unpacked beside the repository folder when it is not installed. An older dotnet.exe on PATH
# does not look there by itself. The SBOM tool below starts "dotnet" too, so it goes on PATH.
$sdkDir = Join-Path (Split-Path $root) "dotnet10"
if (Test-Path "$sdkDir\dotnet.exe") { $env:PATH = "$sdkDir;$env:PATH" }
$node = Find-Exe "node"
$dotnet = Find-Exe "dotnet"
$git = Find-Exe "git"
Write-Host "SystemBoost pre-release checks in $root" -ForegroundColor Cyan

# ---------------------------------------------------------------- version consistency
if (Test-Wanted "version") { try {
  $csproj = Get-Content "app\SystemBoost.App\SystemBoost.App.csproj" -Raw -Encoding UTF8
  $csv = [regex]::Match($csproj, '<Version>([^<]+)</Version>').Groups[1].Value
  if (-not $Version) { $Version = $csv }
  $notes = Get-Content "RELEASE_NOTES.md" -Encoding UTF8
  $top = ($notes | Where-Object { $_ -match '^## ' } | Select-Object -First 1)
  $topVer = [regex]::Match([string]$top, '^## SystemBoost\s+(\S+)').Groups[1].Value
  $topBlock = @(); $inTop = $false
  foreach ($l in $notes) { if ($l -match '^## ') { if ($inTop) { break } ; $inTop = $true }; if ($inTop) { $topBlock += $l } }
  $sbom = (Get-Content "SBOM.json" -Raw -Encoding UTF8 | ConvertFrom-Json).metadata.component.version
  $problems = @()
  if ($csv -ne $Version) { $problems += "csproj $csv != $Version" }
  if ($topVer -ne $Version) { $problems += "RELEASE_NOTES.md top section is '$top'" }
  # the Korean words for "release candidate" and "not released yet", from char codes: Windows PowerShell 5.1 reads this file in the ANSI code page
  $rcWords = (-join [char[]](0xCD9C, 0xC2DC, 0x20, 0xD6C4, 0xBCF4)) + "|" + (-join [char[]](0xC544, 0xC9C1, 0x20, 0xCD9C, 0xC2DC, 0xD558, 0xC9C0, 0x20, 0xC54A, 0xC740))
  if (($topBlock -join "`n") -match $rcWords) { $problems += "RELEASE_NOTES.md top section still calls itself a release candidate" }
  # the notes of this release name the size of the compatibility list: "<games> N ..., <anti-cheats> M" (the Korean words from
  # char codes, as above). Any section without such a line is fine.
  $list = Get-Content "app\SystemBoost.App\Assets\game-compat.json" -Raw -Encoding UTF8 | ConvertFrom-Json
  $wGame = -join [char[]](0xAC8C, 0xC784); $wAc = -join [char[]](0xC548, 0xD2F0, 0xCE58, 0xD2B8)
  foreach ($m in [regex]::Matches(($topBlock -join "`n"), "$wGame (\d+)\S{1,3} $wAc (\d+)")) {
    if ([int]$m.Groups[1].Value -ne $list.games.Count -or [int]$m.Groups[2].Value -ne $list.antiCheats.Count) { $problems += "RELEASE_NOTES.md says '$($m.Value)', the list has $($list.games.Count) games and $($list.antiCheats.Count) anti-cheats" }
  }
  foreach ($m in [regex]::Matches(($topBlock -join "`n"), "(\d+)\D $wGame\(")) {
    if ([int]$m.Groups[1].Value -ne $list.games.Count) { $problems += "RELEASE_NOTES.md names $($m.Groups[1].Value) games, the list has $($list.games.Count)" }
  }
  if ($sbom -ne $Version) { $problems += "SBOM.json $sbom != $Version (node tools\sbom\make_sbom.mjs)" }
  if ($problems.Count) { Add-Result "version" "FAIL" ($problems -join "; ") } else { Add-Result "version" "PASS" "$Version (csproj, RELEASE_NOTES.md, SBOM.json)" }
} catch { Add-Result "version" "FAIL" $_.Exception.Message } }

# ---------------------------------------------------------------- app tests and build
if (-not (Test-Wanted "app")) { }
elseif (-not $dotnet) { Add-Result "app tests" "FAIL" "dotnet is not installed" }
else {
  foreach ($proj in (Get-ChildItem "app" -Directory | Where-Object { $_.Name -like "SystemBoost.*.Tests" } | Sort-Object Name)) {
    $r = Invoke-Native $dotnet @("run", "--project", $proj.FullName, "-c", "Release")
    $sum = [regex]::Matches($r.Text, '(\d+) passed, (\d+) failed[^\r\n]*') | Select-Object -Last 1
    if ($r.Code -eq 0) { Add-Result $proj.Name "PASS" ([string]$sum.Value) }
    else { Add-Result $proj.Name "FAIL" ("exit $($r.Code) " + [string]$sum.Value + "`n" + (Get-LastLines $r.Text)) }
  }
  $r = Invoke-Native $dotnet @("build", "app\SystemBoost.App\SystemBoost.App.csproj", "-c", "Release", "-nologo", "-m:2")
  $errs = [regex]::Matches($r.Text, ': error ').Count
  if ($r.Code -eq 0 -and $errs -eq 0) { Add-Result "app Release build" "PASS" "0 errors" }
  else { Add-Result "app Release build" "FAIL" ("exit $($r.Code), $errs error lines`n" + (Get-LastLines $r.Text)) }
}

# ---------------------------------------------------------------- server tests
$worker = Join-Path $root "server\license-worker"
if (-not $node) { Add-Result "server tests" "FAIL" "node is not installed" }
else {
  if (Test-Wanted "server") {
  $fails = @(); $count = 0
  $r = Invoke-Native "powershell" @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "$PSScriptRoot\install_pinned.ps1", "-What", "tests")
  if ($r.Code -ne 0) { $fails += "PGlite was not installed: " + (Get-LastLines $r.Text 5) }
  foreach ($t in (Get-ChildItem $worker -Filter "test_*.mjs" | Sort-Object Name)) {
    $count++
    $r = Invoke-Native $node @($t.FullName) $worker
    if ($r.Code -ne 0) { $fails += "$($t.Name): " + (Get-LastLines $r.Text 5) }
  }
  if ($fails.Count) { Add-Result "server tests" "FAIL" ("$($fails.Count) of $count failed`n" + ($fails -join "`n")) }
  else { Add-Result "server tests" "PASS" "$count files" }
  }

  if (Test-Wanted "sbom") {
  $r = Invoke-Native $node @("tools\sbom\test_sbom.mjs")
  if ($r.Code -eq 0) { Add-Result "SBOM" "PASS" (Get-LastLines $r.Text 1) } else { Add-Result "SBOM" "FAIL" (Get-LastLines $r.Text) }
  }

  # ------------------------------------------------------------ terms gate
  if (Test-Wanted "terms") {
  $tool = Join-Path $worker "terms_meta.mjs"
  $r = Invoke-Native $node @($tool, "check")
  if ($r.Code -eq 0) { Add-Result "terms gate" "PASS" (Get-LastLines $r.Text 1) }
  elseif ($Terms -eq "dry" -and $r.Text -match 'still pending') {
    # Stamp today in a temporary copy of the files the stamp reads and writes, with the tools copied too, so /terms is
    # rebuilt there as on release day. Nothing in the repository changes.
    $tmp = Join-Path ([IO.Path]::GetTempPath()) ("sb-terms-" + [guid]::NewGuid().ToString("N"))
    try {
      New-Item -ItemType Directory -Force "$tmp\app\SystemBoost.App\Services", "$tmp\server\license-worker\src" | Out-Null
      Copy-Item -Recurse "app\SystemBoost.App\Assets" "$tmp\app\SystemBoost.App\"
      Copy-Item "app\SystemBoost.App\Services\Eula.cs" "$tmp\app\SystemBoost.App\Services\"
      Copy-Item "server\license-worker\src\purchase_note.js", "server\license-worker\src\terms_page.js" "$tmp\server\license-worker\src\"
      Copy-Item "server\license-worker\*.mjs" "$tmp\server\license-worker\"
      Copy-Item "server\license-worker\src\*.js" "$tmp\server\license-worker\src\" -Force
      if (Test-Path "server\license-worker\package.json") { Copy-Item "server\license-worker\package.json" "$tmp\server\license-worker\" }
      $tmpTool = "$tmp\server\license-worker\terms_meta.mjs"
      $s = Invoke-Native $node @($tmpTool, "stamp")
      $c = Invoke-Native $node @($tmpTool, "check")
      if ($s.Code -eq 0 -and $c.Code -eq 0) { Add-Result "terms gate" "PASS" ("pending; stamping today passes: " + (Get-LastLines $s.Text 1) + ". The release .cmd stamps it for real.") }
      else { Add-Result "terms gate" "FAIL" ("pending, and stamping today would not pass:`n" + (Get-LastLines ($s.Text + $c.Text))) }
    } finally { Remove-Item -Recurse -Force $tmp -ErrorAction SilentlyContinue }
  }
  else { Add-Result "terms gate" "FAIL" (Get-LastLines $r.Text) }
  $r = Invoke-Native $node @((Join-Path $worker "test_terms_meta.mjs"))
  if ($r.Code -ne 0) { Add-Result "terms gate tests" "FAIL" (Get-LastLines $r.Text) }
  # the generated dashboard copy of terms.json is current (check_terms_gate.ps1 rebuilds it after a stamp or notice)
  $r = Invoke-Native $node @((Join-Path $worker "test_metrics.mjs")) $worker
  if ($r.Code -ne 0) { Add-Result "terms in the dashboard" "FAIL" "server\license-worker\src\terms_admin.js is stale: node build_admin.mjs" }
  }
}

# ---------------------------------------------------------------- native tests (no GPU)
if (Test-Wanted "native") {
$cmake = Find-Exe "cmake"
if (-not $cmake) {
  $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
  if (Test-Path $vswhere) {
    foreach ($vs in (& $vswhere -all -prerelease -property installationPath)) {
      $c = Join-Path $vs "Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe"
      if (Test-Path $c) { $cmake = $c; break }
    }
  }
}
if (-not $cmake) { Add-Result "native tests" "SKIP" "Visual Studio CMake not found (CI runs them on Linux in the tests job)" }
else {
  $nb = Join-Path ([IO.Path]::GetTempPath()) ("sb-native-" + [guid]::NewGuid().ToString("N"))
  try {
    New-Item -ItemType Directory -Force "$nb\src" | Out-Null
    $r2 = $root -replace '\\', '/'
    @(
      "cmake_minimum_required(VERSION 3.20)", "project(sb_native_tests CXX)", "set(CMAKE_CXX_STANDARD 20)",
      "add_compile_options(/utf-8 /EHsc /permissive-)",
      "add_executable(validate_test `"$r2/native/helper/tests/validate_test.cpp`")",
      "add_executable(amd_test `"$r2/native/helper/tests/amd_test.cpp`" `"$r2/native/helper/src/amd.cpp`")"
    ) | Set-Content -Encoding ASCII "$nb\src\CMakeLists.txt"
    $r = Invoke-Native $cmake @("-S", "$nb\src", "-B", "$nb\build", "-A", "x64")
    if ($r.Code -eq 0) { $r = Invoke-Native $cmake @("--build", "$nb\build", "--config", "Release", "--parallel", "2") }
    # the engine with its own build script (its shaders too, which sbfe2_livetest loads)
    $engineTargets = @("--target", "sbfe2_tests") + $(if ($Ci) { @() } else { @("sbfe2_livetest") })
    if ($r.Code -eq 0) { $r = Invoke-Native $cmake @("-S", "$root\native\sbfe2", "-B", "$nb\engine", "-A", "x64") }
    if ($r.Code -eq 0) { $r = Invoke-Native $cmake (@("--build", "$nb\engine", "--config", "Release", "--parallel", "2") + $engineTargets) }
    if ($r.Code -ne 0) { Add-Result "native tests" "FAIL" ("build failed`n" + (Get-LastLines $r.Text)) }
    else {
      $bad = @()
      $tests = @("sbfe2_tests", "app-parser") + $(if ($Ci) { @() } else { @("sbfe2_livetest") }) + @("validate_test", "amd_test")
      foreach ($t in $tests) {
        $x = switch ($t) {
          "sbfe2_tests" { Invoke-Native "$nb\engine\Release\sbfe2_tests.exe" @() }
          "sbfe2_livetest" { Invoke-Native "$nb\engine\Release\sbfe2_livetest.exe" @() "$nb\engine\Release" }
          "app-parser" {
            $s = Invoke-Native "$nb\engine\Release\sbfe2_tests.exe" @("--samples")
            if ($s.Code -ne 0) { $s } else {
              Invoke-Native $dotnet @("run", "--project", "$root\native\sbfe2\tests\app-parser", "-c", "Release", "-p:Tfm=net10.0") $root $s.Text
            }
          }
          default { Invoke-Native "$nb\build\Release\$t.exe" @() }
        }
        if ($x.Code -ne 0) { $bad += "$t exit $($x.Code): " + (Get-LastLines $x.Text 5) }
      }
      if ($bad.Count) { Add-Result "native tests" "FAIL" ($bad -join "`n") } else { Add-Result "native tests" "PASS" ($tests -join ", ") }
    }
  } finally { Remove-Item -Recurse -Force $nb -ErrorAction SilentlyContinue }
}
}

# ---------------------------------------------------------------- site
if (-not (Test-Wanted "site")) { }
elseif (-not $SiteRef) { Add-Result "site" "SKIP" "no -SiteRef (the release .cmd passes the site branch)" }
elseif (-not $git) { Add-Result "site" "FAIL" "git is not installed" }
else {
  $py = Find-Exe "python"; if (-not $py) { $py = Find-Exe "py" }
  $sd = Join-Path ([IO.Path]::GetTempPath()) ("sb-site-" + [guid]::NewGuid().ToString("N"))
  try {
    New-Item -ItemType Directory -Force $sd | Out-Null
    $zip = "$sd.zip"
    $a = Invoke-Native $git @("archive", "--format=zip", "-o", $zip, $SiteRef)
    if ($a.Code -ne 0) { throw "git archive $SiteRef failed: " + (Get-LastLines $a.Text 3) }
    Expand-Archive -Path $zip -DestinationPath $sd -Force
    Remove-Item $zip -Force
    if (-not (Test-Path (Join-Path $sd "src\build.py"))) { throw "$SiteRef has no src/build.py" }
    $before = @{}; $pages = @(Get-ChildItem $sd -Filter "*.html" | ForEach-Object { $_.Name }); foreach ($f in $pages) { $before[$f] = ((Get-Content (Join-Path $sd $f) -Raw -Encoding UTF8) -replace "`r`n", "`n") }
    if (-not $py) { throw "python is not installed" }
    $r = Invoke-Native $py @("-X", "utf8", "-I", "src/build.py", (Join-Path $root "app\SystemBoost.App\Assets\eula.txt")) $sd
    if ($r.Code -ne 0) { throw ("src/build.py failed: " + (Get-LastLines $r.Text)) }
    $diff = @(); foreach ($f in $pages) { if (((Get-Content (Join-Path $sd $f) -Raw -Encoding UTF8) -replace "`r`n", "`n") -ne $before[$f]) { $diff += $f } }
    if ($diff.Count) { Add-Result "site" "FAIL" ("$SiteRef is not built from this release's files (eula.txt, release notes): " + ($diff -join ", ") + " differ. Rebuild the site and commit it there.") }
    else { Add-Result "site" "PASS" "$SiteRef rebuilds to the same pages ($($pages -join ', '))" }
  } catch { Add-Result "site" "FAIL" $_.Exception.Message }
  finally { Remove-Item -Recurse -Force $sd -ErrorAction SilentlyContinue }
}

# ---------------------------------------------------------------- secrets in the diff, private work
if (-not $git) { Add-Result "secrets" "FAIL" "git is not installed"; Add-Result "private" "FAIL" "git is not installed" }
else {
  if (Test-Wanted "secrets") {
  # the repository is public: a path with somebody's account name in it has no place there. Made-up names for tests are
  # allowed: u, me, you, user, name, <...>, %...%
  $who = (Invoke-Native $git @("grep", "-nIiP", '[A-Z]:[\\/]+Users[\\/]+(?!(u|me|you|user|username|name|public|default|runneradmin)\b|\x{D64D}\x{AE38}\x{B3D9})[\p{L}\p{N}]|(?<![\w/])/(c/Users|Users|home)/(?!(u|me|you|user|username|name|shared|runner)\b)[\p{L}\p{N}]+/', "HEAD", "--", ".", ":!THIRD_PARTY_NOTICES.*")).Text -split "`r?`n" | Where-Object { $_ }
  if ($who) { Add-Result "local paths" "FAIL" (($who | Select-Object -First 10 | ForEach-Object { $_.Substring(0, [Math]::Min(160, $_.Length)) }) -join "`n") }
  else { Add-Result "local paths" "PASS" "no tracked file has a path of somebody's user folder" }
  if (-not $Base) { $Base = ((Invoke-Native $git @("describe", "--tags", "--abbrev=0", "--match", "v*", "HEAD^")).Text).Trim() }
  $baseOk = (Invoke-Native $git @("rev-parse", "--verify", "--quiet", "$Base^{commit}")).Code -eq 0
  if (-not $baseOk) { Add-Result "secrets" "FAIL" "previous release tag '$Base' not found (pass -Base)" }
  else {
    $patterns = @(
      @{ n = "private key"; r = '-----BEGIN ([A-Z]+ )?PRIVATE KEY-----' },
      @{ n = "GitHub token"; r = '\b(ghp|gho|ghu|ghs|ghr)_[A-Za-z0-9]{30,}|\bgithub_pat_[A-Za-z0-9_]{40,}' },
      @{ n = "AWS key"; r = '\bAKIA[0-9A-Z]{16}\b' },
      @{ n = "Slack token"; r = '\bxox[abprs]-[A-Za-z0-9-]{10,}' },
      @{ n = "Stripe/LS live key"; r = '\b(sk|rk)_live_[A-Za-z0-9]{16,}' },
      @{ n = "Resend key"; r = '\bre_[A-Za-z0-9]{8,}_[A-Za-z0-9]{16,}' },
      @{ n = "Discord webhook"; r = 'discord(app)?\.com/api(/v\d+)?/webhooks/\d{5,}/[A-Za-z0-9_-]{40,}' },
      @{ n = "JWT"; r = '\beyJ[A-Za-z0-9_-]{15,}\.eyJ[A-Za-z0-9_-]{15,}\.[A-Za-z0-9_-]{10,}' },
      @{ n = "Cloudflare/API token assignment"; r = '(?i)(api[_-]?token|secret[_-]?key|service[_-]?role|password)\s*[:=]\s*["''][A-Za-z0-9_\-]{24,}["'']' }
    )
    $added = (Invoke-Native $git @("diff", "--unified=0", "--no-color", "$Base..HEAD")).Text -split "`r?`n"
    $hits = @(); $file = ""
    foreach ($l in $added) {
      if ($l -like "+++ b/*") { $file = $l.Substring(6); continue }
      if (-not $l.StartsWith("+") -or $l.StartsWith("+++")) { continue }
      foreach ($p in $patterns) { if ($l -match $p.r) { $hits += "$file : $($p.n)" } }
    }
    $names = (Invoke-Native $git @("diff", "--name-only", "--diff-filter=A", "$Base..HEAD")).Text -split "`r?`n" | Where-Object { $_ }
    foreach ($n in $names) {
      if ($n -match '(^|/)(\.env(\..*)?|\.dev\.vars|license\.key|account\.json|id_rsa|id_ed25519)$' -or $n -match '\.(pem|p12|pfx|key|snk)$') { $hits += "$n : secret-looking file added" }
    }
    $hits = $hits | Select-Object -Unique
    if ($hits.Count) { Add-Result "secrets" "FAIL" ("since ${Base}:`n" + ($hits -join "`n")) }
    else { Add-Result "secrets" "PASS" "no secrets in lines added since $Base" }
  }

  }
  if (Test-Wanted "private") {
  $common = ((Invoke-Native $git @("rev-parse", "--path-format=absolute", "--git-common-dir")).Text).Trim()
  $listFile = Join-Path $common "info\private-work.txt"
  $privatePaths = @(); $privateRefs = @()
  if (Test-Path $listFile) {
    foreach ($l in (Get-Content $listFile -Encoding UTF8)) {
      if ($l -match '^\s*path\s+(\S.*?)\s*$') { $privatePaths += $Matches[1] }
      elseif ($l -match '^\s*branch\s+(\S+)\s*$') { $privateRefs += "refs/heads/" + $Matches[1] }
    }
  }
  if (-not $privatePaths.Count -or -not $privateRefs.Count) {
    if ($Ci) { Add-Result "private" "SKIP" "no list of local-only work here (checked on the owner's PC before the push)" }
    else { Add-Result "private" "FAIL" "$listFile is missing or names no path and branch: local-only work cannot be checked" }
  } else {
  $tree = (Invoke-Native $git @("-c", "core.quotepath=off", "ls-tree", "-r", "--name-only", "HEAD")).Text -split "`r?`n" | Where-Object { $_ }
  $bad = $tree | Where-Object { $n = $_; @($privatePaths | Where-Object { $n -match $_ }).Count -gt 0 }
  $leaks = @()
  $branches = (Invoke-Native $git (@("for-each-ref", "--format=%(refname:short)") + $privateRefs)).Text -split "`r?`n" | Where-Object { $_ }
  $upstream = if ((Invoke-Native $git @("rev-parse", "--verify", "--quiet", "origin/main")).Code -eq 0) { "origin/main" } else { $Base }
  if ($upstream -and $branches) {
    # private-only commits: on a private branch, not on the released main and not on any other local branch (shared
    # work such as feat/measure that a private branch was started from is not private). The branch being released
    # is left out of "other", so merging a private branch into it is caught.
    $current = ((Invoke-Native $git @("symbolic-ref", "--quiet", "--short", "HEAD")).Text).Trim()
    $others = (Invoke-Native $git @("for-each-ref", "--format=%(refname:short)", "refs/heads/")).Text -split "`r?`n" |
      Where-Object { $_ -and ($branches -notcontains $_) -and $_ -ne $current -and ((Invoke-Native $git @("merge-base", "--is-ancestor", "HEAD", $_)).Code -ne 0) }
    $mine = @{}; foreach ($c in ((Invoke-Native $git @("rev-list", "HEAD", "--not", $upstream)).Text -split "`r?`n" | Where-Object { $_ })) { $mine[$c] = $true }
    foreach ($b in $branches) {
      foreach ($c in ((Invoke-Native $git (@("rev-list", $b, "--not", $upstream) + @($others))).Text -split "`r?`n" | Where-Object { $_ })) {
        if ($mine.ContainsKey($c)) { $leaks += "$b commit $($c.Substring(0, 9))" }
      }
    }
  }
  if ($bad -or $leaks) { Add-Result "private" "FAIL" ((@($bad) + @($leaks) | Select-Object -First 20) -join "`n") }
  else { Add-Result "private" "PASS" "none of the $($privatePaths.Count) listed paths, no commit of the $(@($branches).Count) listed branches" }
  }
  }
}

# ---------------------------------------------------------------- summary
$failed = @($results | Where-Object { $_.Status -eq "FAIL" })
$skipped = @($results | Where-Object { $_.Status -eq "SKIP" })
Write-Host ""
Write-Host ("{0} checks: {1} passed, {2} failed, {3} skipped" -f $results.Count, ($results.Count - $failed.Count - $skipped.Count), $failed.Count, $skipped.Count) -ForegroundColor $(if ($failed.Count) { "Red" } else { "Green" })
if ($failed.Count) { Write-Host ("FAILED: " + (($failed | ForEach-Object { $_.Check }) -join ", ")) -ForegroundColor Red; exit 1 }
exit 0
