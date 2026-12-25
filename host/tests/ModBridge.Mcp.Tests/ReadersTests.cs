using System.Text.Json.Nodes;
using ModBridge.Memory;
using ModBridge.Scripting;
using Xunit;

namespace ModBridge.Mcp.Tests;

/// <summary><c>ler_memoria</c> e <c>resumo_aprendizado</c>: só leitura, tolerantes ao que não existe ou está estragado.</summary>
public sealed class ReadersTests
{
    [Fact]
    public async Task LerMemoria_WithoutData_SaysSo_AndCreatesNothing()
    {
        using var project = new TempProject();
        await using var server = project.Server();

        var (isError, result) = await McpTest.CallAsync(server.Protocol, "ler_memoria");

        Assert.False(isError, result.ToJsonString());
        Assert.Empty(Assert.IsType<JsonArray>(result["memorias"]));
        Assert.NotNull(result["mensagem"]);
        Assert.False(Directory.Exists(Path.Combine(project.Root, ".state", MemoryOptions.DefaultFolderName)));
    }

    [Fact]
    public async Task LerMemoria_ListsAndReadsOneCharacter()
    {
        using var project = new TempProject();
        var options = ScriptProject.Load(project.Root).CreateMemoryOptions();
        await using (var store = new MemoryStore(options))
        {
            var lia = store.Get("Lia", "mundo-teste");
            lia.SetFact("cor", "azul");
            lia.Remember("Ganhou uma flor do jogador.", kind: "presente", about: ["Ana"]);
            lia.Adjust("Ana", 0.5, "deu uma flor");
            await store.FlushAsync(McpTest.Ct);
        }

        await using var server = project.Server();
        var (listError, list) = await McpTest.CallAsync(server.Protocol, "ler_memoria");
        Assert.False(listError, list.ToJsonString());
        Assert.Equal(1, list["total"]?.GetValue<int>());
        var entry = Assert.IsType<JsonObject>(Assert.IsType<JsonArray>(list["memorias"])[0]);
        Assert.Equal("Lia", entry["nome"]?.GetValue<string>());
        Assert.Equal("mundo-teste", entry["mundo"]?.GetValue<string>());
        Assert.Equal(1, entry["episodios"]?.GetValue<int>());

        var (oneError, one) = await McpTest.CallAsync(server.Protocol, "ler_memoria", new JsonObject { ["personagem"] = "lia" });
        Assert.False(oneError, one.ToJsonString());
        Assert.True(one["encontrada"]?.GetValue<bool>());
        Assert.Equal("azul", one["fatos"]?["cor"]?.GetValue<string>());
        Assert.Equal("Ganhou uma flor do jogador.", one["episodios"]?[0]?["texto"]?.GetValue<string>());
        Assert.Equal("presente", one["episodios"]?[0]?["tipo"]?.GetValue<string>());
        Assert.Equal("Ana", one["relacoes"]?[0]?["quem"]?.GetValue<string>());

        var (_, missing) = await McpTest.CallAsync(server.Protocol, "ler_memoria", new JsonObject { ["personagem"] = "Zé" });
        Assert.False(missing["encontrada"]?.GetValue<bool>());
        Assert.Contains("Lia", McpTest.Strings(missing["personagens"]));
    }

    [Fact]
    public async Task ResumoAprendizado_WithoutData_SaysSo()
    {
        using var project = new TempProject();
        await using var server = project.Server();

        var (isError, result) = await McpTest.CallAsync(server.Protocol, "resumo_aprendizado");

        Assert.False(isError, result.ToJsonString());
        Assert.Empty(Assert.IsType<JsonArray>(result["reflexos"]));
        Assert.NotNull(result["mensagem"]);
    }

    [Fact]
    public async Task ResumoAprendizado_ReadsJsonStoreTolerantly()
    {
        using var project = new TempProject();
        project.Write(".state/aprendizado/parceiro-combate/reflexo.txt", "parceiro-combate");
        project.Write(".state/aprendizado/parceiro-combate/modelo.json", """
            {
              "format": "linear-v1",
              "bias": { "recuar": { "w": 0.5, "n": 3 }, "nada": { "w": 0, "n": 1 } },
              "weights": {
                "ameaca_tipo=creeper": { "recuar": { "w": 2.5, "n": 10 }, "atacar": { "w": -1.25, "n": 4 } },
                "noite": { "fugir": { "w": 0.3, "n": 2 } }
              }
            }
            """);
        project.Write(".state/aprendizado/parceiro-combate/estatisticas.json", """
            { "decisoes": 3, "recompensaMedia": 0.75, "porMinuto": [1, 2, 3] }
            """);
        project.Write(".state/aprendizado/parceiro-combate/definicao.json", "{ isto está estragado");
        project.Write(".state/aprendizado/parceiro-combate/historico.jsonl", """
            {"id":"d1","acao":"recuar","nivel":1,"total":1.5,"caracteristicas":["ameaca_tipo=creeper"]}
            {"id":"d2","acao":"atacar","nivel":2,"total":-2}

            {"id":"d3","acao":"recuar","nivel":1,"total":0.5}
            """);
        project.Write(".state/aprendizado/parceiro-combate/pontos/20261220-120000-abc123.json", "{}");
        await using var server = project.Server();

        var (listError, list) = await McpTest.CallAsync(server.Protocol, "resumo_aprendizado");
        Assert.False(listError, list.ToJsonString());
        var reflex = Assert.IsType<JsonObject>(Assert.IsType<JsonArray>(list["reflexos"])[0]);
        Assert.Equal("parceiro-combate", reflex["nome"]?.GetValue<string>());
        Assert.Equal("json", reflex["formato"]?.GetValue<string>());
        Assert.Equal(3, reflex["decisoes"]?.GetValue<long>());
        Assert.Equal("recuar", reflex["pesosMaisFortes"]?[0]?["acao"]?.GetValue<string>());
        Assert.Equal(2.5, reflex["pesosMaisFortes"]?[0]?["peso"]?.GetValue<double>());
        Assert.Equal(0.75, reflex["estatisticas"]?["recompensaMedia"]?.GetValue<double>());
        Assert.Contains("definicao.json", reflex["erro"]?.GetValue<string>(), StringComparison.Ordinal);

        var (detailError, detail) = await McpTest.CallAsync(server.Protocol, "resumo_aprendizado", new JsonObject
        {
            ["reflexo"] = "PARCEIRO-COMBATE",
            ["maximo_pesos"] = 2,
        });
        Assert.False(detailError, detail.ToJsonString());
        Assert.True(detail["encontrado"]?.GetValue<bool>());
        Assert.Equal(2, Assert.IsType<JsonArray>(detail["pesosMaisFortes"]).Count);
        Assert.Equal(0.5, detail["vies"]?["recuar"]?.GetValue<double>());
        var decisions = Assert.IsType<JsonArray>(detail["ultimasDecisoes"]);
        Assert.Equal(3, decisions.Count);
        Assert.Equal("d3", decisions[2]?["id"]?.GetValue<string>());
        Assert.Null(decisions[0]?["caracteristicas"]); // listas ficam de fora (resposta curta)
        Assert.Equal(1, detail["pontosDeRestauracao"]?.GetValue<int>());

        var (_, unknown) = await McpTest.CallAsync(server.Protocol, "resumo_aprendizado", new JsonObject { ["reflexo"] = "outro" });
        Assert.False(unknown["encontrado"]?.GetValue<bool>());
        Assert.Contains("parceiro-combate", McpTest.Strings(unknown["reflexos"]));
    }
}
