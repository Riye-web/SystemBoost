// The frame generation engine reports in English words (native/sbfe2/src/live). These are the ones the user
// meets while a game runs: what happened, what is on screen now, what to do. Used by the 프레임 생성 page and by
// 실제 게임 측정. Pure.
using System;

namespace SystemBoost.App.Services.Measure;

public static class EngineWords
{
    /// Null: not one of these, the caller's own wording stands.
    public static string? Korean(string msg) =>
        msg == "capture_lost" ? "게임 화면을 더는 받지 못해서 덮은 창을 숨기고 커서를 원래대로 돌렸어요. 지금 보이는 것은 게임 화면 그대로예요. 화면이 다시 들어오면 이어져요. 계속 이러면 중지한 뒤 게임 창을 다시 골라 시작하세요"
        : msg.StartsWith("device_lost", StringComparison.Ordinal) ? "그래픽 장치가 다시 시작돼서 프레임 생성을 껐어요. 게임 화면은 그대로이고 커서도 원래대로 돌렸어요. 그래픽 드라이버 업데이트가 끝났다면 다시 시작하세요. 되풀이되면 품질을 낮추고 오버클럭을 꺼 보세요"
        : null;

    /// The message stands only until the game's frames come again.
    public static bool Passing(string msg) => msg == "capture_lost";
}
