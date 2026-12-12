// Addresses that come from outside the app (an order, the subscription pages, the compatibility list): only a complete
// https address goes to the browser. Windows starts whatever program an address names (file:, ms-settings:, a custom
// scheme), so anything else is refused. No Avalonia here: SystemBoost.Account.Tests compiles this file as it is.
using System;

namespace SystemBoost.App.Services;

public static class WebLink
{
    /// The address to open, or null when it is not a complete https address with a host and no user name in it.
    public static Uri? Https(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && u.Host.Length > 0 && u.UserInfo.Length == 0 ? u : null;
}
