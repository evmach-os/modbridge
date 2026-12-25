// Strike — ação síncrona "atacar": olha para o alvo e golpeia, sem esperar o jogo — e, com o escudo na mão
// secundária, ergue o escudo enquanto a espada recarrega.
//
// POR QUE SÍNCRONA: um reflexo tem que sair NO MESMO TICK em que o Principal viu o inimigo no alcance. A ação só
// decide e DISPARA (ctx.Fire) — a resposta do jogo não muda nada aqui; o próximo tick vê o resultado (o inimigo
// recuou, morreu, continua ali).
// POR QUE Concurrency = Skip: se dois componentes pedirem um golpe no mesmo instante, o segundo é ignorado em vez de
// esperar a vez — golpe atrasado é golpe perdido (e golpear antes da recarga quase não tira vida no Minecraft).
// AS MÃOS: o golpe pega o "uso das mãos" pelo tempo da recarga (0,65 s), SEM esperar: se alguém está com elas
// (comendo, atirando, trocando de item, escudo erguido contra um esqueleto), o golpe é ignorado. Uma ação síncrona
// não espera nem devolve depois — o prazo vence sozinho no fim da recarga. Nesse meio-tempo o escudo fica erguido
// por 0,5 s e baixa um pouco antes do próximo golpe (no Minecraft não se golpeia com o escudo erguido).
//
// Argumento "alvo" (ID da entidade). Sem alvo (ex.: "Executar ação" no Studio), não golpeia nada: o reflexo nunca
// bate às cegas (poderia acertar um aldeão).

[Action(Reflex.StrikeAction, Description = "Olha para o alvo e golpeia; com escudo na mão secundária, ergue o escudo enquanto a espada recarrega (argumento alvo = ID).", Concurrency = ActionConcurrency.Skip)]
public sealed class Strike : ISyncAction
{
    public void Run(ScriptContext ctx, ActionArgs args)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerAttack))
        {
            Reflex.WarnOnce(ctx, "player.attack", "sem player.attack: os reflexos não golpeiam.");
            return;
        }

        if (Reflex.BuilderMode)
        {
            ctx.Log.Debug("modo construtor: golpe ignorado.");
            return;
        }

        var target = args.Get("alvo", string.Empty);
        if (string.IsNullOrEmpty(target))
        {
            ctx.Log.Info("\"atacar\" precisa do argumento \"alvo\" (ID do inimigo); os reflexos escolhem o alvo sozinhos.");
            return;
        }

        if (Reflex.TryTakeHands(Reflex.StrikeAction, Reflex.AttackCooldown) is null)
        {
            ctx.Log.Debug($"mãos ocupadas ({Reflex.HandsBusyWith ?? "outra ação"}): golpe ignorado.");
            return;
        }

        Reflex.MarkStrike();
        var guard = Reflex.CanBlock(ctx) ? Reflex.GuardBetweenStrikes : TimeSpan.Zero;
        var strikes = ctx.State.Increment("golpes");
        ctx.Log.Info(guard > TimeSpan.Zero
            ? $"golpe #{strikes} em {target} (escudo erguido até a espada recarregar)."
            : $"golpe #{strikes} em {target}.");
        var ct = ctx.CancellationToken;
        ctx.Fire(() => Reflex.StrikeAndGuardAsync(ctx, target, guard, ct), "atacar");
    }
}
