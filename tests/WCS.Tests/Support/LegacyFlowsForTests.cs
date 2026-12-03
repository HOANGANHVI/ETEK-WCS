using System.Runtime.CompilerServices;

namespace WCS.Tests.Support;

/// <summary>
/// CR-115: the Phase 1 flows are retired in production (ProcessFlows:LegacyEnabled = false). The API hosts started by the tests (WebApplicationFactory) read environment
/// variables, so the tests of earlier changes keep the flows. A CR-115 test switches them off explicitly.
/// </summary>
internal static class LegacyFlowsForTests
{
    [ModuleInitializer]
    internal static void Enable() => Environment.SetEnvironmentVariable("ProcessFlows__LegacyEnabled", "true");
}
