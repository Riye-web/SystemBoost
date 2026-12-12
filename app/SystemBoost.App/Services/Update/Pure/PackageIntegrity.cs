// Checks on an update's files against its signed manifest (UpdateManifest.cs).
//   1. Before the download: the feed's hash of the full package and of every delta must be the signed one. Velopack then
//      refuses a downloaded file whose hash differs from the feed. Deltas that are not all in the manifest (an update over
//      several versions) are not used; the full package is downloaded instead.
//   2. After the download: the full package must have the signed size and hash. A package rebuilt on this PC from signed
//      deltas is not byte for byte the uploaded one, so there the deltas' hashes are what counts.
//   3. Authenticode (builds made with a code-signing certificate, Services/Update/Authenticode.cs): SystemBoost.exe and
//      sb_helper.exe inside the package must carry a valid signature from the same publisher as the running app.
//      Only when this build is signed (SB_SIGNED). It is separate from the manifest: the manifest's keys say nothing to
//      Windows, and SmartScreen warns with or without them.
// Any refusal deletes the downloaded package and is logged (<DataDir>\update\history.log).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.IO;

namespace SystemBoost.App.Services.Update;

public enum SignatureCheck { NotRequired, Valid, Unsigned, Invalid, OtherPublisher, Missing }

public sealed record IntegrityVerdict(bool Ok, string Log, string? UserMessage);

public sealed record FeedFile(string FileName, string? Sha256, long Size);

public static class PackageIntegrity
{
    public static string FileSha256(string path)
    {
        using var s = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();
    }

    /// Before the download: null when the feed's full package is the signed one, else why not.
    public static IntegrityVerdict? FeedProblem(UpdateManifest m, FeedFile full) =>
        Same(m.File(full.FileName, "full"), full) ? null
        : Refuse($"{full.FileName}: 업데이트 목록과 판매자 서명의 값이 달라요", "업데이트 파일 목록이 판매자가 서명한 것과 달라서 받지 않았어요. 지금 버전을 그대로 쓰시면 돼요.");

    /// True when every delta is one the manifest lists, with the same hash and size.
    public static bool DeltasSigned(UpdateManifest m, IReadOnlyList<FeedFile> deltas) =>
        deltas.Count > 0 && deltas.All(d => Same(m.File(d.FileName, "delta"), d));

    private static bool Same(SignedFile? s, FeedFile f) =>
        s != null && s.Size == f.Size && string.Equals(s.Sha256, f.Sha256, StringComparison.OrdinalIgnoreCase);

    /// After the download. signedDeltas: how many signed deltas the update was allowed to be built from (0: full package).
    public static IntegrityVerdict Decide(UpdateManifest m, string fileName, string actualSha256, long actualSize, int signedDeltas,
                                          IReadOnlyList<(string file, SignatureCheck check)> signatures)
    {
        var want = m.File(fileName, "full");
        bool exact = Same(want, new FeedFile(fileName, actualSha256, actualSize));
        if (want == null || (!exact && signedDeltas == 0))
            return Refuse($"{fileName}: 판매자가 서명한 파일이 아니에요", "받은 업데이트 파일이 판매자가 서명한 것과 달라서 지웠어요. 다음에 다시 받을게요.");
        if (CheckSignatures(signatures) is { } bad) return bad;
        return new(true, $"{fileName}: " + (exact ? "확인한 값과 일치" : $"서명한 델타 {signedDeltas}개로 다시 만듦") + (signatures.Count > 0 ? ", 코드 서명 확인" : ""), null);
    }

    private static IntegrityVerdict? CheckSignatures(IReadOnlyList<(string file, SignatureCheck check)> signatures)
    {
        foreach (var (file, check) in signatures)
        {
            switch (check)
            {
                case SignatureCheck.Unsigned:
                case SignatureCheck.Invalid:
                case SignatureCheck.Missing:
                    return Refuse($"{file}: 서명 확인 실패 ({check})", "새 버전의 코드 서명을 확인하지 못해 설치하지 않았어요.");
                case SignatureCheck.OtherPublisher:
                    return Refuse($"{file}: 다른 게시자의 서명", "새 버전이 다른 게시자의 서명을 갖고 있어 설치하지 않았어요.");
            }
        }
        return null;
    }

    private static IntegrityVerdict Refuse(string log, string user) => new(false, log, user);
}
