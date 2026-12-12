# The licence agreement's release gate. Run by a release .cmd before tagging (CI runs the same check on every tag).
#   powershell -ExecutionPolicy Bypass -File build\windows\check_terms_gate.ps1            check only
#   powershell -ExecutionPolicy Bypass -File build\windows\check_terms_gate.ps1 -Stamp     release day: stamp, rebuild, check
#   powershell -ExecutionPolicy Bypass -File build\windows\check_terms_gate.ps1 -Notice app,server-terms,site,release-notes
#
# Check (exit 1 = do not release): the notice date in app\SystemBoost.App\Assets\terms.json is not after today (KST),
# the effective date is at least 30 days (Article 13) + 7 after it, eula.txt and the kept earlier texts have the hashes
# terms.json gives, and Eula.cs, purchase_note.js, terms_page.js and terms.json name the same version. A release that
# does not touch the agreement passes as it is: nothing to stamp, nothing to change.
#
# -Stamp: when terms.json has a version marked "pending" (the agreement text changed on the branch), its notice date
# becomes today (KST), its effective date today + 37 days; the effective-date header line of eula.txt, the text hash, Eula.cs and
# purchase_note.js follow, and src\terms_page.js (/terms) is rebuilt. Commit those files before tagging. The site is
# rebuilt from the same files (gh-pages: python -X utf8 -I src/build.py <repo>\app\SystemBoost.App\Assets\eula.txt).
# Stamping again on a later day is allowed until a notice is logged; after that the dates never move.
#
# -Notice: after a channel really went live (app release published, server /terms deployed, site pushed, release
# notes up), log it in terms.json with today's date and the text hash, then commit terms.json. Channels: app,
# server-terms, site, release-notes, help, mail, discord.
param([switch]$Stamp, [string[]]$Notice = @())
$ErrorActionPreference = "Stop"
$root = Resolve-Path "$PSScriptRoot\..\.."
$tool = Join-Path $root "server\license-worker\terms_meta.mjs"
if (-not (Get-Command node -ErrorAction SilentlyContinue)) { Write-Host "terms gate: node is not installed"; exit 1 }

if ($Stamp) {
    & node $tool stamp
    if ($LASTEXITCODE -ne 0) { exit 1 }
}
foreach ($channel in ($Notice -split ',' | ForEach-Object { $_.Trim() } | Where-Object { $_ })) {   # -File passes "a,b" as one string
    & node $tool notice $channel
    if ($LASTEXITCODE -ne 0) { exit 1 }
}
if ($Stamp -or $Notice) {
    # the dashboard's copy of the versions and notices (src\terms_admin.js) comes from terms.json too
    & node (Join-Path $root "server\license-worker\build_admin.mjs")
    if ($LASTEXITCODE -ne 0) { exit 1 }
}
& node $tool check
if ($LASTEXITCODE -ne 0) { exit 1 }
& node (Join-Path $root "server\license-worker\test_terms_meta.mjs")
if ($LASTEXITCODE -ne 0) { Write-Host "terms gate: test_terms_meta.mjs failed"; exit 1 }
exit 0
