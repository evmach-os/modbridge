// CallBackup — ação síncrona "chamar-reforco": manda o companheiro atacar o mesmo alvo do jogador.
//
// POR QUE SÍNCRONA: é uma ordem instantânea — escolhe e dispara (ctx.Fire). Esperar o companheiro chegar no alvo
// seria trabalho de uma ação assíncrona, e aqui não importa: ele segue sozinho até lá.
// POR QUE Concurrency = Replace (o padrão): numa ação SÍNCRONA, Replace significa "uma de cada vez, na ordem"
// (igual a Queue). O Principal e o handler de dano podem pedir reforço ao mesmo tempo; o segundo pedido espera o
// primeiro terminar (microssegundos), vê que o alvo já é o mesmo (Reflex.TrySetBackupTarget) e não repete a ordem.
//
// Argumento "alvo" (ID). O companheiro vem de outro projeto (ex.: 04-SegundoPlayer); só os do próprio jogador
// recebem ordens (Reflex.BelongsTo).

[Action(Reflex.BackupAction, Description = "O companheiro ataca o alvo do jogador (argumento alvo = ID).")]
public sealed class CallBackup : ISyncAction
{
    public void Run(ScriptContext ctx, ActionArgs args)
    {
        var target = args.Get("alvo", string.Empty);
        if (string.IsNullOrEmpty(target))
        {
            ctx.Log.Info("\"chamar-reforco\" precisa do argumento \"alvo\" (ID do inimigo).");
            return;
        }

        var companionId = Reflex.CompanionId;
        if (companionId is null || Reflex.BuilderMode)
        {
            ctx.Log.Debug(companionId is null ? "sem companheiro para chamar." : "modo construtor: sem reforço.");
            return;
        }

        if (!ctx.Session.Capabilities.Has(CapabilityNames.CompanionControl))
        {
            Reflex.WarnOnce(ctx, "companion.control", "sem companion.control: o companheiro não recebe ordens daqui.");
            return;
        }

        if (!Reflex.TrySetBackupTarget(target))
        {
            return; // já está atacando esse alvo
        }

        var calls = ctx.State.Increment("reforcos");
        ctx.Log.Info($"reforço #{calls}: companheiro, ataque {target}!");
        var ct = ctx.CancellationToken;
        ctx.Fire(() => Reflex.CompanionAttackAsync(ctx, companionId, target, ct), "reforço");
    }
}
