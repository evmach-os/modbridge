// SaveMemory — ação assíncrona "salvar-memoria": grava as duas memórias agora (SaveAsync).
//
// Normalmente não precisa: a memória grava sozinha alguns segundos depois de cada mudança ("autosaveSeconds" do
// manifesto, agrupando várias), ao parar e a cada hot reload. Serve para gravar na hora antes de abrir o arquivo —
// para ler ou editar, de preferência com o projeto parado (o que estiver na memória do projeto rodando sobrescreve):
//   JSON   → <projeto>/.state/memoria/_global/Assistente.json (global) e .state/memoria/<mundo>/Assistente.json
//            (deste mundo: "vrchat-padrao" no VRChat, "mock-world" no mock);
//   SQLite → <projeto>/.state/memoria.db (tudo num arquivo; "storage": "sqlite" no manifesto).

[Action("salvar-memoria", Description = "Grava a memória do assistente agora (normalmente ela grava sozinha).")]
public sealed class SaveMemory : IAsyncAction
{
    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        await Diary.SaveAsync(ctx, ct);
        var owner = Memories.Owner(ctx);
        var world = Memories.World(ctx);
        ctx.Log.Info($"memória gravada — global: {owner.Facts.Count} fatos, {owner.EpisodeCount} lembranças, "
            + $"{owner.Relationships.Count} relação(ões); \"{world.World}\": {world.Facts.Count} fatos, {world.EpisodeCount} lembranças.");
    }
}
