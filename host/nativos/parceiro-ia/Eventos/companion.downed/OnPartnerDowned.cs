// OnPartnerDowned — ação de evento "companion.downed" (protocolo 1.9): ela CAIU (vida no fim). No Skyrim a companheira
// essencial fica "sangrando" no chão e levanta sozinha; o jogo segura o corpo (companion.control_released, cause
// "downed") até o companion.recovered/control_restored. No Minecraft o downed sai JUNTO com o companion.shutdown — quem
// cuida é o desligamento de sempre (Compartilhado/PartnerPower.cs): aqui não faz nada.
//
// e.SourceId = a companheira (ou quem derrubou, no alvo); data "cause" (damage, fall, drown, fire...) e "health". Guarda
// a queda na memória do personagem e espera — não manda ordem nenhuma (Compartilhado/PartnerControl.cs).

[OnEvent("companion.downed")]
public sealed class OnPartnerDowned : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var id = Partner.CompanionId;
        if (id is null || e.SourceId != id || PartnerGame.IsMinecraft)
        {
            return Task.CompletedTask; // no Minecraft: o companion.shutdown cuida
        }

        var cause = e.GetString("cause") ?? "dano";
        if (PartnerControl.Release("downed"))
        {
            ctx.Actions.Cancel(Partner.CollectAction);
            ctx.Actions.Cancel(Partner.DefendAction);
            ctx.Actions.Cancel(Partner.GoToAction);
        }

        PartnerMemory.Note(ctx, $"Caí em combate (causa: {cause}).", "queda", 0.6, Partner.OwnerName);
        ctx.Log.Warn($"{Partner.Name} CAIU (causa: {cause}): o jogo a levanta sozinho; o ModBridge espera, sem mandar ordens.");
        return Task.CompletedTask;
    }
}
