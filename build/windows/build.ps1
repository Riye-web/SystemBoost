# SystemBoost Windows build: native engine + app -> Velopack installer, portable zip, update packages.
# Requirements: VS 2022 (C++), CMake, vpk (dotnet tool install -g vpk --version 0.0.1298 --allow-roll-forward), and the
# .NET 10 SDK of the exact version in global.json: installed, or the official zip unpacked to a folder named dotnet10
# beside the repository folder (global.json "paths"), where this script finds it also when PATH has an older dotnet.exe.
# Usage: powershell -ExecutionPolicy Bypass -File build\windows\build.ps1 [-Version 0.6.0] [-Adlx] [-Channel win]
#   -Channel  Velopack channel: win (stable, the default and what every 0.8.x app reads), win-beta, win-dev.
#             It must match the version (0.9.1-beta.N -> win-beta, 0.9.1-dev.N -> win-dev, 0.9.1 -> win).
#   -Adlx  AMD Radeon driver features: sb_helper with AMD's ADLX SDK (SB_ADLX=ON) and the app texts that say so.
#          Off by default: ADLX is under AMD's own licence (native\helper\third_party\adlx\README.md), which the
#          owner has to accept first, together with the EULA terms it asks for.
param([string]$Version = "0.6.0", [switch]$Adlx, [ValidateSet("win", "win-beta", "win-dev")][string]$Channel = "win")
$ErrorActionPreference = "Stop"
# A version and channel that disagree would put a beta into the stable feed (or the reverse): refuse.
$pre = if ($Version -match '-(beta|rc|dev)\b') { $Matches[1] } else { "" }
$want = switch ($pre) { "" { "win" } "dev" { "win-dev" } default { "win-beta" } }
if ($want -ne $Channel) { throw "Version $Version belongs to channel $want, not $Channel" }
$root = Resolve-Path "$PSScriptRoot\..\.."
$out = "$root\dist\windows"
$sdkDir = Join-Path (Split-Path $root) "dotnet10"
if (Test-Path "$sdkDir\dotnet.exe") { $env:PATH = "$sdkDir;$env:PATH" }
$adlxCmake = if ($Adlx) { "ON" } else { "OFF" }    # sb_helper (native\helper\CMakeLists.txt SB_ADLX)
$adlxApp = if ($Adlx) { "true" } else { "false" }  # the app (Services\Gpu\AmdBuild.cs)
# A build signed with a code-signing certificate also refuses updates whose programs are not signed by the same
# publisher (app Services\Update\Authenticode.cs). Unsigned builds leave that check off and keep updating as before.
$signed = if ($env:SIGN_CERT_THUMBPRINT) { "true" } else { "false" }
Remove-Item -Recurse -Force $out -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $out | Out-Null

# 1) native frame generation engine (D3D11, native\sbfe2: sb_framegen.exe + shaders\*.cso); the admin helper is built
#    with step 2. native\framegen (the engine up to 0.8.x) is no longer built or shipped.
$engineBuild = "$root\native\sbfe2\build"
cmake -S "$root\native\sbfe2" -B $engineBuild -A x64
if ($LASTEXITCODE -ne 0) { throw "engine configure failed" }
cmake --build $engineBuild --config Release --target sb_framegen
if ($LASTEXITCODE -ne 0) { throw "engine build failed" }

