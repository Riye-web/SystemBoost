# After a release run: is the GitHub release complete, so installed apps can update from it? Read-only (gh release view).
#   powershell -ExecutionPolicy Bypass -File build\windows\check_release.ps1 -Version 0.9.0 [-Repo Riye-web/SystemBoost]
# Checks: published (not a draft); stable versions are not prereleases and beta/dev versions are; the Velopack feed of
# the version's channel (releases.win.json, releases.win-beta.json, releases.win-dev.json), the full package, the
# installer, SHA256SUMS.txt and the signed list of the files (tools\signing\sign_release.mjs) are attached, and the feed
# lists this version. Exit 1 when anything is missing.
param([Parameter(Mandatory = $true)][string]$Version, [string]$Repo = "Riye-web/SystemBoost")
$ErrorActionPreference = "Continue"   # gh writes to stderr; its exit code decides
$tag = "v$Version"
$channel = if ($Version -match '-(beta|rc)\b') { "win-beta" } elseif ($Version -match '-dev\b') { "win-dev" } else { "win" }
$json = gh release view $tag --repo $Repo --json isDraft,isPrerelease,assets,url 2>$null
if ($LASTEXITCODE -ne 0 -or -not $json) { Write-Host "release ${tag}: not found"; exit 1 }
$r = $json | ConvertFrom-Json
$names = @($r.assets | ForEach-Object { $_.name })
$problems = @()
if ($r.isDraft) { $problems += "it is a draft" }
if ($channel -eq "win" -and $r.isPrerelease) { $problems += "a stable version marked as prerelease (stable apps would not see it)" }
if ($channel -ne "win" -and -not $r.isPrerelease) { $problems += "a $channel version not marked as prerelease (it would be the latest download)" }
foreach ($need in @("releases.$channel.json", "SystemBoost-$Version-full.nupkg", "SystemBoost-Windows-Setup.exe", "SHA256SUMS.txt", "SystemBoost-$Version-update.json")) {
  if ($names -notcontains $need) { $problems += "missing $need" }
}
if (-not $problems) {
  $feedUrl = ($r.assets | Where-Object { $_.name -eq "releases.$channel.json" } | Select-Object -First 1).url
  try {
    $feed = Invoke-RestMethod -Uri $feedUrl -UseBasicParsing -TimeoutSec 60
    if (-not ($feed.Assets | Where-Object { $_.Version -eq $Version -and $_.Type -eq "Full" })) { $problems += "releases.$channel.json does not list $Version" }
  } catch { $problems += "releases.$channel.json could not be read: $($_.Exception.Message)" }
}
if ($problems) { Write-Host ("release ${tag}: " + ($problems -join "; ")); exit 1 }
Write-Host "release ${tag}: ok ($channel, $($names.Count) files, $($r.url))"
exit 0
