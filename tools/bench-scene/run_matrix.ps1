# SystemBoost 측정 매트릭스: 게임 없이, 앱 화면 없이, 테스트 장면으로 한 번에 재요.
#   해상도 1080p/1440p/4K x 30/45/60fps 마다 기준(생성 없이, --mode off) 1번 + 프레임 생성 x2/x3/x4 를 3번 반복하고
#   원본 fps, 화면 fps, 1%/0.1% low, 프레임 간격, 엔진 GPU 시간, GPU/CPU 사용률, RAM, VRAM, GPU 온도·전력(NVIDIA)을
#   결과 폴더 하나에 JSON / CSV / HTML 로 남겨요.
#
# 실행 (실제 화면에서, 관리자 권한 필요 없음, 인터넷 필요 없음):
#   powershell -ExecutionPolicy Bypass -File tools\bench-scene\run_matrix.ps1            전부 (약 48분, 화면보다 큰 해상도는 건너뜀)
#   powershell -ExecutionPolicy Bypass -File tools\bench-scene\run_matrix.ps1 -DryRun    계획과 예상 시간만 보여 주고 아무것도 실행 안 함
#   ... -Res 1080p -Fps 60 -Reps 1 -Seconds 10                                           빠른 확인 (약 2분)
#
# 이 스크립트가 켜는 것: 테스트 장면(sb_bench_scene.exe)과 측정 엔진(sb_framegen.exe)뿐이에요. 둘 다 측정 프로그램
# (sb_bench_runner)이 자기 프로세스로 관리하고, 끝나거나 Ctrl+C 를 누르거나 창을 닫으면 둘 다 꺼져요(작업 개체).
# 이름으로 프로세스를 찾아 끄지 않아요. 게임이나 다른 프로그램은 건드리지 않아요.
# 캡처는 실제로 보이는 화면에서만 돼요: 화면이 잠겨 있거나 숨은 데스크톱이면 아무것도 켜지 않고 이유를 말하고 끝나요.
# 재는 동안 마우스·키보드를 쓰지 말고, 다른 프로그램(특히 SystemBoost 앱의 프레임 생성)을 꺼 두세요.
param(
    [switch]$DryRun,
    [int]$Seconds = 20,
    [int]$Reps = 3,
    [string]$Res = "1080p,1440p,4k",
    [string]$Fps = "30,45,60",
    [string]$Modes = "off,x2,x3,x4",
    [ValidateSet("light", "medium", "heavy")][string]$Load = "medium",
    [ValidateSet("wgc", "dxgi")][string]$Capture = "wgc",
    [switch]$AllowOversize,
    [string]$Out = "",
    [switch]$Rebuild
)
$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
$root = (Resolve-Path "$PSScriptRoot\..\..").Path

function Find-CMake {
    $c = Get-Command cmake -ErrorAction SilentlyContinue
    if ($c) { return $c.Source }
    $candidates = @("C:\Program\Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe", "$env:ProgramFiles\CMake\bin\cmake.exe")
    $candidates += @(Get-ChildItem "$env:ProgramFiles\Microsoft Visual Studio\2022\*\Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe" -ErrorAction SilentlyContinue | ForEach-Object FullName)
    foreach ($p in $candidates) { if ($p -and (Test-Path $p)) { return $p } }
    return $null
}

function Build-Native([string]$name, [string]$src, [string]$build, [string]$exe) {
    if ((Test-Path $exe) -and -not $Rebuild) { Write-Host "  $name 있음: $exe"; return }
    if ($DryRun) { Write-Host "  $name 없음 (실제로 실행하면 먼저 빌드해요): $exe"; return }
    $cmake = Find-CMake
    if (-not $cmake) { throw "CMake를 찾지 못했어요. Visual Studio 2022(C++)를 설치하거나 cmake를 PATH에 넣어 주세요." }
    Write-Host "  $name 빌드 중…"
    & $cmake -S $src -B $build -A x64 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "$name 구성 실패" }
    & $cmake --build $build --config Release | Out-Null
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $exe)) { throw "$name 빌드 실패" }
}

Write-Host "SystemBoost 측정 매트릭스 준비"
$engine = Join-Path $root "native\sbfe2\build\Release\sb_framegen.exe"
$scene = Join-Path $root "tools\bench-scene\build\Release\sb_bench_scene.exe"
Build-Native "측정 엔진" (Join-Path $root "native\sbfe2") (Join-Path $root "native\sbfe2\build") $engine
Build-Native "테스트 장면" (Join-Path $root "tools\bench-scene") (Join-Path $root "tools\bench-scene\build") $scene

$proj = Join-Path $root "tools\bench-scene\runner\SystemBoost.BenchRunner.csproj"
Write-Host "  측정 프로그램 빌드 중…"
Push-Location $root   # dotnet은 지금 폴더에서 위로 올라가며 global.json(SDK 버전)을 찾아요
& dotnet build $proj -c Release --nologo -v quiet | Out-Null
$built = $LASTEXITCODE
Pop-Location
if ($built -ne 0) { throw "측정 프로그램 빌드 실패 (global.json에 적힌 .NET 10 SDK가 필요해요)" }
$runner = Join-Path $root "tools\bench-scene\runner\bin\Release\net10.0-windows\sb_bench_runner.exe"

if (-not $Out) { $Out = Join-Path $env:USERPROFILE ("SystemBoost-bench\matrix-" + (Get-Date -Format "yyyyMMdd-HHmmss")) }
$argList = @("--scene", $scene, "--engine", $engine, "--out", $Out, "--res", $Res, "--fps", $Fps, "--modes", $Modes,
             "--seconds", "$Seconds", "--reps", "$Reps", "--load", $Load, "--capture", $Capture)
if ($AllowOversize) { $argList += "--allow-oversize" }
if ($DryRun) { $argList += "--dry-run" }

& $runner @argList
$code = $LASTEXITCODE
switch ($code) {
    0 { if (-not $DryRun) { Write-Host "다 됐어요. 보고서: $(Join-Path $Out 'results.html')" } }
    2 { Write-Host "옵션이 잘못됐어요." }
    3 { Write-Host "준비가 안 돼서 아무것도 재지 않았어요. 위의 '확인 필요'를 봐 주세요." }
    5 { Write-Host "한 번도 재지 못했어요. 위의 실패 이유를 봐 주세요." }
    6 { Write-Host "중간에 멈췄어요. 그때까지 잰 결과는 $Out 에 있어요." }
}
exit $code
