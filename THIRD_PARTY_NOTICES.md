# SystemBoost 오픈소스 고지 요약 / Third-party notices summary

이 문서는 `THIRD_PARTY_NOTICES.txt`를 읽기 쉽게 줄인 것입니다. 라이선스 전문과 저작권 표시는 `THIRD_PARTY_NOTICES.txt`에
있고, 앱과 함께 설치되는 것도 그 파일입니다. 둘이 다르면 `.txt`가 맞습니다. 구성 요소의 기계용 목록은 `SBOM.json`
(CycloneDX 1.5, `node tools/sbom/make_sbom.mjs`로 만듦)입니다.

This is a short summary of `THIRD_PARTY_NOTICES.txt`, which holds the full licence texts and ships with the app. If the
two differ, the `.txt` is right. The machine-readable list is `SBOM.json` (CycloneDX 1.5, made by `tools/sbom/make_sbom.mjs`).

SystemBoost 자체 부분(코드, 셰이더, 로고): 만든 사람과 만든 방법은 `LICENSE`를 보세요.

## 1. Windows 설치 파일과 포터블 파일에 들어 있는 구성 요소

`#`는 `THIRD_PARTY_NOTICES.txt`의 절 번호입니다.

| # | 구성 요소 | 버전 | 라이선스 (SPDX) | 들어 있는 곳 | 출처 |
|---|---|---|---|---|---|
| 1 | Avalonia (Avalonia, .Desktop, .Themes.Fluent, .Skia, .Win32, .Remote.Protocol, .X11, .FreeDesktop, .Native), 안에 든 WPF·SharpDX·Silverlight Toolkit(MS-PL)·wayland-protocols 등의 코드와 Roboto Light 글꼴(Apache-2.0) | 11.2.3 | MIT (일부 MS-PL, Apache-2.0 등, `.txt` 1절) | SystemBoost.exe | https://github.com/AvaloniaUI/Avalonia |
| 2 | ANGLE (Avalonia.Angle.Windows.Natives), xxHash 포함 | 2.1.22045.20230930 | BSD-3-Clause, xxHash BSD-2-Clause | av_libglesv2.dll | https://chromium.googlesource.com/angle/angle |
| 3 | SkiaSharp, HarfBuzzSharp | 2.88.9, 7.3.0.3 | MIT | SystemBoost.exe, libSkiaSharp.dll, libHarfBuzzSharp.dll | https://github.com/mono/SkiaSharp |
| 4 | SkiaSharp·HarfBuzzSharp 네이티브 라이브러리 안의 구성 요소 (skia, HarfBuzz, ANGLE, etc1, gif, libpng, DNG SDK, expat, FreeType, ICU, imgui, jsoncpp, libjpeg-turbo, libwebp, libmicrohttpd, piex, sdl, sfntly, SPIR-V, zlib: 패키지 고지 파일에 있는 목록 그대로) | 패키지에 든 판 | BSD-3-Clause, MIT, IJG, libpng, Zlib, FTL, ICU 등 (`.txt` 4절). libmicrohttpd는 LGPL-2.1/eCos로 적혀 있음 (아래 카피레프트) | libSkiaSharp.dll, libHarfBuzzSharp.dll | 패키지의 THIRD-PARTY-NOTICES |
| 5 | MicroCom.Runtime | 0.11.0 | MIT | SystemBoost.exe | https://github.com/kekekeks/MicroCom |
| 6 | Tmds.DBus.Protocol | 0.21.3 | MIT | SystemBoost.exe | https://github.com/tmds/Tmds.DBus |
| 7 | Velopack (.NET 라이브러리), NCode Group(Apache-2.0)·RT.Util(MIT)·Reactive Extensions·vbAccelerator 코드 포함 | 0.0.1298 | MIT (일부 Apache-2.0) | SystemBoost.exe | https://github.com/velopack/velopack |
| 8 | NVAPI (헤더와 nvapi64.lib) | 커밋 70d337d | MIT | sb_helper.exe | https://github.com/NVIDIA/nvapi |
| 9 | .NET 10 런타임과 System 패키지 (ConfigurationManager, EventLog, PerformanceCounter, ProtectedData, ServiceController) | 10.0.16 / 8.0.0~8.0.1 | MIT | SystemBoost.exe와 런타임 파일 | https://github.com/dotnet/runtime |
| 10 | .NET 런타임 안의 제3자 구성 요소 (zlib-ng, Brotli, MsQuic, mimalloc, xxHash, Dragon4, Grisu3, musl, ICU 등 50여 개) | 10.0.16 | 각자 (`.txt` 10절) | 런타임 파일 | 런타임 팩의 THIRD-PARTY-NOTICES |
| 11 | NuGet.Versioning | 6.14.0 | Apache-2.0 | SystemBoost.exe | https://github.com/NuGet/NuGet.Client |
| 12 | Velopack 설치·업데이트 프로그램(Setup.exe, Update.exe, stub) 안의 Rust 크레이트 172개, WebView2 로더 | 0.0.1298 (ed8600e) | MIT로 사용 (원 라이선스는 MIT OR Apache-2.0 등, 목록은 12.1), 일부 MPL-2.0으로 취급 (12.13 e), WebView2 로더 BSD-3-Clause | Setup.exe, Update.exe | https://github.com/velopack/velopack (사본 https://github.com/DOKU-web/velopack) |
| 13 | Microsoft C/C++ 런타임 (MSVC STL, VCRuntime, UCRT), 정적 링크 | Visual Studio 2022 | STL: Apache-2.0 WITH LLVM-exception, 나머지: Visual Studio 사용 조건 | sb_framegen.exe, sb_helper.exe, Velopack 프로그램 | https://github.com/microsoft/STL |
| 14 | C++/WinRT 헤더 (Windows SDK) | SDK 10.0.19041 이상 | MIT | sb_framegen.exe | https://github.com/microsoft/cppwinrt |
| 15 | QR Code generator library (Project Nayuki), C#으로 옮겨 고친 코드 | Java판 기준 | MIT | SystemBoost.exe (`app/SystemBoost.App/Services/QrCode.cs`) | https://www.nayuki.io/page/qr-code-generator-library |

