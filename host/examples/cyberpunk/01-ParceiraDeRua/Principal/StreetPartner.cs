// StreetPartner — a Judy aparece ao lado do jogador, cumprimenta e segue ele pela cidade.
//
// Precisa de world.spawn e npc.follow; npc.say é opcional. Depois de um hot reload, reaproveita a mesma parceira: o ID
// fica em ctx.State. Ao parar o projeto, o ModBridge tira do jogo tudo o que ele criou.
// Carregar outro save também tira ela do jogo: na checagem seguinte o projeto chama outra.

public sealed class StreetPartner : ModScript
{
    /// <summary>O registro do personagem no jogo. Troque por "Character.Panam", "Character.Jackie"...</summary>
    private const string Kind = "Character.Judy";

    private const string Name = "Judy";

    /// <summary>Mais longe que isto (viagem rápida, carro), ela reaparece ao lado do jogador.</summary>
    private const double LostAt = 40;

    private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(3);

    private string? _partner;

    public override Task OnStart(ScriptContext ctx)
    {
        _partner = ctx.State.Get<string?>("parceira", null);
        return Task.CompletedTask;
    }

    public override async Task OnTick(ScriptContext ctx)
    {
        var caps = ctx.Session.Capabilities;
        if (!ctx.Time.Every("conferir", CheckEvery) || !caps.Has(CapabilityNames.WorldSpawn))
        {
            return;
        }

        var ct = ctx.CancellationToken;
        try
        {
            var player = await ctx.Session.Player.GetLocalAsync(ct);
            if (_partner is not null && await ctx.Session.Npcs.TryGetAsync(_partner, ct) is { } partner)
            {
                if (partner.DistanceTo(player) <= LostAt)
                {
                    return;
                }

                // O jogador foi longe demais para ela alcançar a pé: sai de lá e volta aqui.
                await ctx.Session.World.DespawnAsync(_partner, ct);
            }

            await CallAsync(ctx, player, ct);
        }
        catch (ModBridgeException ex)
        {
            // Menu aberto, cena, carregando: o jogo recusa e diz por quê. Tenta de novo na próxima checagem.
            ctx.Log.Debug($"{Name} espera: {ex.Message}");
        }
    }

    private async Task CallAsync(ScriptContext ctx, EntityState player, CancellationToken ct)
    {
        if (player.Position is not { } at)
        {
            return;
        }

        // Dois metros para o lado do jogador. No Cyberpunk o eixo vertical é o Z.
        var partner = await ctx.Session.World.SpawnEntityAsync(Kind, at + new Vec3(2, 0, 0), Name, ct: ct);
        _partner = partner.Id;
        ctx.State.Set("parceira", partner.Id);
        ctx.Log.Info($"{Name} chegou: {partner.Id}");

        var caps = ctx.Session.Capabilities;
        if (caps.Has(CapabilityNames.NpcFollow))
        {
            await ctx.Session.Npcs.FollowAsync(partner.Id, player.Id, minDistance: 2, ct: ct);
        }

        if (caps.Has(CapabilityNames.NpcSay))
        {
            await ctx.Session.Npcs.SayAsync(partner.Id, "Oi, V. Bora dar uma volta?", ct: ct);
        }
    }
}
