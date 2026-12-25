# Memória de personagem

Dá a um personagem (companheiro, NPC, o próprio mod) uma memória que dura entre execuções: fatos, lembranças
(episódios), relações com cada pessoa e um resumo das lembranças antigas. Ela é gravada sozinha no projeto.

## Quando usar

- O personagem precisa lembrar de algo na próxima vez que o jogo abrir: quem já conheceu, presentes, combinados,
  lugares marcados, quantas vezes algo aconteceu, o que acha de cada jogador.
- Não use para estado técnico do script (IDs de entidades, marcos de uma sequência): isso vai em `ctx.State`. A memória
  é o que o **personagem** sabe.

## Passos

1. Abra a memória pelo nome, sempre que precisar (é barato e devolve a mesma instância, inclusive depois do hot reload):
   `ctx.Memory("Lia")` vale para o **mundo atual** (o save ou o servidor); `ctx.Memory("Lia", global: true)` vale para
   todos os mundos. Use global para o que é do personagem (nome, amizade, gostos) e por mundo para o que só faz sentido
   num save (onde fica a casa). Não guarde a memória num campo.
2. Escolha o tipo de dado:
   - **Fatos** (consulta direta: contadores, coordenadas, preferências): `SetFact("chave", valor)`,
     `GetFact("chave", reserva)`, `HasFact`, `RemoveFact`. O valor vira JSON na hora (números, textos, listas, records
     simples, `Vec3`; nunca objetos vivos do SDK).
   - **Lembranças** (o que aconteceu): `Remember("frase curta e completa", kind: "presente", about: ["Steve"],
     importance: 0.8)`; buscar com `Recall("bolo")`, `Recall(about: "Steve")`, `Recent(5)`; `Forget(id)`.
   - **Relações**: `Met("Steve")` (encontros + 1), `Adjust("Steve", +0.1, "me ajudou")` (afinidade de -1 a 1; o
     motivo vira nota), `About("Steve")` (lê sem criar nada).
   - **Para a IA**: `Describe(about: quem, query: fala)` (texto pronto para o contexto); com o `ctx.Ai()`,
     `.WithMemory(memoria, about: quem)` e `GameToolset.Empty(ctx.Session).WithMemory(memoria)` (a IA anota sozinha).
3. Opcional: ajuste a seção `"memory"` do `modbridge.project.json` (formato, gravação automática, limite de
   lembranças). Sem ela: JSON, 3 s, 300 lembranças.
4. Onde fica gravado: `.state/memoria/<mundo>/<nome>.json` (JSON; o mundo das globais é `_global`) ou
   `.state/memoria.db` (SQLite). Num projeto vinculado a um nativo, na pasta de dados do ModBridge
   (`nativos/<id>/.state/memoria`), não no projeto. `.state/` é local (o `.gitignore` de um projeto novo já o ignora).

## Arquivo-modelo

Trecho do `modbridge.project.json` (opcional):

```json
"memory": {
  "storage": "json",
  "autosaveSeconds": 3,
  "maxEpisodes": 300
}
```

`Eventos/companion.interact/LembrarVisita.cs`

```csharp
// LembrarVisita — o jogador clicou no companheiro: ele lembra de quem veio, quantas vezes, e gosta um pouco mais.
// companion.interact (capacidade events.companion): e.SourceId = o jogador; e.TargetId = o companheiro.
// A memória "Lia" deste mundo fica em .state/memoria/<mundo>/lia.json e volta na próxima execução.

[OnEvent("companion.interact")]
public sealed class LembrarVisita : IEventHandler
{
    private const string Personagem = "Lia";

    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var memoria = ctx.Memory(Personagem);            // global: true = a mesma em todos os mundos
        var quem = await NomeDeAsync(ctx, e.SourceId);

        var relacao = memoria.Met(quem);                 // encontros + 1
        if (relacao.Meetings == 1)
        {
            memoria.Remember($"Conheci {quem}.", kind: "encontro", about: [quem], importance: 0.8);
        }

        memoria.SetFact("visitas", memoria.GetFact("visitas", 0) + 1);
        memoria.Adjust(quem, +0.05, "veio falar comigo");
        ctx.Log.Info($"{Personagem} sobre {quem}: {relacao.Meetings} encontro(s), "
            + $"afinidade {memoria.About(quem).Affinity:+0.00;-0.00;0}, {memoria.EpisodeCount} lembrança(s).");

        if (string.IsNullOrEmpty(e.TargetId) || !ctx.Session.Capabilities.Has(CapabilityNames.CompanionControl))
        {
            return;
        }

        var fala = relacao.Meetings == 1 ? $"Prazer, {quem}!" : $"De novo por aqui, {quem}? Já é a {relacao.Meetings}ª vez.";
        try
        {
            await ctx.Session.Companions.SayAsync(e.TargetId, fala, ct: ctx.CancellationToken);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"{Personagem} não conseguiu falar: {ex.Message}");
        }
    }

    // O nome do jogador (a memória fica legível); sem player.query ou se o jogo recusar, o ID.
    private static async Task<string> NomeDeAsync(ScriptContext ctx, string id)
    {
        if (string.IsNullOrEmpty(id) || !ctx.Session.Capabilities.Has(CapabilityNames.PlayerQuery))
        {
            return string.IsNullOrEmpty(id) ? "alguém" : id;
        }

        try
        {
            var jogador = await ctx.Session.Player.GetAsync(id, ctx.CancellationToken);
            return string.IsNullOrWhiteSpace(jogador.Name) ? id : jogador.Name.Trim();
        }
        catch (ModBridgeException)
        {
            return id;
        }
    }
}
```

## Armadilhas

- Não chame `Remember` a cada tick: anote acontecimentos (um encontro, um presente, uma briga), não o estado contínuo.
  Passou de `maxEpisodes`, a memória compacta (com a IA, as antigas viram resumo; sem ela, saem as velhas e menos
  importantes). Use `importance: 1` para o que não pode ser esquecido.
- Nomes de personagem e de pessoas não diferenciam maiúsculas (`"Steve"` = `"steve"`). Dois NPCs com o mesmo nome
  dividiriam a memória: inclua algo único no nome (ex.: `$"{nome} ({id})"`).
- `SetFact` lança `ArgumentException` se o valor não vira JSON (delegates, objetos do SDK vivos).
- A memória por mundo depende de o jogo informar o mundo; sem isso ela usa `<jogo>-padrao` (aviso uma vez no log).
- Trocar `"storage"` de `json` para `sqlite` não converte as memórias antigas (elas ficam onde estavam).
- Não edite os arquivos de `.state/memoria/` com o projeto rodando: a próxima gravação sobrescreve.

## Como conferir

1. `verificar_projeto`: sem erros.
2. `rodar_projeto` com `mock = true` e depois `ler_memoria("Lia")`: a memória só aparece depois da primeira mudança
   (abrir e só ler não cria arquivo).
3. No jogo: clique no companheiro (ou provoque o seu evento), espere alguns segundos (gravação automática) e chame
   `ler_memoria("Lia")`: fato `visitas`, a relação com o jogador (encontros, afinidade) e a lembrança `Conheci ...`.
4. Pare e rode de novo: `ler_logs` deve mostrar o número de encontros continuando de onde parou. O Studio mostra o mesmo
   no painel IA → Memória. Mais em [testar-projeto.md](testar-projeto.md).
