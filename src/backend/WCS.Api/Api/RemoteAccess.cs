using System.Net;

namespace WCS.Api.Api;

/// <summary>CR-082 (<c>Deployment:RemoteCallbackOnly</c>): the local machine may use everything; another machine only reaches the RCS callback path.</summary>
public static class RemoteAccess
{
    public static bool Allowed(IPAddress? remote, PathString path, params string[] callbackPaths)
    {
        if (remote is not null && (IPAddress.IsLoopback(remote) || (remote.IsIPv4MappedToIPv6 && IPAddress.IsLoopback(remote.MapToIPv4())))) return true;
        return callbackPaths.Any(p => CallbackPaths.Matches(path, p));
    }
}
