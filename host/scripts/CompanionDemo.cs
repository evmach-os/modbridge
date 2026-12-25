// CompanionDemo — o companheiro "player 2".
//
// - Cria (ou reaproveita, depois de um hot reload) um companheiro chamado "Player 2" e faz ele seguir o jogador.
// - Reage a companion.interact (clique no companheiro): fala algo e, alternando, toca uma animação ou entrega
//   o item que estiver na mão.
// - A cada 5 s confere se o companheiro ainda existe (recria se sumiu) e loga a distância até o jogador.
// - Ao encerrar o host (não numa recarga), remove o companheiro.

using ModBridge.Protocol.V1;
using ModBridge.Scripting;
using ModBridge.Sdk;

public sealed class CompanionDemo : IModScript
{
    private const string CompanionName = "Player 2";
    private const string FollowSlot = "seguir";

    private string? _companionId;

    public async Task OnStart(ScriptContext ctx)
    {
        ctx.Log.Info($"CompanionDemo v{ctx.Version}; interações até agora: {ctx.State.Get("interactions", 0L)}.");
        if (!ctx.Session.Capabilities.Has(CapabilityNames.CompanionSpawn))
        {
            ctx.Log.Warn("a sessão não tem companion.spawn; nada para fazer.");
            return;
        }

        await EnsureCompanionAsync(ctx);
    }

    public async Task OnTick(ScriptContext ctx)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.CompanionSpawn) || !ctx.Time.Every("status", TimeSpan.FromSeconds(5)))
        {
            return;
        }

        var companion = _companionId is null ? null : await ctx.Session.Companions.TryGetAsync(_companionId, ctx.CancellationToken);
        if (companion is null)
        {
            ctx.Log.Warn("o companheiro sumiu; criando outro.");
            await EnsureCompanionAsync(ctx);
            return;
        }

        if (ctx.Session.Capabilities.Has(CapabilityNames.PlayerQuery))
        {
            var me = await ctx.Session.Player.GetLocalAsync(ctx.CancellationToken);
            var distance = companion.DistanceTo(me);
            var last = ctx.State.Get("last_distance", -1.0);
            if (Math.Abs(distance - last) > 1.0)
            {
                ctx.Log.Info($"{CompanionName} está a {distance:0.0} m do jogador.");
                ctx.State.Set("last_distance", distance);
            }
        }
    }

    public async Task OnEvent(ScriptContext ctx, GameEvent e)
    {
        if (_companionId is null || !e.Is(EventTypes.CompanionInteract) || e.TargetId != _companionId)
        {
            return;
        }

        var n = ctx.State.Increment("interactions");
        var sneaking = e.GetBool("sneaking") ?? false;
        ctx.Log.Info($"interação #{n} de {e.SourceId} (mão: {e.GetString("hand") ?? "?"}, item: {e.GetString("item") ?? "-"}, agachado: {sneaking}).");
        if (!ctx.Session.Capabilities.Has(CapabilityNames.CompanionControl))
        {
            return;
        }

        var companions = ctx.Session.Companions;
        var ct = ctx.CancellationToken;
        try
        {
            if (!string.IsNullOrEmpty(e.SourceId))
            {
                await companions.LookAtEntityAsync(_companionId, e.SourceId, ct);
            }

            await companions.SayAsync(_companionId, n == 1 ? "Oi! Eu sou o Player 2." : $"Você já falou comigo {n} vezes!", ct: ct);
            if (sneaking || n % 2 == 0)
            {
                await companions.PlayAnimationAsync(_companionId, "wave", duration: TimeSpan.FromSeconds(2), ct: ct);
            }
            else
            {
                // Entrega o que estiver na mão (item vazio = o da mão; count 0 = a pilha toda).
                await companions.GiveAsync(_companionId, targetId: e.SourceId, ct: ct);
            }
        }
        catch (ModBridgeException ex)
        {
            // Ex.: mão vazia ou animação inexistente neste jogo: não é erro do script.
            ctx.Log.Warn($"o companheiro não conseguiu responder: {ex.Message}");
        }
    }

    public async Task OnStop(ScriptContext ctx)
    {
        // Na recarga, o companheiro fica no mundo e a versão nova reaproveita (o ID está no estado).
        if (ctx.StopReason != ScriptStopReason.Shutdown || _companionId is null)
        {
            return;
        }

        try
        {
            await ctx.Session.Companions.DespawnAsync(_companionId, ctx.CancellationToken);
            ctx.State.Remove("companion_id");
            ctx.Log.Info($"{CompanionName} removido.");
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"não deu para remover o companheiro: {ex.Message}");
        }
    }

    private async Task EnsureCompanionAsync(ScriptContext ctx)
    {
        var ct = ctx.CancellationToken;
        var saved = ctx.State.Get<string?>("companion_id", null);
        var existing = await ctx.Session.Companions.ListAsync(ct);
        var companion = existing.FirstOrDefault(c => c.Id == saved)
                        ?? existing.FirstOrDefault(c => c.Name == CompanionName);
        if (companion is null)
        {
            companion = await ctx.Session.Companions.SpawnAsync(name: CompanionName, ct: ct);
            ctx.Log.Info($"{CompanionName} criado: {companion.Describe()}");
        }
        else
        {
            ctx.Log.Info($"{CompanionName} reaproveitado: {companion.Describe()}");
        }

        _companionId = companion.Id;
        ctx.State.Set("companion_id", companion.Id);

        if (ctx.Session.Capabilities.Has(CapabilityNames.CompanionControl))
        {
            ctx.Commands.Run(ctx.Commands.FollowPlayer(companion.Id, minDistance: 2, maxDistance: 10), FollowSlot);
        }
    }
}
