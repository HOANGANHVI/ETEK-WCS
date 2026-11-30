using WCS.Application.RealDispatch;

namespace WCS.Api.Api;

/// <summary>CR-084: the paths on which the RCS callback is received: the configured one and its aliases.</summary>
public static class CallbackPaths
{
    public static IReadOnlyList<string> Of(IConfiguration configuration)
    {
        var o = configuration.GetSection($"{RealDispatchOptions.SectionName}:Callback").Get<CallbackOptions>() ?? new CallbackOptions();
        return new[] { o.Path }.Concat(o.AliasPaths).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The same path with or without a trailing slash (the RCS was seen to add one).</summary>
    public static bool Matches(PathString requested, string path) => string.Equals(requested.Value?.TrimEnd('/'), path.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    public static bool Usable(string path) => path.StartsWith('/') && !path.StartsWith("/api", StringComparison.OrdinalIgnoreCase) && !path.StartsWith("/hubs", StringComparison.OrdinalIgnoreCase);
}
