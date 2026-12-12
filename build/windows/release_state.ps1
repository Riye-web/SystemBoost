# What of a release is really done already. The release .cmd (templates\release.cmd.template) asks before every step, so
# one file can be started again from wherever an earlier run stopped. Reads only, except -Step clean (below).
#   powershell -ExecutionPolicy Bypass -File build\windows\release_state.ps1 -Step <step> -Version 0.9.0 -Commit <sha> `
#              -SiteDir <folder> -SiteCommit <sha> -Repo Riye-web/SystemBoost -ServerUrl https://...
# Exit codes: 0 done, 10 still to do, 20 refuse (something else is there), anything else: could not tell (no network).
# An unexpected error ends with 1, so it is never taken for "to do".
#
#   heads    prints RELEASE=, STAMPED=, NOTICED=, SITE_HEAD= for the .cmd. HEAD may be the tested commit, the release-day
#            stamp on it, and the notice log on that; the site may have its rebuild commits. Anything else: 20.
#   clean    the folders have no uncommitted change. Files that only a stamp, notice or site rebuild writes, left by a run
#            that was cut off, are put aside with git stash (never thrown away); any other change: 20.
#   main     origin/main contains the release commit          tag      the version's tag on GitHub is the release commit
#   release  the GitHub release is complete (check_release.ps1); 11: there is no such release yet
#   site     origin/gh-pages contains the site commit         server   GET /version names the release commit or a later one
#   notice   the four notices are in terms.json and on origin/main
param(
  [Parameter(Mandatory = $true)][ValidateSet("heads", "clean", "main", "tag", "release", "site", "server", "notice")][string]$Step,
  [Parameter(Mandatory = $true)][string]$Version, [Parameter(Mandatory = $true)][string]$Commit,
  [Parameter(Mandatory = $true)][string]$SiteDir, [Parameter(Mandatory = $true)][string]$SiteCommit,
  [string]$Repo = "Riye-web/SystemBoost", [string]$ServerUrl = ""
)
$ErrorActionPreference = "Continue"   # git and gh write to stderr; exit codes decide
$root = (Resolve-Path "$PSScriptRoot\..\..").Path
$SiteDir = (Resolve-Path $SiteDir).Path
$DONE = 0; $TODO = 10; $NONE = 11; $REFUSE = 20; $UNKNOWN = 3
$stampSubject = "Terms: stamp the agreement on release day"
$noticeSubject = "Terms: log the notices of $Version"
$siteSubject = "Site: rebuilt from the agreement stamped on release day"
$termsFiles = @("app/SystemBoost.App/Assets/terms.json", "app/SystemBoost.App/Assets/eula.txt", "app/SystemBoost.App/Services/Eula.cs",
  "server/license-worker/src/purchase_note.js", "server/license-worker/src/terms_page.js", "server/license-worker/src/terms_admin.js", "server/license-worker/src/admin_page.js")
function Invoke-RepoGit([string]$dir, [string[]]$a) { $o = & git.exe -C $dir @a 2>$null; $script:code = $LASTEXITCODE; return (($o | Out-String).Trim()) }
function Stop-Unknown([string]$what) { Write-Host "release state: $what"; exit $UNKNOWN }
function Test-Ancestor([string]$dir, [string]$a, [string]$b) {
  $null = Invoke-RepoGit $dir @("merge-base", "--is-ancestor", $a, $b)
  if ($script:code -gt 1) { Stop-Unknown "cannot compare $a with $b" }
  return $script:code -eq 0
}
function Update-Remote([string]$dir) { $null = Invoke-RepoGit $dir @("fetch", "origin", "--quiet"); if ($script:code) { Stop-Unknown "git fetch failed" } }
function Get-Heads {
  $h = @{ Stamped = 0; Noticed = 0 }
  $c = Invoke-RepoGit $root @("rev-parse", "HEAD"); if ($script:code) { Stop-Unknown "no HEAD" }
  if ((Invoke-RepoGit $root @("log", "-1", "--format=%s", $c)) -eq $noticeSubject) { $h.Noticed = 1; $c = Invoke-RepoGit $root @("rev-parse", "$c~1") }
  $h.Release = $c
  if ($c -ne $Commit) {
    if ((Invoke-RepoGit $root @("log", "-1", "--format=%s", $c)) -ne $stampSubject -or (Invoke-RepoGit $root @("rev-parse", "$c~1")) -ne $Commit) { return $null }
    $h.Stamped = 1
  }
  if ($h.Noticed -and -not $h.Stamped) { return $null }
  $h.Site = Invoke-RepoGit $SiteDir @("rev-parse", "HEAD")
  if (-not (Test-Ancestor $SiteDir $SiteCommit $h.Site)) { return $null }
  foreach ($s in ((Invoke-RepoGit $SiteDir @("log", "--format=%s", "$SiteCommit..HEAD")) -split "`r?`n" | Where-Object { $_ })) { if ($s -ne $siteSubject) { return $null } }
  return $h
}
function Clear-Interrupted([string]$dir, [scriptblock]$generated) {
  $files = @((Invoke-RepoGit $dir @("-c", "core.quotepath=off", "diff", "--name-only", "HEAD")) -split "`r?`n" | Where-Object { $_ })
  if ($script:code) { Stop-Unknown "git diff failed in $dir" }
  if (-not $files.Count) { return }
  if (@($files | Where-Object { -not (& $generated $_) }).Count) { Write-Host ("uncommitted: " + ($files -join ", ")); exit $REFUSE }
  $null = Invoke-RepoGit $dir @("stash", "push", "--quiet", "-m", "left by an interrupted release of $Version")
  if ($script:code) { Stop-Unknown "git stash failed in $dir" }
  Write-Host ("put aside (git stash) what an interrupted run left: " + ($files -join ", "))
}