### 조건부 구성 요소

| 구성 요소 | 버전 | 라이선스 | 언제 들어가나 |
|---|---|---|---|
| AMD ADLX SDK 헤더 | v2.0 (1ca2dd4) | AMD ADLX SDK License Agreement (오픈소스 아님) | `build.ps1 -Adlx`(SB_ADLX=ON)로 만든 판의 sb_helper.exe만. 0.8.20부터 출시판은 꺼져 있음. 고지는 `.txt` 머리말과 사용권 계약 제12조의2 |

### 카피레프트

설치 파일에 GPL, LGPL, AGPL로 들어온 구성 요소는 찾지 못했습니다. MPL-2.0은 Velopack의 `shortcuts.rs` 일부(위 12절,
`.txt` 12.13 e)로, 그 소스 코드 형태가 어디 있는지 `.txt`에 적혀 있습니다. MS-PL은 Avalonia 안의 Silverlight Toolkit
코드입니다(1절). 둘 다 `.txt`에 전문 또는 위치가 있습니다.

SkiaSharp 패키지의 고지 목록(4절)에는 libmicrohttpd(LGPL-2.1, HTTPS 없이 쓰면 eCos 라이선스 선택 가능)가 들어 있습니다.
Skia에서는 디버깅 도구(skiaserve)가 쓰는 라이브러리이고, libSkiaSharp.dll 2.88.9 win-x64에서 `microhttpd`, `MHD_`
문자열은 찾지 못했습니다. 문자열 검색은 증명이 아니라서 들어 있지 않다고 확정하지는 않았습니다. 고지는 그대로 둡니다.

## 2. 설치 파일에 들어가지 않는 것 (빌드, 시험, 서버)

사용자에게 배포되지 않아서 `.txt`에는 없습니다. 목록은 `SBOM.json`의 `scope: excluded` 항목에도 있습니다.

| 구성 요소 | 버전 | 라이선스 | 쓰는 곳 |
|---|---|---|---|
| Avalonia.BuildServices | 0.0.29 | 패키지에 라이선스 표시 없음 | 빌드할 때 도는 MSBuild 작업(빌드 통계). 앱에 들어가지 않음 |
| SkiaSharp·HarfBuzzSharp NativeAssets.Linux/macOS/WebAssembly | 2.88.9, 7.3.0.3 | MIT | 복원은 되지만 Windows 빌드에는 들어가지 않음 |
| SecLists의 흔한 비밀번호 목록 일부 | 커밋 6b19c2f | MIT (목록 자체는 퍼블릭 도메인으로 공개) | 서버 `server/license-worker/src/common_passwords.js`, 파일 머리에 고지 |
| vpk | 0.0.1298 | MIT | 설치 파일 만들기 |
| fxc (Windows SDK) | SDK 10 | Windows SDK 사용 조건 | 셰이더 컴파일 |
| GitHub Actions: checkout, setup-dotnet, upload-artifact, download-artifact | v4 | MIT | CI |
| Vulkan SDK (glslangValidator, spirv-cross) | 1.4.363.0 | LunarG SDK 조건, glslang BSD-3-Clause 등, SPIRV-Cross Apache-2.0 | CI에서 macOS 셰이더 확인 (macOS판은 출시 안 함) |
| wrangler | 4.158.0 | MIT OR Apache-2.0 | 서버 배포 |
| @electric-sql/pglite | 0.6.3 | Apache-2.0 OR PostgreSQL | 서버 계정 시험 |
| numpy, scipy | 고정 안 됨 | BSD-3-Clause | 0.8.x 엔진(`native/framegen`)의 참조 구현과 측정 스크립트, CI 시험 |
| cryptography (Python) | 고정 안 됨 | Apache-2.0 OR BSD-3-Clause | 판매자 키 도구 `tools/license_tool.py` |
| python-qrcode | 8.2 | BSD-3-Clause | QR 시험의 기준 해시를 만들 때만. 코드는 저장소에 없음 |

## 3. 상표

`.txt` 머리말의 상표 문단(NVIDIA, DLSS, AMD, Radeon, Intel, Windows 등)을 보세요.
