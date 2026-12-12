# Makes the owner's release or rollback .cmd from build\windows\templates\*.cmd.template (the owner double-clicks it).
# It only writes the file given with -Out; it never pushes, tags or deploys anything itself.
#
#   release:  powershell -ExecutionPolicy Bypass -File build\windows\new_release_cmd.ps1 -Kind release -Version 0.9.0 `
#               -Commit <sha> -RepoDir C:\dev\wt-rc -ReleaseBranch rc/0.9 -SiteCommit <sha> -SiteDir C:\dev\wt-rc-site `
#               -SiteBranch rc/0.9-site -PrevTag v0.8.22 [-ValidDays 3] -Out "<folder>\SystemBoost v0.9.0 출시.cmd"
#   rollback: powershell -ExecutionPolicy Bypass -File build\windows\new_release_cmd.ps1 -Kind rollback -BadVersion 0.9.0 `
#               -GoodVersion 0.8.22 -Out "<folder>\SystemBoost v0.9.0 배포 멈추기.cmd"
#
# One release .cmd does the whole update and can be started again after any stop (release_state.ps1 finds where it was).
# Checks before writing: the commits exist in the given folders and are what those folders have checked out; the
# release commit's csproj <Version> is -Version; every {{PLACEHOLDER}} is filled. The .cmd is written as UTF-8 without a
# BOM (a BOM breaks the first line of a .cmd) with CRLF line ends (labels and goto need them).
param(
  [ValidateSet("release", "rollback")][string]$Kind = "release",
  [string]$Version, [string]$Commit, [string]$RepoDir, [string]$ReleaseBranch,
  [string]$SiteCommit, [string]$SiteDir, [string]$SiteBranch, [string]$PrevTag,
  [string]$BadVersion, [string]$GoodVersion,
  [int]$ValidDays = 3,
  [string]$ServerUrl = "",   # default: PUBLIC_URL of server\license-worker\wrangler.toml at the release commit
  [Parameter(Mandatory = $true)][string]$Out
)
$ErrorActionPreference = "Stop"
$tplDir = Join-Path $PSScriptRoot "templates"
$validUntil = (Get-Date).AddDays($ValidDays).ToString("yyyyMMdd")
function Invoke-RepoGit([string]$dir, [string[]]$a) {
  $o = & git -C $dir @a 2>$null
  if ($LASTEXITCODE -ne 0) { throw "git -C $dir $($a -join ' ') failed" }
  return ($o | Out-String).Trim()
}
$semver = '\A\d+\.\d+\.\d+(-[0-9A-Za-z.]+)?\z'

