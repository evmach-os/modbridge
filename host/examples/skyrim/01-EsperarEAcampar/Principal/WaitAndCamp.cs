// WaitAndCamp — ação principal: chama a Brisa e mantém o MODO dela (seguir, esperar parada ou acampar).
//
// O wait do protocolo 1.9 (CompanionApi.WaitAsync) vale até outra ordem: parada onde está, ou com sandbox = passeando
// à toa num raio e usando os móveis (no Skyrim, o sandbox de verdade; no mock, um passeio em volta do ponto). Quem
// decide quando esperar, acampar ou seguir é o host: este script.
// - OnStart: chama (ou reencontra) a Brisa e aplica o modo salvo em ctx.State (sobrevive ao hot reload).
// - OnTick: a cada 2 s confere se o jogo ainda está com ela (extra["control"] = "game": cena, diálogo, queda). Quando
//   o jogo solta, REAPLICA o modo — a ordem anterior não volta sozinha (regra de controle, CONTRACTS §22.5).
// Os comandos (!segue, !espera, !acampa [raio]) estão em Eventos/player.chat/OnCommand.cs.

public sealed class WaitAndCamp : ModScript
{
    private bool _held;

    public override async Task OnStart(ScriptContext ctx)
    {
        if (await Brisa.EnsureAsync(ctx) is null)
        {
            return;
        }

        await ApplyAsync(ctx, ctx.State.Get("modo", "seguir"), ctx.State.Get("raio", 0.0));
        ctx.Log.Info("diga !segue, !espera ou !acampa 8 no chat.");
    }

    public override async Task OnTick(ScriptContext ctx)
    {
        if (Brisa.Id is not { } id || !ctx.Time.Every("controle", TimeSpan.FromSeconds(2)))
        {
            return;
        }

        var me = await ctx.Session.Companions.TryGetAsync(id, ctx.CancellationToken);
        var held = me is not null && me.Extra.TryGetValue("control", out var c) && c.AsString() == "game";
        if (held == _held)
        {
            return;
        }

        _held = held;
        if (held)
        {
            ctx.Log.Info("o jogo pegou a Brisa (cena, diálogo ou queda): espero ele soltar, sem mandar ordens.");
            return;
        }

        ctx.Log.Info("o jogo soltou a Brisa: volto ao modo de antes.");
        await ApplyAsync(ctx, ctx.State.Get("modo", "seguir"), ctx.State.Get("raio", 0.0));
    }

    public override Task OnStop(ScriptContext ctx) => Brisa.DismissAsync(ctx);

    /// <summary>Aplica um modo: "seguir", "esperar" (parada) ou "acampar" (sandbox no raio; 0 = o padrão do jogo).</summary>
    public static async Task ApplyAsync(ScriptContext ctx, string mode, double radius)
    {
        if (Brisa.Id is not { } id)
        {
            return;
        }

        ctx.State.Set("modo", mode);
        ctx.State.Set("raio", radius);
        var companions = ctx.Session.Companions;
        var ct = ctx.CancellationToken;
        try
        {
            switch (mode)
            {
                case "esperar":
                    await companions.WaitAsync(id, sandbox: false, ct: ct);
                    break;

                case "acampar":
                    var reply = await companions.WaitAsync(id, sandbox: true, radiusM: radius, ct: ct);
                    ctx.Log.Info($"acampando (modo do jogo: {reply.Data.GetValueOrDefault("mode")?.AsString() ?? "?"}).");
                    break;

                default:
                    await companions.FollowAsync(id, minDistance: 3, ct: ct);
                    break;
            }
        }
        catch (ModBridgeUnavailableException ex)
        {
            ctx.Log.Info($"o jogo está com a Brisa agora ({ex.Message}); o modo \"{mode}\" volta quando ele soltar.");
        }
    }
}
