// The public key that signs the game compatibility list (ECDSA P-256, SubjectPublicKeyInfo, base64). The private key
// never enters the repository or the server: tools/signing/owner_keys.mjs makes the pair on the owner's PC, keeps
// the private key in C:\keys (encrypted for that Windows user) and puts the public key here and in
// server/license-worker/wrangler.toml (COMPAT_PUBLIC_KEY). Empty: no list from the server is ever accepted and the
// app keeps the list it ships with (protection stays as strict as that list).
namespace SystemBoost.App.Services.GameCompat;

public static class CompatKey
{
    public const string PublicKeySpki = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAECLF79KBdAxna3HXkn0gLuscbjslkvblWsNqwY76tybaA/rgzBYv9xD9j8Ubl2RyMqss0J9c6vjKjPh9j2QZ3UQ==";
}
