// What the app says when the server answers that this PC's key was stopped (License.RenewIfNeededAsync). A seller stops a
// key for many reasons (a refund, a gift that ended, a replacement), and the server does not tell the app which, so the
// words name none and blame nobody. No Avalonia here: SystemBoost.Account.Tests compiles this file as it is.
namespace SystemBoost.App.Services;

public static class KeyStopped
{
    public static string Message(bool subscription) =>
        "판매자가 이 PC의 라이선스 키 사용을 중지했어요. 이제 무료 플랜으로 동작하고, 설정은 그대로 남아 있어요. " +
        (subscription ? "카드 구독이 해지됐는지는 결제할 때 안내한 구독 관리 페이지에서 확인할 수 있어요. " : "") +
        "궁금한 점은 공식 디스코드나 고객센터 '문의하기'로 알려 주세요.";
}
