using System.Runtime.CompilerServices;
using System.Text.Json;

namespace WCS.Tests.Support;

/// <summary>
/// CR-115: the Phase 1 flows are retired in production (ProcessFlows:LegacyEnabled = false). CR-116: their definitions (BP-01..BP-06) are no longer part of the product
/// configuration; the tests of the Phase 1 task engine keep them in <c>Fixtures/legacy-flows.json</c> (test output only). The API hosts started by the tests
/// (WebApplicationFactory) and the harness read environment variables, so every test gets the flows this way. A CR-115 / CR-116 test switches them off explicitly.
/// </summary>
internal static class LegacyFlowsForTests
{
    [ModuleInitializer]
    internal static void Enable()
    {
        Environment.SetEnvironmentVariable("ProcessFlows__LegacyEnabled", "true");
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "legacy-flows.json")));
        Set("ProcessFlows__Flows", doc.RootElement.GetProperty("ProcessFlows").GetProperty("Flows"));
    }

    private static void Set(string key, JsonElement e)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var p in e.EnumerateObject()) Set($"{key}__{p.Name}", p.Value);
                break;
            case JsonValueKind.Array:
                var i = 0;
                foreach (var item in e.EnumerateArray()) Set($"{key}__{i++}", item);
                break;
            default:
                Environment.SetEnvironmentVariable(key, e.ValueKind == JsonValueKind.String ? e.GetString() : e.GetRawText());
                break;
        }
    }
}
