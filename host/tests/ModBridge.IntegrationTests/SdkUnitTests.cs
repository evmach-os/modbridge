using ModBridge.Protocol.V1;
using ModBridge.Scripting;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>Testes de unidade do SDK e do scripting que não precisam do bridge.</summary>
public sealed class SdkUnitTests
{
    [Fact]
    public void ControlAddress_ParsesFormats()
    {
        Assert.Equal(ControlTransport.Pipe, ControlAddress.Parse("pipe://modbridge-control").Transport);
        Assert.Equal("modbridge-control", ControlAddress.Parse("pipe://modbridge-control").PipeName);
        Assert.Equal("abc", ControlAddress.Parse(@"\\.\pipe\abc").PipeName);

        var tcp = ControlAddress.Parse("tcp://127.0.0.1:47900");
        Assert.Equal(ControlTransport.Tcp, tcp.Transport);
        Assert.Equal("127.0.0.1", tcp.Host);
        Assert.Equal(47900, tcp.Port);
        Assert.Equal("tcp://127.0.0.1:47900", ControlAddress.Parse("127.0.0.1:47900").ToString());
        Assert.False(ControlAddress.TryParse("tcp://semporta", out _));
        Assert.False(ControlAddress.TryParse("", out _));
    }

    [Fact]
    public void EventTypes_MatchWildcards()
    {
        Assert.True(EventTypes.Matches("entity.died", "entity.*"));
        Assert.True(EventTypes.Matches("entity.died", "*"));
        Assert.True(EventTypes.Matches("entity.died", "entity.died"));
        Assert.False(EventTypes.Matches("sound.played", "entity.*"));
    }

    [Fact]
    public void Vec3_Helpers()
    {
        var a = new Vec3(1, 2, 3);
        var b = new Vec3(4, 6, 3);

        Assert.Equal(5, a.DistanceTo(b), 6);
        Assert.Equal(new Vec3(5, 8, 6), a + b);
        Assert.Equal(new Vec3(3, 4, 0), b - a);
        Assert.Equal(new Vec3(2.5, 4, 3), Vec3.Lerp(a, b, 0.5));
        Assert.Equal(1, (b - a).Normalized().Length, 6);
        Assert.Equal(double.PositiveInfinity, a.DistanceTo(null));
    }

    [Fact]
    public void Value_RoundTripsDotNetObjects()
    {
        Assert.Equal(42L, Value.From(42).AsLong());
        Assert.Equal(1.5, Value.From(1.5f).AsDouble());
        Assert.Equal("x", Value.From("x").AsString());
        Assert.True(Value.From(true).AsBool());
        Assert.Equal(new Vec3(1, 2, 3), Value.From(new Vec3(1, 2, 3)).AsVec3());
        Assert.Equal(new[] { "a", "b" }, Value.From(new[] { "a", "b" }).AsStringList().ToArray());

        var map = Value.From(new Dictionary<string, object?> { ["x"] = 1, ["y"] = 2.0, ["z"] = 3 });
        Assert.Equal(new Vec3(1, 2, 3), map.AsVec3());
    }

    [Fact]
    public void EntityState_Tags()
    {
        var npc = new EntityState { Ref = new EntityRef { Id = "n1" }, Position = new Vec3(0, 0, 0) };
        npc.Tags.Add(EntityTags.Npc);
        var player = new EntityState { Ref = new EntityRef { Id = "p1" }, Position = new Vec3(3, 4, 0) };
        player.Tags.Add(EntityTags.Player);
        player.Tags.Add(EntityTags.Local);

        Assert.True(npc.IsNpc);
        Assert.False(npc.IsPlayer);
        Assert.True(player.IsPlayer && player.IsLocal);
        Assert.Equal("n1", npc.Id);
        Assert.Equal(5, npc.DistanceTo(player), 6);
    }

    [Fact]
    public void ScriptState_SurvivesJsonRoundTrip()
    {
        var state = new ScriptState();
        state.Set("count", 3);
        state.Set("name", "guarda");
        state.Set("home", new Vec3(1, 2, 3));
        state.Set("points", new List<double> { 1, 2, 3 });
        state.Increment("count", 2);

        var copy = ScriptState.FromJson(state.ToJson());

        Assert.Equal(5, copy.Get("count", 0));
        Assert.Equal(5L, copy.Get<long>("count"));
        Assert.Equal("guarda", copy.Get<string?>("name", null));
        Assert.Equal(new Vec3(1, 2, 3), copy.Get<Vec3?>("home", null));
        Assert.Equal(new List<double> { 1, 2, 3 }, copy.Get<List<double>>("points", new List<double>()));
        Assert.Equal("padrão", copy.Get("faltando", "padrão"));
        Assert.True(copy.ContainsKey("home"));
    }

    [Fact]
    public void ScriptState_RejectsNonSerializable()
    {
        var state = new ScriptState();
        Assert.Throws<ArgumentException>(() => state.Set("acao", new NotSerializable()));
    }

    [Fact]
    public void ScriptCompiler_ReportsLineAndColumn()
    {
        var compiler = new ScriptCompiler();
        var result = compiler.Compile(new ScriptSourceFile(
            "Quebrado.cs",
            """
            public sealed class Quebrado : IModScript
            {
                public Task OnTick(ScriptContext ctx)
                {
                    naoExiste();
                    return Task.CompletedTask;
                }
            }
            """));

        Assert.False(result.Success);
        var error = Assert.Single(result.Diagnostics, d => d.Severity == ScriptDiagnosticSeverity.Error);
        Assert.Equal("CS0103", error.Id);
        Assert.Equal(5, error.Line);
        Assert.Equal(9, error.Column);
        Assert.Contains("Quebrado.cs(5,9): error CS0103", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ScriptCompiler_CompilesValidScript()
    {
        var compiler = new ScriptCompiler();
        var result = compiler.Compile(new ScriptSourceFile(
            "Ok.cs",
            """
            using ModBridge.Scripting;

            public sealed class Ok : IModScript
            {
                public Task OnStart(ScriptContext ctx)
                {
                    ctx.Log.Info($"ok {ctx.Session.Id} {new Vec3(1, 2, 3).Format()}");
                    return Task.CompletedTask;
                }
            }
            """));

        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        Assert.NotNull(result.PeImage);
    }

    private sealed class NotSerializable
    {
        public Action Callback { get; } = () => { };

        public IntPtr Handle { get; } = IntPtr.Zero;
    }
}