if ($Kind -eq "release") {
  foreach ($n in "Version", "Commit", "RepoDir", "ReleaseBranch", "SiteCommit", "SiteDir", "SiteBranch", "PrevTag") {
    if (-not (Get-Variable $n -ValueOnly)) { throw "-$n is required for a release .cmd" }
  }
  if ($Version -notmatch $semver) { throw "-Version $Version is not a version" }
  $Commit = Invoke-RepoGit $RepoDir @("rev-parse", "--verify", "$Commit^{commit}")
  $SiteCommit = Invoke-RepoGit $SiteDir @("rev-parse", "--verify", "$SiteCommit^{commit}")
  if ((Invoke-RepoGit $RepoDir @("rev-parse", "HEAD")) -ne $Commit) { throw "$RepoDir has $(Invoke-RepoGit $RepoDir @('rev-parse','--short','HEAD')) checked out, not $Commit" }
  if ((Invoke-RepoGit $SiteDir @("rev-parse", "HEAD")) -ne $SiteCommit) { throw "$SiteDir has another commit checked out than $SiteCommit" }
  $csproj = Invoke-RepoGit $RepoDir @("show", "${Commit}:app/SystemBoost.App/SystemBoost.App.csproj")
  $cv = [regex]::Match($csproj, '<Version>([^<]+)</Version>').Groups[1].Value
  if ($cv -ne $Version) { throw "the csproj at $Commit says $cv, not $Version" }
  $null = Invoke-RepoGit $RepoDir @("rev-parse", "--verify", "$PrevTag^{commit}")
  if (-not $ServerUrl) { $ServerUrl = [regex]::Match((Invoke-RepoGit $RepoDir @("show", "${Commit}:server/license-worker/wrangler.toml")), '(?m)^PUBLIC_URL\s*=\s*"([^"]+)"').Groups[1].Value }
  if ($ServerUrl -notmatch '\Ahttps?://[A-Za-z0-9.:-]+\z') { throw "no server address (-ServerUrl or PUBLIC_URL in wrangler.toml)" }
  $map = @{ SERVER_URL = $ServerUrl; VERSION = $Version; OK_COMMIT = $Commit; REPO_DIR = (Resolve-Path $RepoDir).Path; RELEASE_BRANCH = $ReleaseBranch
            OK_SITE_COMMIT = $SiteCommit; SITE_DIR = (Resolve-Path $SiteDir).Path; SITE_BRANCH = $SiteBranch; PREV_TAG = $PrevTag
            VALID_UNTIL = $validUntil }
  $tpl = Join-Path $tplDir "release.cmd.template"
} else {
  foreach ($n in "BadVersion", "GoodVersion") { if (-not (Get-Variable $n -ValueOnly)) { throw "-$n is required for a rollback .cmd" } }
  if ($BadVersion -notmatch $semver -or $GoodVersion -notmatch $semver) { throw "versions look like 0.9.0" }
  # can the bad version's app be told to stop a feature? Only with the public key of the switches in it: read from its
  # tag, else from this folder when it is that version; "unknown" makes the .cmd say what it depends on.
  $repo = (Resolve-Path "$PSScriptRoot\..\..").Path; $at = ""; $switches = "unknown"
  & git -C $repo rev-parse --verify --quiet "v$BadVersion^{commit}" 2>$null | Out-Null
  if ($LASTEXITCODE -eq 0) { $at = "v$BadVersion" }
  elseif ("$(& git -C $repo show HEAD:app/SystemBoost.App/SystemBoost.App.csproj 2>$null)" -match ('<Version>' + [regex]::Escape($BadVersion) + '</Version>')) { $at = "HEAD" }
  if ($at) {
    $m = [regex]::Match("$(& git -C $repo show "${at}:app/SystemBoost.App/Services/Update/RemoteSwitches.cs" 2>$null)", 'PublicKeySpki = "([^"]*)"')
    $switches = if ($m.Success -and $m.Groups[1].Value) { "yes" } else { "no" }
  }
  $map = @{ BAD_VERSION = $BadVersion; GOOD_VERSION = $GoodVersion; SWITCHES = $switches }   # no last day: an emergency file
  $tpl = Join-Path $tplDir "rollback.cmd.template"
}

# The values become part of a script the owner runs: only plain characters, each kind its own pattern (\A..\z: a "$" would
# let a line break at the end through). Quotes, $, `, ;, & and line breaks are in none of them.
$allow = @{
  VERSION = $semver; BAD_VERSION = $semver; GOOD_VERSION = $semver; PREV_TAG = '\Av\d+\.\d+\.\d+(-[0-9A-Za-z.]+)?\z'; VALID_UNTIL = '\A\d{8}\z'; SWITCHES = '\A(yes|no|unknown)\z'
  OK_COMMIT = '\A[0-9a-f]{40}\z'; OK_SITE_COMMIT = '\A[0-9a-f]{40}\z'; SERVER_URL = '\Ahttps?://[A-Za-z0-9.:-]+\z'
  REPO_DIR = '\A[A-Za-z]:(\\[\p{L}\p{Nd} _.()-]+)+\z'; SITE_DIR = '\A[A-Za-z]:(\\[\p{L}\p{Nd} _.()-]+)+\z'
  RELEASE_BRANCH = '\A[A-Za-z0-9][A-Za-z0-9._/-]*\z'; SITE_BRANCH = '\A[A-Za-z0-9][A-Za-z0-9._/-]*\z'
}
foreach ($k in $map.Keys) { if (-not $allow[$k] -or [string]$map[$k] -cnotmatch $allow[$k]) { throw "$k has characters that are not allowed in a release .cmd: $($map[$k])" } }
$text = [IO.File]::ReadAllText($tpl, [Text.Encoding]::UTF8)
foreach ($k in $map.Keys) { $text = $text.Replace("{{$k}}", [string]$map[$k]) }
$left = [regex]::Matches($text, '\{\{[A-Z_]+\}\}') | ForEach-Object { $_.Value } | Select-Object -Unique
if ($left) { throw "unfilled: $($left -join ', ')" }
$text = ($text -replace "`r`n", "`n") -replace "`n", "`r`n"
[IO.File]::WriteAllText($Out, $text, (New-Object Text.UTF8Encoding $false))
Write-Host "written: $Out (valid until $validUntil)"
