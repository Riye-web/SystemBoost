// The twelve features protection mode decides on, what kind each one is, and WHY it is treated so. CompatPolicy
// decides by the kind; the pages ('호환성 검사', the frame-generation card) and the site page show the texts below.
//
//   kind                  features                                    in a game with an anti-cheat (protected)
//   TouchesGameWindow     frame generation, upscaling, screen capture, blocked unless the list holds an official
//                         overlay (the FPS corner window)              allowance for that feature that has not run out
//   ObservesGame          FPS measurement (event tracing)              blocked unless officially allowed
//   GameSpecificSettings  per-game settings: IFEO priority for the     blocked unless officially allowed
//                         game's program, NVIDIA driver profile and
//                         driver frame limit for the game, AMD 3D
//                         settings switched for a game
//   PcWideTuning          overclock / undervolt / GPU power limit      blocked while a protected game runs
//   ReadsOs               temperature, CPU, GPU monitoring             allowed
//   SystemSettings        Windows optimisation not tied to a game      allowed
//   AdviceOnly            game settings recommendation                 allowed
// Whatever the kind: an emergency block or an official restriction OF THAT FEATURE in the list blocks it, and an
// official restriction of the game as a whole blocks every kind but the last three.
//
// What the code does, feature by feature (a change that breaks one of these lines has to move the feature):
//   frame generation   captures the game's window (WGC; DXGI desktop duplication when chosen) and shows the result in
//                      its own output window: topmost, click-through, never activated, hidden from Alt+Tab; excluded
//                      from capture only in DXGI mode. The engine raises ITS OWN CPU priority and GPU scheduling class
//                      (D3DKMTSetProcessSchedulingPriorityClass on itself), never the game's.
//   upscaling          the same output window, and while it runs it swaps the Windows system cursors
//                      (SetSystemCursor) and confines the cursor (ClipCursor): system-wide input changes while the game
//                      runs, put back when the engine stops (FrameGenEngine.RestoreCursorsIfNeeded).
//   screen capture     WGC or DXGI capture of the game's window ('실제 게임 측정' uses it without generating frames).
//   overlay            the FPS corner window: topmost, click-through, never activated; it can be excluded from capture
//                      (an option behind a warning). The frame-generation output window is judged with frame generation.
//   FPS measurement    a system-wide ETW session on the DXGI, D3D9 and DxgKrnl providers (native/helper/src/fpslive.cpp)
//                      that records Present events of every process, the game's included. No handle into the game and
//                      nothing loaded into it, but the session observes the game's presents and an anti-cheat can see
//                      a trace session; no game company has said it is fine, so it is not counted as "does not touch
//                      the game": the overlay stops reading and the session is stopped while a protected game runs.
//   per-game settings  Image File Execution Options (PerfOptions CpuPriorityClass) for the game's program, the NVIDIA
//                      driver profile and the driver frame limit for the game, and AMD Anti-Lag / Radeon Chill while a
//                      game runs (global in the driver, so judged for every running game): they change how the game
//                      process starts or runs, so they are game-specific even though no game process is opened.
//   monitoring         Windows performance counters, WMI, the sensors Windows exposes, NVML and D3DKMT/DXGI adapter
//                      queries: values about the PC and the card, never a game's memory or handle.
//   Windows options    power plan, timer, services, registry settings of Windows that do not name a game, memory
//                      purge, and '자원 분배' changes to background programs; everything that looks like a game or an
//                      anti-cheat is left alone (ResourceManagers.LooksLikeGame, CompatDb anti-cheat process names).
//                      gpu.highperf counts here too although it names a game: it writes the entry the Windows
//                      graphics settings page writes for that program, and Windows applies it.
//   settings advice    text computed from the PC's specs; nothing is written to a game's files.
using System;

namespace SystemBoost.App.Services.GameCompat;

public enum FeatureKind { TouchesGameWindow, ObservesGame, GameSpecificSettings, PcWideTuning, ReadsOs, SystemSettings, AdviceOnly }

public static class CompatFeatures
{
    public static FeatureKind KindOf(CompatFeature f) => f switch
    {
        CompatFeature.FrameGeneration or CompatFeature.Upscaling or CompatFeature.ScreenCapture or CompatFeature.Overlay
            => FeatureKind.TouchesGameWindow,
        CompatFeature.FpsMeasurement => FeatureKind.ObservesGame,
        CompatFeature.PerGameSettings => FeatureKind.GameSpecificSettings,
        CompatFeature.Overclock => FeatureKind.PcWideTuning,
        CompatFeature.WindowsOptimization => FeatureKind.SystemSettings,
        CompatFeature.SettingsRecommendation => FeatureKind.AdviceOnly,
        _ => FeatureKind.ReadsOs,
    };

