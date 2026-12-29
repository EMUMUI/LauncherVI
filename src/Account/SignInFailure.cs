using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;

namespace LauncherVI;

internal sealed record SignInFailure(string Status, string Id, string Notice)
{
    internal static SignInFailure? From(Exception error) => error switch
    {
        LauncherCcSignInUnavailableException => new("accountCcUnavailable", "account.cc.unavailable", "accountCcUnavailable"),
        LauncherAuthorizationDeniedException => new("accountDenied", "account.denied", "noticeDenied"),
        TimeoutException => new("accountTimedOut", "account.timeout", "noticeTimeout"),
        LauncherAuthorizationFailedException or LauncherAuthorizationUnavailableException or HttpRequestException
            or IOException or SocketException or JsonException or InvalidDataException or Win32Exception
            or InvalidOperationException => new("accountUnavailable", "account.failure", "noticeFailure"),
        _ => null
    };
}
