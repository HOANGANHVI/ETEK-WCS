using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using WCS.Application.Plc;
using WCS.Domain.Plc;

namespace WCS.Tests.Integration;

/// <summary>
/// CR-045: the write allow list as one environment value, and the chain .env -> docker-compose.yml -> configuration -> write policy. Pure configuration: nothing is started or connected.
/// </summary>
public class Cr045DeployAllowListTests
{
    private static string RepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "deployment", "docker-compose.yml"))) dir = dir.Parent;
        return Path.Combine([dir!.FullName, .. parts]);
    }

    /// <summary>The Plc__* variables the backend container receives for a simulated .env, resolved like Docker Compose does.</summary>
    private static Dictionary<string, string?> Container(params (string Name, string Value)[] dotEnv)
    {
        var env = dotEnv.ToDictionary(x => x.Name, x => x.Value);
        var result = new Dictionary<string, string?>();
        var inBackend = false;
        foreach (var line in File.ReadAllLines(RepoFile("deployment", "docker-compose.yml")))
        {
            if (Regex.IsMatch(line, @"^  backend:\s*$")) { inBackend = true; continue; }
            if (inBackend && Regex.IsMatch(line, @"^  [A-Za-z]")) break;
            if (!inBackend || Regex.Match(line, @"^\s{6}(Plc__[A-Za-z_]+):\s*(.*?)\s*$") is not { Success: true } m) continue;
            result[m.Groups[1].Value.Replace("__", ":")] = Regex.Replace(m.Groups[2].Value, @"\$\{([A-Z0-9_]+)(?::-([^}]*))?\}", x =>
                env.TryGetValue(x.Groups[1].Value, out var v) && v.Length > 0 ? v : x.Groups[2].Value);
        }
        return result;
    }

    /// <summary>The application settings that ship in the image, overridden by the container environment.</summary>
    private static PlcRuntimeOptions Bind(params (string Name, string Value)[] dotEnv) =>
        new ConfigurationBuilder().AddJsonFile("api.appsettings.json").AddInMemoryCollection(Container(dotEnv)).Build().GetSection("Plc").Get<PlcRuntimeOptions>()!;

    private static (string, string)[] Keys(string allowList = "") => [("PLC_ALLOW_LIVE_CONNECTION", "true"), ("PLC_WRITE_ENABLED", "true"), ("PLC_WRITE_ALLOWLIST", allowList)];

    private static IoPointRef Point(string address, string signal = "Request_Ack", string station = "A1", PlcDataType type = PlcDataType.Bool, int? words = null) =>
        new(Guid.NewGuid(), "PLC-01", station, signal, PlcSignalDirection.SoftwareToPlc, type, address, words, type == PlcDataType.String ? "ASCII" : null, true, "Command");
    private static IoPointRef Input(string address) =>
        new(Guid.NewGuid(), "PLC-01", "A1", "PLC_MissionRequest", PlcSignalDirection.PlcToSoftware, PlcDataType.Int, address, null, null, false, "Command");

    [Fact]
    public void The_deployment_defaults_enable_no_write()
    {
        var o = Bind();
        Assert.False(o.AllowLiveConnection); Assert.False(o.Write.Enabled);
        Assert.Equal("READ_ONLY", WritePolicy.Evaluate(o, Point("M101")).Code);
        var example = File.ReadAllLines(RepoFile("deployment", ".env.example"));
        Assert.Contains("PLC_WRITE_ENABLED=false", example); Assert.Contains("PLC_ALLOW_LIVE_CONNECTION=false", example);
    }

    [Fact]
    public void CR125_with_both_keys_an_approved_point_is_written_without_any_declaration()
    {
        var o = Bind(Keys());
        Assert.Equal(PlcRuntimeMode.RealReadWrite, WritePolicy.EffectiveMode(o));
        Assert.True(WritePolicy.Evaluate(o, Point("M101")).Allowed);
        Assert.True(WritePolicy.Evaluate(o, Point("D1601", "Mission_Feedback", type: PlcDataType.Int), plcPoints: [Input("D1500")]).Allowed);
        Assert.Equal("WRITE_NOT_ALLOWED", WritePolicy.Evaluate(o, Point("M101") with { WriteAllowed = false }).Code);   // the Admin approval is still required
    }

    [Theory]
    [InlineData("")]
    [InlineData("PLC-01|A1|Request_Ack|M999")]
    [InlineData("garbage")]
    public void CR125_an_old_allow_list_line_in_the_env_file_is_ignored(string text)
    {
        var o = Bind(Keys(text));
        Assert.True(WritePolicy.Evaluate(o, Point("M101")).Allowed);
        Assert.True(WritePolicy.Evaluate(o, Point("D100", "Note", "A2", PlcDataType.String, 4)).Allowed);
    }

    [Theory]
    [InlineData("D1500")] [InlineData("D1501")]
    public void CR125_a_register_the_PLC_writes_is_never_written(string address)
    {
        var o = Bind(Keys());
        Assert.Equal(PlcWriteGuard.InputRegister, WritePolicy.Evaluate(o, Point(address, type: PlcDataType.Int), plcPoints: [Input("D1500"), Input("D1501")]).Code);
        Assert.Equal(PlcWriteGuard.InputRegister, WritePolicy.Evaluate(o, Point("D1499", "Note", "A2", PlcDataType.String, 3), plcPoints: [Input(address)]).Code);   // a string reaching into it
    }
}
