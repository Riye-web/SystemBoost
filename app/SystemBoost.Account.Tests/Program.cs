// Tests for the account logic of the app (accounts v2): input rules, recovery code normalising, the server's error
// words, reply parsing, the QR encoder and the seller's details (SellerInfo.cs). Run: dotnet run --project app/SystemBoost.Account.Tests -c Release
// Prints each failure, then "N passed, M failed"; the exit code is 1 when anything failed.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SystemBoost.App.Services;

namespace SystemBoost.Account.Tests;

internal static class Program
{
    private static int _passed, _failed;

    private static void Check(bool ok, string what)
    {
        if (ok) _passed++;
        else { _failed++; Console.WriteLine("FAIL " + what); }
    }

    private static void Same<T>(T expected, T actual, string what) =>
        Check(EqualityComparer<T>.Default.Equals(expected, actual), $"{what}: expected [{expected}], got [{actual}]");

    private static void Throws<TException>(Action act, string what) where TException : Exception
    {
        try { act(); Check(false, what + ": no exception"); }
        catch (TException) { Check(true, what); }
        catch (Exception e) { Check(false, $"{what}: {e.GetType().Name}"); }
    }

    private static JsonElement J(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    public static int Main()
    {
        var groups = new (string Name, Action Run)[]
        {
            ("backup codes", BackupCodes), ("authenticator codes", TotpCodes), ("email", Emails), ("new passwords", Passwords),
            ("device", Device), ("small helpers", Helpers), ("error words", ErrorWords), ("replies", Replies),
            ("QR building blocks", QrBlocks), ("QR against python-qrcode", QrSweep), ("QR otpauth address", QrUri),
            ("seller details", SellerDetails), ("subscription status", PayStatusParse), ("stopped key", StoppedKey), ("sales state", SalesStates), ("bank transfer state", BankStates), ("bank transfer orders", BankOrders), ("refund account", RefundAccounts),
            ("licence keys", LicenceKeys), ("web links", WebLinks), ("desktop shortcut", Shortcut), ("purchase terms", Purchase),
        };
        foreach (var (name, run) in groups)
        {
            try { run(); }
            catch (Exception e) { Check(false, $"{name} threw {e.GetType().Name}: {e.Message}"); }
        }
        Console.WriteLine($"{_passed} passed, {_failed} failed");
        return _failed == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------ AccountRules
    private static void BackupCodes()
    {
        Same("ABCD-EFGH-JKMN", AccountRules.BackupCode("ABCD-EFGH-JKMN"), "as given");
        Same("ABCD-EFGH-JKMN", AccountRules.BackupCode("abcd-efgh-jkmn"), "lower case");
        Same("ABCD-EFGH-JKMN", AccountRules.BackupCode(" ab cd ef gh jk mn "), "spaces");
        Same("ABCD-EFGH-JKMN", AccountRules.BackupCode("ABCDEFGHJKMN"), "no dashes");
        Same("ABCD-EFGH-JKMN", AccountRules.BackupCode("ABCD–EFGH—JKMN"), "typographic dashes");
        Same("ABCD-EFGH-JKMN", AccountRules.BackupCode("ABCD-\tEFGH\r\nJKMN"), "tab and line break");
        Same("2345-6789-WXYZ", AccountRules.BackupCode("2345 6789 wxyz"), "digits");
        Same(null, AccountRules.BackupCode("ABCD-EFGH-JKM"), "11 letters");
        Same(null, AccountRules.BackupCode("ABCD-EFGH-JKMNP"), "13 letters");
        Same(null, AccountRules.BackupCode("ABCD-EFGH-JKM0"), "zero is never used");
        Same(null, AccountRules.BackupCode("ABCD-EFGH-JKMO"), "O is never used");
        Same(null, AccountRules.BackupCode("ABCD-EFGH-JKM1"), "one is never used");
        Same(null, AccountRules.BackupCode("ABCD-EFGH-JKMI"), "I is never used");
        Same(null, AccountRules.BackupCode("ABCD-EFGH-JKML"), "L is never used");
        Same(null, AccountRules.BackupCode(""), "empty");
        Same(null, AccountRules.BackupCode(null), "null");
        Same(null, AccountRules.BackupCode("XXXX-XXXX-XXXX-XXXX"), "a 아이디 recovery code is not one");
        Same(31, AccountRules.BackupAlphabet.Length, "alphabet size");
        Check(!AccountRules.BackupAlphabet.Any(c => "01OIL".Contains(c)), "alphabet leaves out 0 O 1 I L");
    }

    private static void TotpCodes()
    {
        Same("123456", AccountRules.TotpCode("123456"), "plain");
        Same("123456", AccountRules.TotpCode("123 456"), "space in the middle");
        Same("012345", AccountRules.TotpCode(" 012345 "), "leading zero and spaces");
        Same("123456", AccountRules.TotpCode("123-456"), "dash");
        Same(null, AccountRules.TotpCode("12345"), "five digits");
        Same(null, AccountRules.TotpCode("1234567"), "seven digits");
        Same(null, AccountRules.TotpCode("12345a"), "a letter");
        Same(null, AccountRules.TotpCode("１２３４５６"), "full-width digits");
        Same(null, AccountRules.TotpCode(null), "null");
    }

    private static void Emails()
    {
        foreach (var good in new[] { "a@b.co", "User.Name+tag@example.com", " me@mail.example.kr ", "x@naver.com", "a-b@sub-domain.example.org" })
            Check(AccountRules.ValidEmail(good), "valid: " + good);
        foreach (var bad in new[] { "", " ", "plain", "@example.com", "a@", "a@b", "a@.com", "a@com.", "a@b..com", "a b@example.com",
                                    "a@b@example.com", "a@exa mple.com", "a@example_x.com", new string('a', 65) + "@example.com",
                                    "a@" + new string('b', 250) + ".com" })
            Check(!AccountRules.ValidEmail(bad), "invalid: " + bad);
        Check(!AccountRules.ValidEmail(null), "invalid: null");
        Same("me@example.com", AccountRules.CleanEmail("  Me@Example.COM "), "clean");
        Check(AccountRules.IsEmail("me@example.com") && !AccountRules.IsEmail("my_id"), "email or 아이디");
    }

    private static void Passwords()
    {
        Same(null, AccountRules.NewPasswordProblem("correct horse", "correct horse", "my_id"), "good");
        Same(null, AccountRules.NewPasswordProblem("0123456789", null), "exactly 10, no repeat box");
        Check(AccountRules.NewPasswordProblem("012345678", null) != null, "9 is short");
        Check(AccountRules.NewPasswordProblem(new string('x', 73), null) != null, "73 is long");
        Same(null, AccountRules.NewPasswordProblem(new string('x', 72), null), "72 is fine");
        Check(AccountRules.NewPasswordProblem(null, null) != null, "null");
        Same("비밀번호가 서로 달라요", AccountRules.NewPasswordProblem("correct horse", "correct horsf"), "repeat differs");
        Check(AccountRules.NewPasswordProblem("long_member_id", null, "long_member_id") != null, "same as the id");
        Check(AccountRules.NewPasswordProblem("Long_Member_ID", null, "long_member_id") != null, "same as the id, other case");
        Check(AccountRules.NewPasswordProblem("someone@example.com", null, null, "someone@example.com") != null, "same as the email");
        Check(AccountRules.NewPasswordProblem("someone1234", null, "Someone1234@Example.com") != null, "same as the email's local part");
        Same(null, AccountRules.NewPasswordProblem("someone1234!", null, "someone1234@example.com"), "differs from the local part");
        Same(10, AccountRules.MinPassword, "new minimum");
        Same(72, AccountRules.MaxPassword, "maximum");
    }

    private static void Device()
    {
        Same("Windows 11 PC", AccountRules.DeviceName(true, false, new Version(10, 0, 26200)), "Windows 11 (25H2)");
        Same("Windows 11 PC", AccountRules.DeviceName(true, false, new Version(10, 0, 22000)), "Windows 11 (first)");
        Same("Windows 10 PC", AccountRules.DeviceName(true, false, new Version(10, 0, 19045)), "Windows 10");
        Same("Windows PC", AccountRules.DeviceName(true, false, new Version(6, 1, 7601)), "older Windows");
        Same("Mac", AccountRules.DeviceName(false, true, new Version(15, 1)), "macOS");
        Same("Linux PC", AccountRules.DeviceName(false, false, new Version(6, 8)), "other");
        var name = AccountRules.DeviceName(true, false, new Version(10, 0, 26200));
        bool Holds(string s) => s.Length > 3 && name.Contains(s, StringComparison.OrdinalIgnoreCase);   // "PC" as a machine name proves nothing
        Check(!Holds(Environment.MachineName) && !Holds(Environment.UserName), "the device name holds neither the PC's nor the user's name");
        Same("66687aadf862bd776c8fc18b8e9f8e20089714856ee233b3902a591d0d5f2925", AccountRules.DeviceKey(new byte[32]), "key of 32 zero bytes");
        var ascending = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
        Same("630dcd2966c4336691125448bbb25b4ff412a49c732db2c8abc1b8581bd710dd", AccountRules.DeviceKey(ascending), "key of 0..31");
        var id = RandomNumberGenerator.GetBytes(32);
        var text = Convert.ToHexString(id).ToLowerInvariant();
        Check(AccountRules.ParseInstallId(text) is { } back && back.SequenceEqual(id), "install id round trip");
        Check(AccountRules.ParseInstallId(text.ToUpperInvariant() + "\r\n") is { Length: 32 }, "upper case and a line break");
        Same(null, AccountRules.ParseInstallId(text[..62]), "short id");
        Same(null, AccountRules.ParseInstallId(text[..63] + "g"), "not hex");
        Same(null, AccountRules.ParseInstallId(null), "no file text");
        Same(64, AccountRules.DeviceKey(id).Length, "key length");
        Check(AccountRules.DeviceKey(id) != text, "the key is not the id");
    }

    private static void Helpers()
    {
        Same("JBSW Y3DP EHPK 3PXP", AccountRules.GroupSecret("JBSWY3DPEHPK3PXP"), "secret in fours");
        Same("JBSW Y3DP EH", AccountRules.GroupSecret(" jbsw y3dp eh "), "secret cleaned");
        Same(((string?)"1234", (string?)null), AccountRules.CardOrDepositor("1234"), "card digits");
        Same(((string?)"1234", (string?)null), AccountRules.CardOrDepositor("**** 1234"), "masked card");
        Same(((string?)null, (string?)"홍길동"), AccountRules.CardOrDepositor(" 홍길동 "), "payer name");
        Same(((string?)null, (string?)"12345"), AccountRules.CardOrDepositor("12345"), "five digits are a name");
        Same(((string?)null, (string?)null), AccountRules.CardOrDepositor("  "), "nothing");
        Same("2026-11-18", AccountRules.ConsentVersion, "consent version sent with a sign-up");
    }

    private static void ErrorWords()
    {
        var general = AccountRules.Message(null);
        Same(general, AccountRules.Message("something new"), "an unknown word gets the general message");
        foreach (var word in new[] { "weak", "email", "expired", "mail_off", "no_email", "key", "locked", "busy", "unavailable",
                                     "id", "password", "consent", "taken", "wrong", "blocked", "session" })
        {
            var text = AccountRules.Message(word);
            Check(text != general && text.Length > 0, "a message of its own: " + word);
        }
        Check(AccountRules.Message("password").Contains("10~72"), "the password message says 10~72");
        Check(AccountRules.Message("weak").Contains("10자"), "the weak message says 10");
        Check(AccountRules.Message("no_email").Contains("고객센터"), "no_email points to 고객센터");
        Same("코드가 틀렸어요", AccountRules.Message("wrong", "코드가 틀렸어요"), "wrong means what the call says");
        Same(AccountRules.Message("busy"), AccountRules.Message("busy", "코드가 틀렸어요"), "other words keep their text");
    }

    // ------------------------------------------------------------ AccountReplies
    private static void Replies()
    {
        var session = AccountReplies.Login(J("""{"id":"my_id","token":"abc"}"""));
        Check(session is { Id: "my_id", Token: "abc", NeedsCode: false, Pending: null }, "login: a session");
        var pending = AccountReplies.Login(J("""{"twofa":true,"pending":"p123"}"""));
        Check(pending is { NeedsCode: true, Pending: "p123", Token: null }, "login: the code step");
        Same(null, AccountReplies.Login(J("""{"twofa":true}""")), "login: code step without a pending token");
        Same(null, AccountReplies.Login(J("""{"id":"x"}""")), "login: no token");
        Same(null, AccountReplies.Login(J("""[]""")), "login: not an object");
        var backup = AccountReplies.Login(J("""{"id":"m1234567890a","token":"t","backupLeft":3,"redo2fa":true}"""));
        Check(backup is { BackupLeft: 3, Redo2fa: true, NeedsCode: false }, "login2 with a recovery code");
        var plain = AccountReplies.Login(J("""{"id":"a","token":"t"}"""));
        Check(plain is { BackupLeft: null, Redo2fa: false }, "login2 with the authenticator");

        Same(new AccountFeatures(true, true), AccountReplies.Features(J("""{"email":true,"totp":true}""")), "features: all");
        Same(new AccountFeatures(false, true), AccountReplies.Features(J("""{"email":false,"totp":true}""")), "features: mail off");
        Same(AccountFeatures.None, AccountReplies.Features(J("""{"error":"not found"}""")), "features: older server");

        Same(new AccountExtras("a@b.co", true, true, 7),
             AccountReplies.Extras(J("""{"id":"x","email":"a@b.co","emailVerified":true,"twofa":true,"backupLeft":7}""")), "me: v2 fields");
        Same(new AccountExtras(null, false, false, null), AccountReplies.Extras(J("""{"id":"x","created":1}""")), "me: older server");
        Same(new AccountExtras(null, false, false, null), AccountReplies.Extras(J("""{"email":null,"emailVerified":null}""")), "me: nulls");

        var devices = AccountReplies.Devices(J("""
            {"devices":[
              {"id":"aaaaaaaaaaaa","name":"Windows 10 PC","country":"kr","created":1700000000000,"lastSeen":1700000500000,"current":false},
              {"id":"bbbbbbbbbbbb","name":"Windows 11 PC","country":"KR","created":"2026-11-01T10:00:00Z","lastSeen":"2026-11-17T09:00:00Z","current":true},
              {"id":"cccccccccccc","name":"","country":"","created":1700000000,"lastSeen":null,"current":false},
              {"name":"no id"}, 5
            ]}
            """));
        Same(3, devices.Count, "devices: those with an id");
        Same("bbbbbbbbbbbb", devices[0].Id, "devices: this one first");
        Check(devices[0].Current && devices.Count(d => d.Current) == 1, "devices: one current");
        Same("KR", devices[1].Country, "devices: country upper case");
        Same("SystemBoost app", devices[2].Name, "devices: unnamed (an older app)");
        Same(DateTimeOffset.FromUnixTimeMilliseconds(1700000500000), devices[1].LastSeen, "devices: milliseconds");
        Same(DateTimeOffset.FromUnixTimeSeconds(1700000000), devices[2].Created, "devices: seconds");
        Same(new DateTimeOffset(2026, 11, 17, 9, 0, 0, TimeSpan.Zero), devices[0].LastSeen, "devices: ISO time");
        Same(0, AccountReplies.Devices(J("""{"error":"x"}""")).Count, "devices: none");

        var keys = AccountReplies.Keys(J("""
            {"keys":[
              {"id":"k1","plan":"premium","key":"SB1-AAA","issued":"2026-10-01T00:00:00Z","expires":"2026-11-01T00:00:00Z","revoked":""},
              {"id":"k2","plan":"ultra","key":"SB1-BBB","issued":"2026-11-10T00:00:00Z","expires":"","revoked":"환불"},
              {"id":"k3","plan":"biz","key":"SB1-CCC","issued":1762000000000,"expires":null,"revoked":true},
              {"id":"k4","plan":"premium","key":"SB1-DDD","issued":"2026-09-01T00:00:00Z","revoked":false}
            ]}
            """));
        Same(4, keys.Count, "keys: all");
        Same("k2", keys[0].Id, "keys: newest first");
        Check(keys[0].Revoked && keys.Single(k => k.Id == "k3").Revoked, "keys: revoked as a reason or true");
        Check(!keys.Single(k => k.Id == "k1").Revoked && !keys.Single(k => k.Id == "k4").Revoked, "keys: not revoked as \"\" or false");
        Same(null, keys[0].Expires, "keys: no end date");
        Same(new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero), keys.Single(k => k.Id == "k1").Expires, "keys: end date");
        Same("SB1-AAA", keys.Single(k => k.Id == "k1").Key, "keys: the key text");

        var codes = AccountReplies.Backup(J("""{"backup":["AAAA-BBBB-CCCC","DDDD-EEEE-FFFF",3,""]}"""));
        Check(codes != null && codes.SequenceEqual(new[] { "AAAA-BBBB-CCCC", "DDDD-EEEE-FFFF" }), "backup: the strings");
        Same(null, AccountReplies.Backup(J("""{"backup":[]}""")), "backup: none");
        Same(null, AccountReplies.Backup(J("""{"done":true}""")), "backup: missing");

        var totp = AccountReplies.Totp(J("""{"secret":"JBSWY3DPEHPK3PXP","uri":"otpauth://totp/SystemBoost:a?secret=JBSWY3DPEHPK3PXP&issuer=SystemBoost"}"""));
        Check(totp is { Secret: "JBSWY3DPEHPK3PXP" } && totp.Uri.StartsWith("otpauth://totp/"), "totp_start");
        Same(null, AccountReplies.Totp(J("""{"secret":"X","uri":"https://example.com"}""")), "totp_start: not an otpauth address");
        Same(null, AccountReplies.Totp(J("""{"uri":"otpauth://totp/x"}""")), "totp_start: no secret");

        var text = AccountReplies.BackupText(new[] { "AAAA-BBBB-CCCC", "DDDD-EEEE-FFFF" }, "title", "note");
        var lines = text.Split(Environment.NewLine);
        Check(lines[0] == "title" && lines[1] == "note" && lines[2] == "" && lines[3] == "AAAA-BBBB-CCCC" && lines[4] == "DDDD-EEEE-FFFF", "backup file text");
        Same(null, AccountReplies.Time(J("""{"t":""}"""), "t"), "time: empty text");
        Same(null, AccountReplies.Time(J("""{"t":"soon"}"""), "t"), "time: not a time");
        Same(null, AccountReplies.Time(J("""{"t":0}"""), "t"), "time: zero");
    }

    // ------------------------------------------------------------ QrCode
    private static string Hash(QrCode qr)
    {
        var sb = new StringBuilder(qr.Size * qr.Size);
        for (int y = 0; y < qr.Size; y++)
            for (int x = 0; x < qr.Size; x++) sb.Append(qr.Dark(x, y) ? '1' : '0');
        return Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(sb.ToString())))[..16].ToLowerInvariant();
    }

    private static void QrBlocks()
    {
        // ISO/IEC 18004 worked values (also in Thonky's QR tutorial)
        Same(0b101010000010010, QrCode.FormatBits(QrCode.Ecc.Medium, 0), "format bits M, mask 0");
        Same(0b110011000101111, QrCode.FormatBits(QrCode.Ecc.Low, 4), "format bits L, mask 4");
        Same(0b000111110010010100, QrCode.VersionBits(7), "version bits 7");
        Same(0b101000110001101001, QrCode.VersionBits(40), "version bits 40");
        // "HELLO WORLD" 1-M: its 16 data codewords and the 10 error correction codewords
        var data = new byte[] { 32, 91, 11, 120, 209, 114, 220, 77, 67, 64, 236, 17, 236, 17, 236, 17 };
        var ecc = QrCode.ReedSolomonRemainder(data, QrCode.ReedSolomonDivisor(10));
        Check(ecc.SequenceEqual(new byte[] { 196, 35, 39, 119, 235, 215, 231, 226, 93, 23 }), "Reed-Solomon of HELLO WORLD 1-M: " + string.Join(",", ecc));
        Same(17, QrCode.ByteCapacity(1, QrCode.Ecc.Low), "capacity 1-L");
        Same(14, QrCode.ByteCapacity(1, QrCode.Ecc.Medium), "capacity 1-M");
        Same(2953, QrCode.ByteCapacity(40, QrCode.Ecc.Low), "capacity 40-L");
        Same(1273, QrCode.ByteCapacity(40, QrCode.Ecc.High), "capacity 40-H");
        var small = QrCode.FromBytes(Encoding.ASCII.GetBytes("SystemBoost"), QrCode.Ecc.Medium, mask: 2);
        Same(1, small.Version, "small: version 1");
        Same(21, small.Size, "small: size 21");
        var drawn = Enumerable.Range(0, small.Size).Select(y => new string(Enumerable.Range(0, small.Size).Select(x => small.Dark(x, y) ? '#' : '.').ToArray())).ToArray();
        for (int y = 0; y < small.Size; y++) Same(QrReference.Small[y], drawn[y], $"small: row {y}");
        Throws<ArgumentException>(() => QrCode.FromBytes(new byte[2954], QrCode.Ecc.Low), "too long for version 40");
        Throws<ArgumentException>(() => QrCode.FromBytes(new byte[15], QrCode.Ecc.Medium, maxVersion: 1), "too long for version 1");
        Throws<ArgumentOutOfRangeException>(() => QrCode.FromBytes(new byte[1], mask: 8), "mask 8");
        Same(2, QrCode.FromBytes(new byte[15], QrCode.Ecc.Medium).Version, "15 bytes at M need version 2");
        Same(1, QrCode.FromBytes(Array.Empty<byte>()).Version, "empty data");
    }

    private static void QrSweep()
    {
        Same(160, QrReference.Sweep.Length, "sweep covers 40 versions x 4 levels");
        foreach (var (level, version, bytes, mask, hash) in QrReference.Sweep)
        {
            var ecc = (QrCode.Ecc)level;
            var what = $"{version}-{"LMQH"[level]} mask {mask}";
            Same(bytes, QrCode.ByteCapacity(version, ecc), what + " capacity");
            var data = Enumerable.Range(0, bytes).Select(i => (byte)((i * 37 + version * 11 + level) % 256)).ToArray();
            var qr = QrCode.FromBytes(data, ecc, minVersion: version, maxVersion: version, mask: mask);
            Check(qr.Version == version && qr.Size == version * 4 + 17 && qr.Mask == mask && qr.Level == ecc, what + " shape");
            Same(hash, Hash(qr), what + " matrix");
            // a full version must not be picked when the data fits the one below
            if (version > 1)
                Same(version, QrCode.FromBytes(data, ecc).Version, what + " smallest version");
        }
    }

    private static void QrUri()
    {
        var qr = QrCode.FromText(QrReference.Uri);
        Same(QrReference.UriVersion, qr.Version, "otpauth: version");
        Same(QrCode.Ecc.Medium, qr.Level, "otpauth: level M");
        Check(qr.Mask is >= 0 and <= 7, "otpauth: a mask was chosen");
        Same(QrReference.UriHashes[qr.Mask], Hash(qr), $"otpauth: matrix with the chosen mask {qr.Mask}");
        for (int m = 0; m < 8; m++)
            Same(QrReference.UriHashes[m], Hash(QrCode.FromBytes(Encoding.UTF8.GetBytes(QrReference.Uri), QrCode.Ecc.Medium, mask: m)), $"otpauth: mask {m}");
        var longer = "otpauth://totp/SystemBoost:" + new string('a', 240) + "%40example.com?secret=JBSWY3DPEHPK3PXPJBSWY3DPEHPK3PXP&issuer=SystemBoost&digits=6&period=30";
        Check(QrCode.FromText(longer).Version <= 15, "otpauth with the longest email still fits a scannable version");
    }

    // ------------------------------------------------------------ SellerInfo (★ 플랜, 고객센터, 구매 확인서)
    private static void SellerDetails()
    {
        static string Show(List<(string Label, string Value)> rows) => string.Join("|", rows.Select(r => r.Label + "=" + r.Value));

        // all eight, in the order of the screen
        var full = SupportSeller.Parse(J("""{"name":"N","rep":"R","address":"A","bizNo":"B","mailOrderNo":"M","email":"e@x","phone":"P","hours":"H"}"""));
        Same("상호=N|대표자=R|주소=A|사업자등록번호=B|통신판매업 신고번호=M|메일=e@x|전화=P|문의 받는 시간=H", Show(full.Rows()), "all fields");
        Check(!full.Empty, "all fields: not empty");

        // GET /seller sends only the fields that are set
        var some = SupportSeller.Parse(J("""{"name":"Riye","email":"a@b"}"""));
        Same("상호=Riye|메일=a@b", Show(some.Rows()), "only name and email");
        Same("", some.BizNo, "a missing field is empty");

        // empty, blank, null, not a string: no row, nothing made up
        var blanks = SupportSeller.Parse(J("""{"name":"","rep":"   ","address":null,"bizNo":123,"mailOrderNo":{"x":1},"email":[],"phone":true,"hours":"\t"}"""));
        Same("", Show(blanks.Rows()), "blank or wrong-typed fields give no rows");
        Check(blanks.Empty, "blank fields: empty");

        // the values are trimmed; unknown fields are ignored
        var trimmed = SupportSeller.Parse(J("""{"name":"  Riye \n","extra":"x","phone":" 010 "}"""));
        Same("상호=Riye|전화=010", Show(trimmed.Rows()), "trimmed, unknown ignored");

        // nothing set ({}), or not an object at all (offline: the caller passes default)
        Same(0, SupportSeller.Parse(J("{}")).Rows().Count, "{} gives no rows");
        Check(SupportSeller.Parse(J("{}")).Empty, "{} is empty");
        Same(0, SupportSeller.Parse(J("[]")).Rows().Count, "an array gives no rows");
        Same(0, SupportSeller.Parse(J("\"x\"")).Rows().Count, "a string gives no rows");
        Same(0, SupportSeller.Parse(default).Rows().Count, "no element gives no rows");
        Same(0, new SupportSeller().Rows().Count, "the fallback has no rows");

        // the /support/info "seller" object parses the same as GET /seller's body
        Same(full, SupportSeller.Parse(J("""{"name":"N","rep":"R","address":"A","bizNo":"B","mailOrderNo":"M","email":"e@x","phone":"P","hours":"H","notice":"n"}""")), "same record");

        // the screen is Korean only: the labels and the Korea-only notice are shown as they are
        foreach (var (label, _) in full.Rows()) Same(label, Lang.T(label), $"[{label}] stays Korean");
        Same("SystemBoost는 대한민국에서만 판매해요.", Lang.T("SystemBoost는 대한민국에서만 판매해요."), "the Korea-only notice stays Korean");
        KoreanOnly();
    }

    // SystemBoost is sold in Korea only: one screen language, no English assets, no language choice.
    private static void KoreanOnly()
    {
        Same("ko", Lang.Code, "the screen language is Korean");
        Same("ko", Lang.Korean, "Korean is ko");
        var app = FindApp();
        Check(app != null, "app/SystemBoost.App found above the test output");
        if (app == null) return;
        var assets = System.IO.Path.Combine(app, "Assets");
        Same(0, System.IO.Directory.GetFiles(assets, "lang.*.json").Length, "no translation file in Assets");
        Check(!System.IO.File.Exists(System.IO.Path.Combine(assets, "eula.en.txt")), "no English licence agreement in Assets");
        Check(System.IO.File.Exists(System.IO.Path.Combine(assets, "eula.txt")), "the Korean licence agreement is in Assets");
        var csproj = System.IO.File.ReadAllText(System.IO.Path.Combine(app, "SystemBoost.App.csproj"));
        Check(!csproj.Contains("lang.en") && !csproj.Contains("eula.en"), "the app project packs no English asset");
        // a language.txt saying "en" from an earlier version, or an English Windows, cannot switch the screen:
        // Lang reads neither
        var lang = System.IO.File.ReadAllText(System.IO.Path.Combine(app, "Services", "Lang.cs"));
        Check(!lang.Contains("language.txt\")") && !lang.Contains("File.") && !lang.Contains("CultureInfo"), "Lang reads no saved choice and no OS language");
        Check(!System.IO.File.Exists(System.IO.Path.Combine(app, "Pages", "LanguageBar.cs")), "no language picker");
        var eula = System.IO.File.ReadAllText(System.IO.Path.Combine(app, "Services", "Eula.cs"));
        Check(eula.Contains("\"avares://SystemBoost/Assets/eula.txt\"") && !eula.Contains(".en"), "the agreement window reads eula.txt only");
    }

    // ------------------------------------------------------------ SalesState (GET /status)
    private static void SalesStates()
    {
        // as server/license-worker answers (test_sales_state.mjs): pro yearly by a payment link, pro monthly by card subscription
        static string Status(string code, string products, string methods = """{"card":["monthly"],"manual":["yearly","yearly_x5"]}""", string note = "") =>
            """{"sales":"live","methods":METHODS,"state":{"code":"CODE","label":"x","free":true,NOTE"products":{PRODUCTS}}}"""
                .Replace("METHODS", methods).Replace("CODE", code).Replace("NOTE", note).Replace("PRODUCTS", "\"" + products);   // a raw string cannot start with a quote
        const string open = """"yearly":{"name":"n","code":"manual","label":"l","methods":["manual"],"buy":true},"yearly_x5":{"code":"manual","methods":["manual"],"buy":true},"monthly":{"code":"subscription","methods":["subscription"],"buy":true},"ultra_yearly":{"code":"paused","methods":[],"buy":false}"""";
        var s = SalesState.Parse(J(Status("subscription", open)));
        Check(s.Known && s.AnyOpen && s.Label == "정기구독 가능", "selling");
        Same("yearly,yearly_x5", string.Join(",", s.Manual.OrderBy(x => x)), "by payment link, as in 0.8.22");
        Same("monthly", string.Join(",", s.Card), "by card");
        Same("신규 판매 일시 중단", s.ClosedButton("ultra_yearly"), "a plan paused alone");
        Same("결제 준비 중", s.ClosedButton("biz_yearly"), "a plan never opened");
        foreach (var (code, label, button) in new[] { ("preparing", "판매 준비 중", "결제 준비 중"), ("free", "무료 다운로드 가능", "결제 준비 중"), ("paused", "신규 판매 일시 중단", "신규 판매 일시 중단"), ("maintenance", "점검 중", "점검 중") })
        {
            s = SalesState.Parse(J(Status(code, open)));
            Check(s.Known && !s.AnyOpen, code + ": nothing open, whatever the products say");
            Same(label, s.Label, code); Same(button, s.ClosedButton("yearly"), code + " button");
            Check(s.ClosedText().StartsWith(label), code + " text");
        }
        Same("12월 20일에 다시 열어요", SalesState.Parse(J(Status("paused", open, note: "\"note\":\" 12월 20일에 다시 열어요 \","))).Note, "the seller's note");
        // nothing is assumed
        foreach (var (json, what) in new[]
        {
            ("""{"sales":"live","methods":{"card":["monthly"],"manual":["yearly"]}}""", "an older server without state"), ("{}", "empty"), ("null", "null"), ("[]", "a list"),
            (Status("flash_sale", open), "a state this version does not know"), ("""{"methods":{"manual":["yearly"]},"state":{"code":"manual"}}""", "no products"),
            ("""{"methods":{"manual":["yearly"]},"state":"manual"}""", "state is not an object"), ("""{"methods":{"manual":["yearly"]},"state":{"code":7,"products":{}}}""", "code is not text"),
        })
        {
            s = SalesState.Parse(J(json));
            Check(!s.Known && !s.AnyOpen, what + ": unknown, nothing open");
            Same("판매 상태를 확인하지 못했어요", s.Label, what); Same("판매 상태 확인 못 함", s.ClosedButton("yearly"), what + " button");
        }
        s = SalesState.Parse(J(Status("card", """"yearly":{"code":"card","methods":["card"],"buy":true},"monthly":{"code":"subscription","methods":["subscription"],"buy":true}"""", """{"card":[],"manual":[]}""")));
        Check(s.Known && !s.AnyOpen, "only a payment company sells it: /order does not take it, so the app does not offer it");
        Check(s.Label == "지금은 앱에서 살 수 없어요" && s.ClosedText().StartsWith(s.Label), "and it does not say it can be bought: " + s.ClosedText());
        s = SalesState.Parse(J(Status("manual", """"yearly":{"methods":["manual"],"buy":"true"},"monthly":{"methods":"manual","buy":true},"ultra_yearly":7""""))) ;
        Check(!s.AnyOpen, "buy must be true, methods a list");
        Check(!SalesState.Unknown.AnyOpen && !SalesState.Unknown.Known, "before the first answer");
        s = SalesState.Parse(J(Status("card", """"yearly":{"code":"card","methods":["card","manual"],"buy":true}"""", """{"card":[],"manual":["yearly"]}""")));
        Check(s.Manual.Contains("yearly") && s.Label == "수동 결제 가능", "named after what the app sells, not the payment company: " + s.Label);
        // an older server answers without "state": the connection works, so it is not blamed
        var old = SalesState.Parse(J("""{"sales":"live","methods":{"card":[],"manual":["yearly"]}}"""));
        Check(old.Answered && !old.AnyOpen && !old.ClosedText().Contains("인터넷") && old.ClosedText().Contains("지금은 팔지 않아요"), old.ClosedText());
        Check(!SalesState.Unknown.Answered && SalesState.Unknown.ClosedText().Contains("인터넷 연결을 확인"), SalesState.Unknown.ClosedText());
        var page = System.IO.File.ReadAllText(System.IO.Path.Combine(FindApp()!, "Pages", "PremiumPage.cs"));
        Check(page.Contains("_sales = SalesState.Unknown;") && !page.Contains("GetShopStatusAsync") && page.Contains("_buyBtn.IsEnabled = open;"), "the plan page starts closed and reads this state");
    }

    // ------------------------------------------------------------ 계좌이체 in SalesState (GET /status)
    private static void BankStates()
    {
        static SalesState S(string products, string methods, string code = "manual") => SalesState.Parse(J(
            """{"sales":"live","methods":METHODS,"state":{"code":"CODE","products":PRODUCTS}}"""
                .Replace("METHODS", methods).Replace("CODE", code).Replace("PRODUCTS", products)));
        const string both = """{"yearly":{"code":"manual","methods":["manual","bank"],"buy":true},"monthly":{"code":"manual","methods":["bank"],"buy":true},"yearly_x5":{"code":"manual","methods":["manual"],"buy":true}}""";
        var s = S(both, """{"card":[],"manual":["yearly","yearly_x5"],"bank":["yearly","monthly"]}""");
        Same("monthly,yearly", string.Join(",", s.Bank.OrderBy(x => x)), "open where products and methods.bank both say so");
        Same("yearly,yearly_x5", string.Join(",", s.Manual.OrderBy(x => x)), "manual unchanged next to bank");
        Check(s.For("bank").Contains("monthly") && !s.For("manual").Contains("monthly") && s.For("card").Count == 0, "For(\"bank\")");
        Same("수동 결제 가능", s.Label, "bank counts as manual for the label");
        // bank alone still opens the page
        s = S("""{"monthly":{"code":"manual","methods":["bank"],"buy":true}}""", """{"card":[],"manual":[],"bank":["monthly"]}""");
        Check(s.AnyOpen && s.Bank.Contains("monthly") && s.Manual.Count == 0 && s.Label == "수동 결제 가능", "bank alone is open: " + s.Label);
        // one side missing: not open
        s = S("""{"monthly":{"code":"manual","methods":["bank"],"buy":true}}""", """{"card":[],"manual":[],"bank":[]}""");
        Check(s.Bank.Count == 0 && !s.AnyOpen, "products say bank, methods.bank does not");
        s = S("""{"monthly":{"code":"manual","methods":["manual"],"buy":true}}""", """{"card":[],"manual":[],"bank":["monthly"]}""");
        Check(s.Bank.Count == 0 && !s.AnyOpen, "methods.bank says so, products do not");
        s = S("""{"monthly":{"code":"manual","methods":["bank"],"buy":false}}""", """{"card":[],"manual":[],"bank":["monthly"]}""");
        Check(s.Bank.Count == 0, "buy false");
        s = S("""{"monthly":{"code":"paused","methods":["bank"],"buy":true}}""", """{"card":[],"manual":[],"bank":["monthly"]}""", code: "paused");
        Check(s.Bank.Count == 0 && !s.AnyOpen, "a paused shop opens nothing");
        s = S("""{"monthly":{"code":"manual","methods":["bank"],"buy":true}}""", """{"card":[],"manual":[],"bank":"monthly"}""");
        Check(s.Bank.Count == 0, "methods.bank must be a list");
        // an older server: no bank anywhere
        s = S("""{"yearly":{"code":"manual","methods":["manual"],"buy":true}}""", """{"card":[],"manual":["yearly"]}""");
        Check(s.Bank.Count == 0 && s.Manual.Contains("yearly") && s.For("bank").Count == 0, "an older reply: empty Bank set");
        Check(SalesState.Unknown.Bank.Count == 0 && SalesState.Unsaid.Bank.Count == 0, "Unknown and Unsaid have no bank");
    }

    // ------------------------------------------------------------ 계좌이체 orders (POST /order?method=bank, /order/bank)
    private static void BankOrders()
    {
        const string reply = """{"code":"SB-ABCD-EFGH","method":"bank","amount":19900,"depositor":"SB4821","due":"2026-12-17T03:00:00Z","hours":48,"bank":{"name":"테스트은행","number":"000-0000-0000","holder":"홍길동"}}""";
        var o = BankTransfer.Parse(J(reply));
        Check(o != null, "parsed");
        if (o == null) return;
        Same("SB-ABCD-EFGH", o.Code, "code"); Same(19900, o.Amount, "amount"); Same("SB4821", o.Depositor, "depositor"); Same(48, o.Hours, "hours");
        Same("테스트은행", o.Bank?.Name, "bank name"); Same("000-0000-0000", o.Bank?.Number, "number"); Same("홍길동", o.Bank?.Holder, "holder");
        Same(new DateTimeOffset(2026, 12, 17, 3, 0, 0, TimeSpan.Zero), o.Due, "due");
        Same("requested", o.Status, "a new order"); Same(null, o.Extends, "no extension");
        // the seller switched bank transfer off: no account is shown
        var off = BankTransfer.Parse(J(reply.Replace(""","bank":{"name":"테스트은행","number":"000-0000-0000","holder":"홍길동"}""", "")));
        Check(off != null && off.Bank == null && off.Amount == 19900, "no bank field: the order without an account");
        foreach (var (bad, what) in new[]
        {
            (""","bank":{"name":"","number":"000-0000-0000","holder":"홍길동"}""", "an empty bank name"),
            (""","bank":{"name":"테스트은행","number":7,"holder":"홍길동"}""", "a number that is not text"),
            (",\"bank\":\"x\"", "bank is not an object"),
            (",\"bank\":null", "bank null"),
        })
        {
            var x = BankTransfer.Parse(J(reply.Replace(""","bank":{"name":"테스트은행","number":"000-0000-0000","holder":"홍길동"}""", bad)));
            Check(x != null && x.Bank == null, what + ": no account shown");
        }
        // /order/bank adds status; extends from a 기간 연장
        var paid = BankTransfer.Parse(J(reply.Replace("\"method\":\"bank\"", "\"status\":\"paid\",\"extends\":\"2027-01-31T00:00:00Z\"")));
        Same("paid", paid?.Status, "status paid");
        Same(new DateTime(2027, 1, 31, 0, 0, 0, DateTimeKind.Utc), paid?.Extends, "extends");
        Same(DateTimeKind.Utc, paid?.Extends?.Kind, "extends in UTC");
        Same(48, BankTransfer.Parse(J(reply.Replace("\"hours\":48,", "")))?.Hours, "hours default 48");
        Same(null, BankTransfer.Parse(J(reply.Replace("\"due\":\"2026-12-17T03:00:00Z\",", "")))?.Due, "no due");
        // not a bank order
        foreach (var (json, what) in new[]
        {
            ("{}", "empty"), ("null", "null"), ("[]", "a list"), ("""{"error":"login"}""", "an error"),
            (reply.Replace("\"amount\":19900", "\"amount\":0"), "amount 0"), (reply.Replace("\"amount\":19900", "\"amount\":\"19900\""), "amount as text"),
            (reply.Replace("\"depositor\":\"SB4821\"", "\"depositor\":\" \""), "no depositor"), (reply.Replace("\"code\":\"SB-ABCD-EFGH\"", "\"code\":\"\""), "no code"),
            ("""{"code":"SB-ABCD-EFGH","url":"https://example.invalid/pay"}""", "a payment-link order"),
        })
            Same(null, BankTransfer.Parse(J(json)), what);

        // formatting
        Same("19,900원", BankTransfer.Won(19900), "won"); Same("1,234,567원", BankTransfer.Won(1234567), "won millions"); Same("900원", BankTransfer.Won(900), "won small");
        Same("19900", BankTransfer.Digits(19900), "digits only for the copy button");
        var kst = TimeZoneInfo.CreateCustomTimeZone("test+9", TimeSpan.FromHours(9), "test+9", "test+9");
        Same("12월 17일 12:00까지", BankTransfer.DueText(o.Due!.Value, kst), "due in KST");
        Same("1월 1일 08:05까지", BankTransfer.DueText(new DateTimeOffset(2026, 12, 31, 23, 5, 0, TimeSpan.Zero), kst), "over the new year");
        Same("12월 17일 03:00까지", BankTransfer.DueText(o.Due!.Value, TimeZoneInfo.Utc), "UTC");
        Same("입금자명을 SB4821로 바꿔서 정확히 19,900원을 보내 주세요. 금액이나 입금자명이 다르면 확인이 늦어질 수 있어요.", BankTransfer.Instruction(o), "instruction");
        // errors
        Check(BankTransfer.OrderError(401, "login").Contains("로그인") && BankTransfer.OrderError(401, "login").Contains("◈ 계정"), "401: log in first");
        Check(BankTransfer.OrderError(503, "seller info").Contains("판매자 정보"), "503 seller info");
        Check(BankTransfer.OrderError(503, "sales closed").Contains("살 수 없어요"), "503 sales closed");
        Check(BankTransfer.OrderError(429, "busy").Contains("잠시 뒤"), "429");
        Check(BankTransfer.OrderError(500, null).Contains("만들지 못했어요"), "anything else");
        Check(BankTransfer.ClosedText("SB-ABCD-EFGH", "approved", null).Contains("승인"), "closed: approved");
        Check(BankTransfer.ClosedText("SB-ABCD-EFGH", "rejected", "기한이 지났어요").Contains("기한이 지났어요"), "closed: the reason");
        Check(BankTransfer.ClosedText("SB-ABCD-EFGH", "rejected", null).Contains("입금을 확인하지 못했어요"), "closed: no reason");
        // the account is never written to disk: the order kept on this PC has no field for it
        var lic = System.IO.File.ReadAllText(System.IO.Path.Combine(FindApp()!, "Services", "License.cs"));
        var rec = System.Text.RegularExpressions.Regex.Match(lic, @"record PendingOrder\(([^;]*)\);").Groups[1].Value;
        Check(rec.Length > 0 && !rec.Contains("Bank") && !rec.Contains("Number") && !rec.Contains("Holder") && !rec.Contains("Depositor"), "PendingOrder keeps no account: " + rec);
    }

    // ------------------------------------------------------------ refund account (support refund request)
    private static void RefundAccounts()
    {
        var (a, e) = BankTransfer.CheckRefundAccount("테스트은행", "000-0000-0000", "홍길동");
        Check(e == null && a == new RefundAccount("테스트은행", "000-0000-0000", "홍길동"), "all three: sent");
        (a, e) = BankTransfer.CheckRefundAccount("  테스트은행 ", " 000 0000 0000 ", " 홍길동 ");
        Check(e == null && a?.Bank == "테스트은행" && a.Number == "00000000000" && a.Holder == "홍길동", "trimmed, spaces out of the number: " + a?.Number);
        (a, e) = BankTransfer.CheckRefundAccount("", "  ", null);
        Check(a == null && e == null, "all empty: nothing sent, no error");
        foreach (var (bank, number, holder, what) in new[]
        {
            ("테스트은행", "", "홍길동", "no number"), ("", "000-0000-0000", "홍길동", "no bank"), ("테스트은행", "000-0000-0000", "", "no holder"),
            ("테스트은행", "00000", "홍길동", "5 characters"), ("테스트은행", new string('0', 31), "홍길동", "31 characters"),
            ("테스트은행", "000-0000-000a", "홍길동", "a letter"), ("테스트은행", "------", "홍길동", "hyphens only"), ("테스트은행", "000/0000/0000", "홍길동", "slashes"),
            (new string('가', 21), "000-0000-0000", "홍길동", "bank over 20"), ("테스트은행", "000-0000-0000", new string('가', 21), "holder over 20"),
        })
        {
            (a, e) = BankTransfer.CheckRefundAccount(bank, number, holder);
            Check(a == null && e is { Length: > 0 } && e.EndsWith("요."), what + ": " + e);
        }
        Check(BankTransfer.CheckRefundAccount("테스트은행", "000000", "홍길동").account != null, "6 characters");
        Check(BankTransfer.CheckRefundAccount("테스트은행", new string('0', 30), "홍길동").account != null, "30 characters");
        Check(BankTransfer.CheckRefundAccount(new string('가', 20), "000-0000-0000", new string('가', 20)).account != null, "20 characters each");
    }

    // ------------------------------------------------------------ LicenseKey (a key pair made here, thrown away after)
    private static void LicenceKeys()
    {
        static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        using var shop = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        using var other = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        var pub = Convert.ToBase64String(shop.ExportSubjectPublicKeyInfo());
        var now = new DateTime(2026, 12, 11, 0, 0, 0, DateTimeKind.Utc);
        string Key(string payload, System.Security.Cryptography.ECDsa? by = null)
        {
            var p = System.Text.Encoding.UTF8.GetBytes(payload);
            return B64(p) + "." + B64((by ?? shop).SignData(p, System.Security.Cryptography.HashAlgorithmName.SHA256));
        }
        const string pro = """{"plan":"premium","email":"a@b.c","issued":"2026-12-01T00:00:00Z","expires":"2027-12-01T00:00:00Z"}""";
        var good = Key(pro);
        var i = LicenseKey.Verify(good, pub, now, out var error);
        Check(i is { Plan: "premium", Email: "a@b.c", Sub: null } && error == "" && i.Expires == new DateTime(2027, 12, 1, 0, 0, 0, DateTimeKind.Utc) && i.Issued == new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), "a valid key");

        void No(string key, string what, bool allowExpired = false) =>
            Check(LicenseKey.Verify(key, pub, now, out var e, allowExpired) == null && e.Length > 0, "refused: " + what);
        No(Key(pro, other), "signed by someone else");
        var parts = good.Split('.');
        No(B64(System.Text.Encoding.UTF8.GetBytes(pro.Replace("premium", "ultra"))) + "." + parts[1], "the plan altered to ultra");
        No(B64(System.Text.Encoding.UTF8.GetBytes(pro.Replace("2027", "2099"))) + "." + parts[1], "the end date altered", allowExpired: true);
        var sig = LicenseKey.B64Url(parts[1]); sig[40] ^= 1;
        No(parts[0] + "." + B64(sig), "the signature altered");
        foreach (var junk in new[] { "", ".", "a.b", "a.b.c", parts[0], parts[0] + ".", "%%%.%%%" }) No(junk, $"[{junk}]");
        Check(LicenseKey.Verify(good, "", now, out _) == null, "no public key: no key is believed");

        var ended = Key(pro.Replace("2027-12-01", "2026-12-10"));
        No(ended, "run out");
        Check(LicenseKey.Verify(ended, pub, now, out _, allowExpired: true) is { Plan: "premium" }, "a key that ran out can still be read when asked for");
        Check(LicenseKey.Verify(ended, pub, now.AddDays(-2), out _) != null, "the day before it was good");

        // the plan in the key is the plan that opens: a lower key does not open a higher plan's features
        PlanTier Tier(string plan) => PlanRules.OfKeyPlan(LicenseKey.Verify(Key(pro.Replace("premium", plan)), pub, now, out _)!.Plan);
        Check(Tier("premium") == PlanTier.Pro && Tier("ultra") == PlanTier.Ultra && Tier("biz") == PlanTier.Biz, "plans");
        Check(!PlanRules.Allowed(PremiumFeature.UltraMultiplier, Tier("premium")) && !PlanRules.Allowed(PremiumFeature.WorkMode, Tier("ultra")), "a wrong plan opens nothing above it");
        Check(Tier("Ultra") == PlanTier.Pro && Tier("enterprise") == PlanTier.Pro, "a plan this version does not know is the lowest paid one, never a higher one");

        Check(LicenseKey.Revoked(J("""{"revoked":true}""")), "revoked");
        foreach (var a in new[] { """{"revoked":false}""", """{"revoked":"true"}""", """{"revoked":1}""", "{}", "[]", "null", "true", """{"error":"revoked"}""" })
            Check(!LicenseKey.Revoked(J(a)), "not a revocation: " + a);
    }

    // ------------------------------------------------------------ WebLink
    private static void WebLinks()
    {
        Same("https://pay.example/x?order=SB-1", WebLink.Https(" https://pay.example/x?order=SB-1 ")?.AbsoluteUri, "https opens");
        foreach (var bad in new[] { null, "", "http://pay.example/", "file:///C:/Windows/System32/calc.exe", @"C:\Windows\System32\calc.exe", @"\\evil\share\a.exe",
                                    "ms-settings:", "javascript:alert(1)", "steam://run/1", "//pay.example/", "/order", "https:", "https://", "https://pay.example@evil.example/" })
            Check(WebLink.Https(bad) == null, "refused: " + bad);
        // every address goes through Ui.OpenUrl; the one exception is a fixed address
        var app = FindApp()!;
        foreach (var f in System.IO.Directory.EnumerateFiles(System.IO.Path.Combine(app, "Pages"), "*.cs"))
        {
            var text = System.IO.File.ReadAllText(f);
            int direct = text.Split("LaunchUriAsync(").Length - 1, fixedOnes = text.Split("LaunchUriAsync(new Uri(\"https://").Length - 1;
            if (System.IO.Path.GetFileName(f) != "Ui.cs") Check(direct == fixedOnes, System.IO.Path.GetFileName(f) + ": opens addresses through Ui.OpenUrl only");
            else Check(direct == 1 && text.Contains("WebLink.Https(url) is not { } address"), "Ui.OpenUrl checks first");
        }
    }

    // ------------------------------------------------------------ ShortcutTarget
    private static void Shortcut()
    {
        // Desktop shortcuts exist on Windows only, and these are Windows paths ("\" and drive letters mean nothing on Linux).
        // The Windows runs (prerelease_check.ps1) check them; the Linux CI job only checks the source order below.
        if (!OperatingSystem.IsWindows()) { ShortcutSourceOrder(); return; }
        const string portable = @"D:\SB\current\SystemBoost.exe", installed = @"C:\Users\u\AppData\Local\SystemBoost\current\SystemBoost.exe";
        Check(ShortcutTarget.IsThisCopy(portable, portable) && ShortcutTarget.IsThisCopy(@"d:\sb\CURRENT\..\current\systemboost.exe", portable), "this copy");
        Check(ShortcutTarget.IsThisCopy(@"D:\SB\SystemBoost.exe", portable), "the starter next to current is this copy too");
        Check(!ShortcutTarget.IsThisCopy(installed, portable) && !ShortcutTarget.IsThisCopy(portable, installed), "another copy is not");
        Check(!ShortcutTarget.IsThisCopy(@"D:\SystemBoost.exe", @"D:\SB\SystemBoost.exe"), "a folder above is not, outside current");
        Check(!ShortcutTarget.IsThisCopy("", portable) && !ShortcutTarget.IsThisCopy(null, portable) && !ShortcutTarget.IsThisCopy(portable, null), "unknown is not ours");
        ShortcutSourceOrder();
    }

    private static void ShortcutSourceOrder()
    {
        var src = System.IO.File.ReadAllText(System.IO.Path.Combine(FindApp()!, "Services", "DesktopShortcut.cs"));
        int remove = src.IndexOf("string? Remove()"), check = src.IndexOf("if (!Ours)", remove), delete = src.IndexOf("File.Delete(LinkPath)");
        Check(remove > 0 && check > remove && delete > check, "whose it is is asked before it is deleted");
    }

    // ------------------------------------------------------------ PurchaseTerms
    private static void Purchase()
    {
        var before = string.Join("\n", PurchaseTerms.BeforePaying(7));
        foreach (var w in new[] { "7일 안에", "이미 썼더라도", "모두 돌려드려요", "3영업일", "30일 안에 요청", "법이 정한 권리", "1372", "미성년자" }) Check(before.Contains(w), "before paying: " + w);
        Check(PurchaseTerms.Withdraw(3).Contains("7일") && PurchaseTerms.Withdraw(14).Contains("14일"), "never shorter than the law");
        var at = new DateTime(2026, 12, 20, 3, 0, 0, DateTimeKind.Utc);
        var facts = new PurchaseFacts("프로", 1, "SB-ABCD-EFGH", "₩19,900 / 년", at, at.AddYears(1), false, "0123456789abcdef");
        var paper = string.Join("\n", PurchaseTerms.Confirmation(facts, 7, true, "2026-12-10", "https://lic.example/help"));
        var last = at.ToLocalTime().AddDays(7).ToString("yyyy-MM-dd");
        foreach (var w in new[] { "SB-ABCD-EFGH", "₩19,900 / 년", "3영업일", "이미 썼더라도", "마지막 날: " + last, "0123456789abcdef", "1372" }) Check(paper.Contains(w), "confirmation: " + w);
        var noAddress = string.Join("\n", PurchaseTerms.Confirmation(facts, 7, false, "v", "h"));
        Check(!noAddress.Contains("마지막 날: ") && noAddress.Contains("주소를 알게 된 날부터 7일"), "no seller address: no last day");
        var bare = string.Join("\n", PurchaseTerms.Confirmation(facts with { OrderCode = "", Price = "" }, 7, true, "v", "h"));
        Check(bare.Split("기록이 없어요").Length == 3, "an unknown order code or price is said, not guessed");
        // nothing in the app still says that using the key takes the right away
        foreach (var f in System.IO.Directory.EnumerateFiles(FindApp()!, "*.*", System.IO.SearchOption.AllDirectories)
                     .Where(f => (f.EndsWith(".cs") || f.EndsWith(".axaml")) && !f.Contains(System.IO.Path.DirectorySeparatorChar + "obj" + System.IO.Path.DirectorySeparatorChar)))
            Check(!System.IO.File.ReadAllText(f).Contains("철회가 제한될 수"), System.IO.Path.GetFileName(f) + ": no 'using it may limit withdrawal'");
        Check(new SupportSeller("상호", Address: "주소", Email: "a@b.c").EnoughToSell && new SupportSeller("상호", Address: "주소", Phone: "02").EnoughToSell, "enough to sell");
        foreach (var s in new[] { new SupportSeller(), new SupportSeller("상호"), new SupportSeller("상호", Address: "주소"), new SupportSeller(" ", Address: "주소", Email: "a@b.c"), new SupportSeller("상호", Email: "a@b.c") })
            Check(!s.EnoughToSell, "not enough to sell");
    }

    // ------------------------------------------------------------ KeyStopped (GET /check said revoked)
    private static void StoppedKey()
    {
        foreach (var sub in new[] { false, true })
        {
            var m = KeyStopped.Message(sub);
            foreach (var w in new[] { "판매자가", "중지했어요", "무료 플랜", "설정은 그대로", "공식 디스코드", "고객센터" }) Check(m.Contains(w), $"stopped key ({sub}) says: {w}");
            foreach (var w in new[] { "환불", "공유", "위반", "부정", "도용", "차단" }) Check(!m.Contains(w), $"stopped key ({sub}) names no reason: {w}");
            Check(m.Contains("카드 구독") == sub, "the card subscription line only for a subscription key");
        }
        // the words live in one place, and nowhere else in the app does a stopped key get a reason
        var app = FindApp()!;
        foreach (var f in System.IO.Directory.EnumerateFiles(app, "*.cs", System.IO.SearchOption.AllDirectories).Where(f => !f.Contains(System.IO.Path.DirectorySeparatorChar + "obj" + System.IO.Path.DirectorySeparatorChar)))
            Check(!System.IO.File.ReadAllText(f).Contains("키 공유"), System.IO.Path.GetFileName(f) + ": no 'key sharing' wording");
        Check(System.IO.File.ReadAllText(System.IO.Path.Combine(app, "Services", "License.cs")).Contains("KeyStopped.Message("), "License.cs uses it");
    }

    // ------------------------------------------------------------ PayStatus (POST /pay/subscription)
    private static void PayStatusParse()
    {
        var a = PayStatus.Parse(J("""{"key":{"plan":"ultra","expires":"2027-01-13T00:00:00Z"},"manage":"https://lic.example/pay/manage","history":"https://lic.example/pay/manage#history","subscription":{"id":"9123456789012345678","provider":"toss","plan":"ultra_monthly","planName":"울트라 월간","amount":8900,"status":"active","periodEnd":"2027-01-10T00:00:00Z","cancelAt":"","next":{"date":"2027-01-10T00:00:00Z","amount":8900,"noticeFrom":"2027-01-03T00:00:00Z"},"canCancel":true}}"""));
        Check(a != null, "an active subscription parses");
        Same("울트라 월간", a!.PlanName, "plan name");
        Same(8900L, a.NextAmount, "next amount");
        Same(new DateTime(2027, 1, 10, 0, 0, 0, DateTimeKind.Utc), a.NextDate!.Value.ToUniversalTime(), "next date");
        Check(a.CanCancel && a.ManageUrl == "https://lic.example/pay/manage", "cancel link");
        Check(a.Lines()[1].Contains("8,900원"), "the next charge line shows the amount");
        Check(PayStatus.Parse(J("""{"subscription":null,"key":{"plan":"premium"}}""")) == null, "no subscription: nothing shown");
        Check(PayStatus.Parse(J("""{"error":"key"}""")) == null, "an error: nothing shown");
        var p = PayStatus.Parse(J("""{"manage":"http://evil.example/","subscription":{"planName":"프로 월간","status":"past_due","next":{"date":"2027-01-11T00:00:00Z","amount":2900},"retry":{"fails":1,"next":"2027-01-11T00:00:00Z"},"canCancel":true}}"""))!;
        Check(p.ManageUrl == "" && p.Fails == 1 && p.Lines().Any(l => l.Contains("1번")), "past due: the retry is shown; only https links are kept");
        var c = PayStatus.Parse(J("""{"subscription":{"planName":"산업 연간","status":"cancelled","cancelAt":"2027-12-01T00:00:00Z","next":null,"canCancel":false}}"""))!;
        Check(c.NextDate == null && !c.CanCancel && c.Lines().Any(l => l.Contains("더 결제되지 않아요")), "cancelled: no next charge");
    }

    private static string? FindApp()
    {
        for (var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var candidate = System.IO.Path.Combine(dir.FullName, "app", "SystemBoost.App");
            if (System.IO.Directory.Exists(candidate)) return candidate;
            candidate = System.IO.Path.Combine(dir.FullName, "SystemBoost.App");
            if (System.IO.File.Exists(System.IO.Path.Combine(candidate, "SystemBoost.App.csproj"))) return candidate;
        }
        return null;
    }
}