# 2) app: self-contained single exe (no .NET install needed)
$pub = "$out\SystemBoost"
Push-Location $root   # dotnet looks for global.json from the current folder up
dotnet publish "$root\app\SystemBoost.App\SystemBoost.App.csproj" -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:Version=$Version "-p:SbAdlx=$adlxApp" "-p:SbSigned=$signed" -o $pub
$code = $LASTEXITCODE
Pop-Location
if ($code -ne 0) { throw "dotnet publish failed" }
# The app starts native\framegen\sb_framegen.exe (Services\FrameGenEngine.cs); the engine reads shaders\ beside itself.
New-Item -ItemType Directory -Force "$pub\native\framegen\shaders" | Out-Null
Copy-Item "$engineBuild\Release\sb_framegen.exe" "$pub\native\framegen\"
Copy-Item "$engineBuild\Release\shaders\*.cso" "$pub\native\framegen\shaders\"
# the test scene for the real-game measurement page (its test scene button): one exe, no admin rights, no network
cmake -S "$root\tools\bench-scene" -B "$root\tools\bench-scene\build" -A x64
cmake --build "$root\tools\bench-scene\build" --config Release
New-Item -ItemType Directory -Force "$pub\tools" | Out-Null
Copy-Item "$root\tools\bench-scene\build\Release\sb_bench_scene.exe" "$pub\tools\"
cmake -S "$root\native\helper" -B "$root\native\helper\build" -A x64 "-DSB_ADLX=$adlxCmake"   # explicit: the CMake cache keeps an earlier choice
cmake --build "$root\native\helper\build" --config Release
Copy-Item "$root\native\helper\build\Release\sb_helper.exe" $pub

# 3) code signing (optional: set SIGN_CERT_THUMBPRINT) is done by vpk pack below (--signParams),
#    which signs the app files, the installer and the updater.

# 4) Velopack: installer (SystemBoost-win-Setup.exe), portable zip and update packages in one go.
#    Installed and portable copies both update themselves from GitHub Releases (Services/Updater.cs).
#    Deltas: if the previous release is already in $rel (CI runs `vpk download github` first), only
#    the changed parts are packed for updating users.
$rel = "$out\Releases"
New-Item -ItemType Directory -Force $rel | Out-Null
# The previous release of the same channel; beta and dev releases are GitHub prereleases (--pre). Stable runs exactly
# as before 0.9.0. A first beta or dev release has nothing to download: full package only, no deltas.
if ($env:VPK_REPO_URL) {
  if ($Channel -eq "win") { vpk download github --repoUrl $env:VPK_REPO_URL --token $env:VPK_TOKEN -o $rel --channel win }
  else {
    vpk download github --repoUrl $env:VPK_REPO_URL --token $env:VPK_TOKEN -o $rel --channel $Channel --pre
    if ($LASTEXITCODE -ne 0) { Write-Host "no earlier $Channel release to make deltas from: full package only"; $global:LASTEXITCODE = 0 }
  }
}
# --packAuthors: the installer's company, copyright line and the Publisher in Windows' app list (vpk's default is the
#   package id). Riye, the seller, as in the app's own file properties.
$notes = "$root\RELEASE_NOTES.md"
$vpkArgs = @("pack", "-u", "SystemBoost", "-v", $Version, "-p", $pub, "--mainExe", "SystemBoost.exe",
             "--packTitle", "SystemBoost", "--packAuthors", "Riye", "--icon", "$root\assets\brand\SystemBoost.ico", "--channel", $Channel, "-o", $rel)
if (Test-Path $notes) { $vpkArgs += @("--releaseNotes", $notes) }
if ($env:SIGN_CERT_THUMBPRINT) { $vpkArgs += @("--signParams", "/sha1 $env:SIGN_CERT_THUMBPRINT /fd sha256 /tr http://timestamp.digicert.com /td sha256") }
vpk @vpkArgs
if ($LASTEXITCODE -ne 0) { throw "vpk pack failed" }

# 5) the same installer / portable zip under fixed names for the download page (releases/latest/download/...)
$dl = "$out\download"
New-Item -ItemType Directory -Force $dl | Out-Null
Copy-Item (Get-ChildItem $rel -Filter "*-Setup.exe" | Select-Object -First 1).FullName "$dl\SystemBoost-Windows-Setup.exe"
Copy-Item (Get-ChildItem $rel -Filter "*-Portable.zip" | Select-Object -First 1).FullName "$dl\SystemBoost-Windows-Portable.zip"
Get-ChildItem $rel, $dl -File | Format-Table Name, Length
