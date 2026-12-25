// CompactMemory — ação assíncrona "resumir-memoria": junta as lembranças antigas num RESUMO, agora (CompactAsync).
//
// A memória faz isso sozinha quando passa de "maxEpisodes" (manifesto), em segundo plano: com a IA ativa, os episódios
// mais velhos viram um resumo curto escrito pelo motor-llm (junto com o resumo anterior) e só os mais novos ficam
// inteiros; o resumo entra no Describe — ou seja, no que a IA vê. Sem o motor, não há resumo: os episódios mais velhos
// e menos importantes são cortados. Esta ação força a compactação para ver o resultado no log (com poucas lembranças,
// pode não haver o que juntar).

[Action("resumir-memoria", Description = "Junta as lembranças antigas num resumo feito pela IA (normalmente automático, ao passar de maxEpisodes).", Concurrency = ActionConcurrency.Skip)]
public sealed class CompactMemory : IAsyncAction
{
    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        foreach (var memory in new[] { Memories.Owner(ctx), Memories.World(ctx) })
        {
            var before = memory.EpisodeCount;
            await memory.CompactAsync(ct);
            ctx.Log.Info($"memória \"{memory.Name}\" ({(memory.IsGlobal ? "global" : memory.World)}): {before} → {memory.EpisodeCount} lembranças; "
                + $"resumo: {memory.Summary ?? "(nenhum ainda)"}");
        }
    }
}
