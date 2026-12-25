// Healer — ação principal: a Brisa segue você e, a cada segundo, confere a SUA vida. Abaixo de 60 %, com magia
// suficiente e no máximo a cada 6 s, ela usa a cura em você (use_ability "heal" com o alvo = o jogador). Sem magia, ela
// avisa uma vez e espera recuperar (no mock, +5 por segundo, até 50).
// O fogo em quem te atacou está em Eventos/entity.damaged; o resultado de cada habilidade, em
// Eventos/companion.action_finished; "!curar", "!fogo" e "!magia", em Eventos/player.chat.

public sealed class Healer : ModScript
{
    private bool _warnedMagicka;

    public override async Task OnStart(ScriptContext ctx)
    {
        if (await Brisa.EnsureAsync(ctx) is not { } id)
        {
            return;
        }

        var declared = Spells.Declared(ctx);
        ctx.Log.Info(declared.Count == 0
            ? "a sessão não declara companion.abilities: a Brisa não usa magia aqui."
            : $"habilidades da Brisa: {string.Join(", ", declared)}.");
        try
        {
            await ctx.Session.Companions.FollowAsync(id, minDistance: 3, ct: ctx.CancellationToken);
        }
        catch (ModBridgeUnavailableException)
        {
            // o jogo está com ela (cena, diálogo): o OnTick tenta de novo depois
        }
    }

    public override async Task OnTick(ScriptContext ctx)
    {
        if (Brisa.Id is not { } id || !ctx.Time.Every("vida", TimeSpan.FromSeconds(1))
            || Spells.Find(ctx, "heal") is not { } heal || !ctx.Session.Capabilities.Has(CapabilityNames.PlayerQuery))
        {
            return;
        }

        var ct = ctx.CancellationToken;
        var owner = await ctx.Session.Player.GetAsync(ct: ct);
        if (owner.MaxHealth <= 0 || owner.HealthFraction >= Spells.HealBelow)
        {
            return;
        }

        var me = await ctx.Session.Companions.TryGetAsync(id, ct);
        if (me is not null && Spells.Magicka(me) is { } magicka && magicka < Spells.HealCost)
        {
            if (!_warnedMagicka)
            {
                _warnedMagicka = true;
                await Brisa.SayAsync(ctx, "Estou sem magia; aguenta um pouco!");
            }

            return;
        }

        if (!ctx.Time.Every("cura", TimeSpan.FromSeconds(6)))
        {
            return;
        }

        _warnedMagicka = false;
        try
        {
            await ctx.Session.Companions.UseAbilityAsync(id, heal, owner.Id, ct: ct);
            ctx.Log.Info($"vida do dono em {owner.HealthFraction:P0}: a Brisa usa {heal}.");
        }
        catch (ModBridgeUnavailableException ex)
        {
            ctx.Log.Info($"o jogo está com a Brisa ({ex.Message}); a cura espera.");
        }
    }

    public override Task OnStop(ScriptContext ctx) => Brisa.DismissAsync(ctx);
}
