using ModBridge.Scripting;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>Mods já compilados em disco (<see cref="ScriptCompileCache"/>).</summary>
public sealed class ScriptCompileCacheTests
{
    private static ScriptSourceFile[] Files(string body) => [new("C:/x/A.cs", $"public sealed class A : ModScript {{ {body} }}")];

    [Fact]
    public void Projeto_feito_ate_a_v0_9_com_os_nomes_antigos_do_aprendizado_continua_compilando()
    {
        ScriptSourceFile old = new("C:/x/R.cs", """
            using ModBridge.Scripting.Minecraft;

            [Reflex("luta")]
            public sealed class R : MinecraftCompanionReflex
            {
                protected override void Adjust(ReflexBuilder<CompanionSense> r, ScriptContext ctx)
                {
                    r.Perception(MinecraftLearning.CombatPerception);
                    r.Impacts(MinecraftLearning.CompanionImpacts);
                    r.Prior(CombatFeatures.ThreatCategory + "=" + MobKinds.Hostil, CombatActions.Attack, MinecraftLearning.CriticalHealth);
                }
            }
            """);
        var compiled = new ScriptCompiler().CompileFiles([old]);
        Assert.True(compiled.Success, string.Join('\n', compiled.Diagnostics));
    }

    [Fact]
    public void Mesmo_codigo_nao_compila_de_novo_e_codigo_diferente_compila()
    {
        var folder = TestUtil.NewTempDirectory("compilados");
        try
        {
            var first = new ScriptCompiler(cacheDirectory: folder).CompileFiles(Files("int a = 1;"));
            var again = new ScriptCompiler(cacheDirectory: folder).CompileFiles(Files("int a = 1;"));

            Assert.True(first.Success);
            Assert.Equal(first.AssemblyName, again.AssemblyName); // o nome é único por compilação: igual = veio do disco
            Assert.Equal(first.PeImage, again.PeImage);
            Assert.Equal(first.PdbImage, again.PdbImage);
            Assert.Equal(first.Diagnostics, again.Diagnostics); // os avisos continuam aparecendo
            Assert.NotEmpty(again.Diagnostics);
            Assert.Equal(first.TypeLocations["A"], again.TypeLocations["A"]);

            Assert.NotEqual(first.AssemblyName, new ScriptCompiler(cacheDirectory: folder).CompileFiles(Files("int a = 2;")).AssemblyName);
            Assert.NotEqual(first.AssemblyName, new ScriptCompiler().CompileFiles(Files("int a = 1;")).AssemblyName);
        }
        finally
        {
            TestUtil.TryDelete(folder);
        }
    }

    [Fact]
    public void Arquivo_estragado_e_erro_de_compilacao_nao_valem()
    {
        var folder = TestUtil.NewTempDirectory("compilados");
        try
        {
            var compiler = new ScriptCompiler(cacheDirectory: folder);
            Assert.False(compiler.CompileFiles(Files("erro")).Success);
            Assert.Empty(Directory.GetFiles(folder));

            var first = compiler.CompileFiles(Files(""));
            var file = Assert.Single(Directory.GetFiles(folder));
            var bytes = File.ReadAllBytes(file);
            bytes[^10] ^= 0xFF;
            File.WriteAllBytes(file, bytes);

            var again = compiler.CompileFiles(Files(""));
            Assert.True(again.Success);
            Assert.NotEqual(first.AssemblyName, again.AssemblyName);
        }
        finally
        {
            TestUtil.TryDelete(folder);
        }
    }
}