    /// Blocked in a protected game unless officially allowed (or, overclock, while one runs).
    public static bool Risky(CompatFeature f) =>
        KindOf(f) is FeatureKind.TouchesGameWindow or FeatureKind.ObservesGame or FeatureKind.GameSpecificSettings or FeatureKind.PcWideTuning;

    /// How the feature works, for the pages (해요체).
    public static string How(CompatFeature f) => f switch
    {
        CompatFeature.FrameGeneration => "게임 창을 화면 캡처로 받아 중간 프레임을 만들고, 게임 위에 클릭이 통과하는 SystemBoost 창(항상 위, Alt+Tab에 안 보임)을 띄워 보여 줘요. 엔진은 자기 CPU·GPU 우선순위만 올려요.",
        CompatFeature.Upscaling => "게임 창을 화면 캡처로 받아 늘린 화면을 게임 위의 SystemBoost 창에 보여 주고, 켜져 있는 동안 Windows 마우스 커서를 바꾸고 커서를 게임 화면 안에 묶어 둬요(끄면 원래대로 돌려요).",
        CompatFeature.ScreenCapture => "Windows 화면 캡처(WGC 또는 DXGI)로 게임 창의 그림을 받아요. '실제 게임 측정'이 이 방법을 써요.",
        CompatFeature.Overlay => "게임 화면 구석에 클릭이 통과하는 작은 FPS 창을 항상 위에 띄워요. 방송·캡처에서 숨기는 옵션도 있어요.",
        CompatFeature.FpsMeasurement => "Windows 이벤트 추적(ETW)으로 모든 프로그램의 화면 표시(Present) 기록을 받아 게임의 FPS를 세요. 게임을 열지는 않지만 게임의 동작을 관찰해요.",
        CompatFeature.TemperatureMonitoring => "Windows가 알려 주는 센서 값만 읽어요.",
        CompatFeature.CpuMonitoring => "Windows 성능 카운터에서 CPU 사용률과 클럭만 읽어요.",
        CompatFeature.GpuMonitoring => "그래픽 드라이버(NVML, Windows 그래픽 API)가 알려 주는 카드의 값만 읽어요.",
        CompatFeature.WindowsOptimization => "Windows 설정(전원, 알림, 메모리 정리 등)과 배경 프로그램만 바꾸고, 게임과 안티치트 프로그램은 건드리지 않아요. '고성능 GPU로 지정'은 Windows 설정 앱의 그래픽 항목과 같은 값을 게임 경로에 적어요.",
        CompatFeature.PerGameSettings => "게임 실행 파일에 붙는 Windows 우선순위(IFEO), NVIDIA 드라이버 프로필과 드라이버 프레임 제한, 게임 중 AMD 3D 설정(Anti-Lag·Radeon Chill)을 바꿔요. 게임이 시작하고 도는 방식이 바뀌어요.",
        CompatFeature.SettingsRecommendation => "PC 사양으로 추천 설정을 글로 보여 줄 뿐, 게임 파일은 바꾸지 않아요.",
        _ => "그래픽카드의 전력 제한, 클럭, 전압 값을 바꿔요.",
    };

    /// Why the feature is allowed or blocked in a game with an anti-cheat, as the pages show it.
    public static string Why(CompatFeature f) => KindOf(f) switch
    {
        FeatureKind.TouchesGameWindow =>
            "게임 창을 캡처하거나 게임 위에 창을 띄우는 기능이라, 게임사가 공식적으로 허용한다고 밝히지 않은 안티치트 게임에서는 막아 둬요.",
        FeatureKind.ObservesGame =>
            "게임을 열지는 않지만 게임의 화면 표시 기록을 관찰하는 기능이라, 공식 허용이 확인되지 않은 안티치트 게임에서는 막아 둬요.",
        FeatureKind.GameSpecificSettings =>
            "게임 실행 파일에 붙는 설정이라 게임이 도는 방식이 바뀌어요. 공식 허용이 확인되지 않은 안티치트 게임에는 적용하지 않아요.",
        FeatureKind.PcWideTuning =>
            "안티치트가 지키는 게임이 실행 중인 동안에는 그래픽카드 값을 바꾸지 않아요. 게임을 끈 뒤에 바꿀 수 있어요.",
        FeatureKind.ReadsOs =>
            "게임의 메모리를 읽지도, 게임 안에 무엇을 넣지도, 게임 위에 그리지도 않고 Windows와 드라이버가 주는 PC의 값만 읽어서 켜 둬요.",
        FeatureKind.SystemSettings =>
            "Windows 설정만 바꾸고 게임과 안티치트 프로그램은 바꾸지 않아서 켜 둬요.",
        _ => "게임이나 PC를 바꾸지 않고 글로 된 추천만 보여 줘서 켜 둬요.",
    };
}
