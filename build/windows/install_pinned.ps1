# Installs npm packages exactly as their package-lock.json says: one version, checked against its hash, and no install
# scripts of any package run. Used by prerelease_check.ps1 and the release .cmd.
#   -What tests     server\license-worker     PGlite, for the server tests
#   -What wrangler  build\windows\wrangler    Wrangler, only on a PC where none is installed
# Exit 1: not installed. To move to another version: change package.json, `npm install --package-lock-only
# --ignore-scripts` in that folder, read the diff, commit both files (test_pins.mjs checks them).
param([Parameter(Mandatory = $true)][ValidateSet("tests", "wrangler")][string]$What)
$root = (Resolve-Path "$PSScriptRoot\..\..").Path
$dir = if ($What -eq "tests") { "$root\server\license-worker" } else { "$root\build\windows\wrangler" }
$name = if ($What -eq "tests") { "@electric-sql/pglite" } else { "wrangler" }
$want = (Get-Content "$dir\package.json" -Raw -Encoding UTF8 | ConvertFrom-Json)
$want = if ($What -eq "tests") { $want.devDependencies.$name } else { $want.dependencies.$name }
# npm writes what it installed to node_modules\.package-lock.json; the same hash as in our lock file is the same package
function Get-Hash([string]$file) {
  if (-not (Test-Path $file)) { return "" }
  $m = [regex]::Match((Get-Content $file -Raw -Encoding UTF8), '"node_modules/' + [regex]::Escape($name) + '":\s*\{[^}]*?"integrity":\s*"([^"]+)"')
  return $m.Groups[1].Value
}
$lock = Get-Hash "$dir\package-lock.json"
if (-not $lock) { Write-Host "package-lock.json in $dir has no hash for $name"; exit 1 }
if ((Get-Hash "$dir\node_modules\.package-lock.json") -eq $lock) { Write-Host "$name $want is installed"; exit 0 }
Push-Location $dir
try { & npm.cmd ci --ignore-scripts --no-audit --no-fund | Out-Host; $code = $LASTEXITCODE } catch { Write-Host $_.Exception.Message; $code = 1 } finally { Pop-Location }
if ($code -ne 0) { Write-Host "npm could not install $name in $dir"; exit 1 }
Write-Host "$name $want installed"
exit 0
