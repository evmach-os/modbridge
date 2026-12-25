// CallLia — chama a companheira Lia e faz ela seguir o jogador; quem pensa por ela é o cérebro (Cerebros/Lia.cs).
//
// Precisa de companion.spawn (e companion.control para seguir). Depois de um hot reload, reaproveita a mesma Lia: o
// ID fica em ctx.State e vai para LiaState (Compartilhado/), onde o cérebro lê. O cérebro só começa depois do
// OnStart dos outros componentes, então a Lia já existe no primeiro ciclo. Ao parar o projeto, ela vai embora.
//
// Memória: o nome do jogador vai para LiaState (é por ele que a memória o reconhece) e, na primeira carga (não a cada
// hot reload), conta um encontro (Met) — a Lia sabe quantas vezes vocês já jogaram juntos neste mundo.

public sealed class CallLia : ModScript
{
    private string? _liaId;

    public override async Task OnStart(ScriptContext ctx)
    {
        var caps = ctx.Session.Capabilities;
        if (!caps.Has(CapabilityNames.CompanionSpawn))
        {
            ctx.Log.Warn("a sessão não tem companion.spawn: não há companheira (o cérebro fica parado).");
            return;
        }

        var ct = ctx.CancellationToken;
        var savedId = ctx.State.Get<string?>("lia", null);
        var existing = await ctx.Session.Companions.ListAsync(ct);
        var lia = existing.FirstOrDefault(c => c.Id == savedId) ?? existing.FirstOrDefault(c => c.Name == LiaState.Name);
        if (lia is null)
        {
            lia = await ctx.Session.Companions.SpawnAsync(name: LiaState.Name, ct: ct);
            ctx.Log.Info($"{LiaState.Name} chegou: {lia.Describe()}");
        }

        _liaId = lia.Id;
        ctx.State.Set("lia", lia.Id);
        LiaState.Id = lia.Id;

        if (caps.Has(CapabilityNames.PlayerQuery))
        {
            try
            {
                var player = await ctx.Session.Player.GetLocalAsync(ct);
                LiaState.OwnerName = string.IsNullOrWhiteSpace(player.Name) ? null : player.Name.Trim();
            }
            catch (ModBridgeException ex)
            {
                ctx.Log.Debug($"sem o nome do jogador agora ({ex.Message}): a memória o chama de \"o jogador\".");
            }
        }

        var memory = LiaState.Memory(ctx);
        var owner = LiaState.Owner;
        var meetings = ctx.Version == 1 ? memory.Met(owner).Meetings : memory.About(owner).Meetings;
        ctx.Log.Info($"memória da Lia em \"{memory.World}\": {memory.EpisodeCount} lembranças, {memory.Facts.Count} fatos, "
                     + $"{meetings}º encontro com {owner}.");

        if (caps.Has(CapabilityNames.CompanionControl))
        {
            // Seguir o dono é um comando do próprio jogo; a IA pode mudar isso com as ferramentas (parar, andar_ate...).
            await ctx.Session.Companions.FollowAsync(lia.Id, ct: ct);
        }

        ctx.Log.Info("escreva no chat ou interaja com a Lia (no mock: ação acordar-lia ou Player.UseItem olhando para ela).");
    }

    public override async Task OnStop(ScriptContext ctx)
    {
        // Numa recarga a Lia fica no mundo e a versão nova reaproveita (o ID está no estado).
        if (ctx.StopReason != ScriptStopReason.Shutdown || _liaId is null)
        {
            return;
        }

        LiaState.Id = null;
        try
        {
            await ctx.Session.Companions.DespawnAsync(_liaId, ctx.CancellationToken);
            ctx.State.Remove("lia");
        }
        catch (Exception ex) when (ex is ModBridgeException or OperationCanceledException)
        {
            ctx.Log.Debug($"não deu para dispensar a Lia: {ex.Message}");
        }
    }
}
