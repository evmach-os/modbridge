// ToggleBuilder — ação síncrona "modo-construtor": liga/desliga a pausa do combate automático.
//
// POR QUE SÍNCRONA: alternar um modo é instantâneo — muda o estado compartilhado na hora, e o Principal já lê o
// valor novo no próximo tick. Os efeitos colaterais saem sem esperar: cancela o combate em andamento — esquiva, tiro,
// escudo e troca de arma (ctx.Actions.Cancel; cada uma devolve as mãos/teclas no seu using/finally) —, chama o
// companheiro para perto (ctx.Fire) e pede um anúncio (ação assíncrona "anunciar", que entra na FILA de anúncios).
// Uma refeição em andamento continua: comer não é combate.
//
// Quem chama: o handler de player.chat ("!construir") e o botão "Executar ação" do Studio.
// Sem argumentos: alterna. Com "ligado" = true/false: define.

[Action(Reflex.BuilderAction, Description = "Liga/desliga o modo construtor (pausa o combate automático). Argumento opcional ligado = true/false.")]
public sealed class ToggleBuilder : ISyncAction
{
    public void Run(ScriptContext ctx, ActionArgs args)
    {
        var on = args.TryGet<bool>("ligado", out var requested) ? requested : !Reflex.BuilderMode;
        Reflex.BuilderMode = on;
        var toggles = ctx.State.Increment("alternancias");
        ctx.Log.Info(on
            ? $"modo construtor LIGADO ({toggles}ª troca): combate automático, esquiva e reforço pausados; "
              + "só como se a vida estiver baixa (a barra é sua)."
            : $"modo construtor desligado ({toggles}ª troca): reflexos de combate de volta.");

        if (on)
        {
            ctx.Actions.Cancel(Reflex.DodgeAction); // nada de pular no meio da construção
            ctx.Actions.Cancel(Reflex.ShootAction); // nem de puxar o arco...
            ctx.Actions.Cancel(Reflex.ShieldAction); // ...erguer o escudo...
            ctx.Actions.Cancel(Reflex.EquipAction); // ...ou trocar o item da mão
            var companionId = Reflex.CompanionId;
            if (companionId is not null && ctx.Session.Capabilities.Has(CapabilityNames.CompanionControl))
            {
                var ct = ctx.CancellationToken;
                ctx.Fire(() => Reflex.CompanionStayCloseAsync(ctx, companionId, ct), "companheiro para perto");
            }
        }

        var message = on
            ? $"[ModBridge] Modo construtor ligado: combate automático pausado ({Reflex.BuilderCommand} para voltar)."
            : "[ModBridge] Modo construtor desligado: combate automático ativo.";
        ctx.Actions.Run(Reflex.AnnounceAction, ActionArgs.Of(("mensagem", message)));
    }
}