$h = Get-Heads
if (-not $h) { Write-Host "release state: $root or $SiteDir is not at the tested commit"; exit $REFUSE }
switch ($Step) {
  "heads" { "RELEASE=$($h.Release)"; "STAMPED=$($h.Stamped)"; "NOTICED=$($h.Noticed)"; "SITE_HEAD=$($h.Site)"; exit $DONE }
  "clean" {
    Clear-Interrupted $root { param($f) $termsFiles -contains $f }
    Clear-Interrupted $SiteDir { param($f) $f -match '^[^/]+\.(html|txt|xml)$' }
    exit $DONE
  }
  "main" {
    Update-Remote $root
    if (Test-Ancestor $root $h.Release "origin/main") { exit $DONE }
    if (Test-Ancestor $root "origin/main" $h.Release) { exit $TODO }
    exit $REFUSE
  }
  "tag" {
    $refs = Invoke-RepoGit $root @("ls-remote", "origin", "refs/tags/v$Version", "refs/tags/v$Version^{}")
    if ($script:code) { Stop-Unknown "git ls-remote failed" }
    if (-not $refs) { exit $TODO }
    $at = (($refs -split "`r?`n" | Select-Object -Last 1) -split "\s+")[0]   # the ^{} line (an annotated tag's commit) comes last
    if ($at -eq $h.Release) { exit $DONE }
    Write-Host "v$Version is on $at"; exit $REFUSE
  }
  "release" {
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot "check_release.ps1") -Version $Version -Repo $Repo
    if ($LASTEXITCODE -eq 0) { exit $DONE }
    $tags = & gh release list --repo $Repo --limit 30 --json tagName --jq ".[].tagName" 2>$null
    if ($LASTEXITCODE) { Stop-Unknown "gh release list failed" }
    if (@($tags) -contains "v$Version") { exit $TODO }
    exit $NONE
  }
  "site" {
    Update-Remote $SiteDir
    if (Test-Ancestor $SiteDir $h.Site "origin/gh-pages") { exit $DONE }
    if (Test-Ancestor $SiteDir "origin/gh-pages" $h.Site) { exit $TODO }
    exit $REFUSE
  }
  "server" {
    try { $r = (Invoke-RestMethod -Uri "$($ServerUrl.TrimEnd('/'))/version" -UseBasicParsing -TimeoutSec 30 -Headers @{ "Cache-Control" = "no-cache" }).release }
    catch {
      if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 404) { exit $TODO }   # a server from before /version
      Stop-Unknown "the server did not answer: $($_.Exception.Message)"
    }
    if ($r -notmatch '^[0-9a-f]{40}$') { exit $TODO }
    if ($r -eq $h.Release) { exit $DONE }
    Update-Remote $root
    $null = Invoke-RepoGit $root @("cat-file", "-e", "$r^{commit}")
    if ($script:code) { Write-Host "the server runs $r, a commit this PC does not have"; exit $REFUSE }
    if (Test-Ancestor $root $h.Release $r) { exit $DONE }   # a later release is deployed: never put the older one over it
    if (Test-Ancestor $root $r $h.Release) { exit $TODO }
    Write-Host "the server runs $r, which is not an earlier release"; exit $REFUSE
  }
  "notice" {
    $t = (& node -e "const m=JSON.parse(require('fs').readFileSync(process.argv[1],'utf8').replace(/^\uFEFF/,''));const v=m.versions.find(x=>x.version===m.current);console.log(v.notices.filter(n=>n.sha256===v.sha256).map(n=>n.channel).join(','))" (Join-Path $root "app\SystemBoost.App\Assets\terms.json"))
    if ($LASTEXITCODE) { Stop-Unknown "terms.json could not be read" }
    foreach ($c in "app", "server-terms", "site", "release-notes") { if (@([string]$t -split ",") -notcontains $c) { exit $TODO } }
    Update-Remote $root
    if (Test-Ancestor $root "HEAD" "origin/main") { exit $DONE }
    exit $TODO
  }
}
