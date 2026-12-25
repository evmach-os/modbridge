// OnHurt — ação de evento "entity.damaged": o jogador levou dano.
//
// e.SourceId = quem foi atingido, e.TargetId = quem bateu (vazio em queda, fogo, lava...), data "amount" e "cause".
// Só interessa o próprio jogador: anota a hora e quem bateu (Hero.MarkHurt). Quem REAGE é o reflexo de combate
// (Reflexos/HeroReflex.cs): a característica "levei golpe agora" e a ameaça "quem me bateu" vêm daqui — e o mesmo evento
// vira impacto no aprendizado (−1 por coração), contado pelo próprio reflexo. Dano de queda e de lava entram como lição
// do que evitar (memória), porque costumam vir do piloto (escada, túnel), não da luta.

using ModBridge.Scripting.Minecraft;

[OnEvent(EventTypes.EntityDamaged)]
public sealed class OnHurt : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var me = Hero.PlayerId;
        if (me is null || e.SourceId != me)
        {
            return Task.CompletedTask;
        }

        Hero.MarkHurt(string.IsNullOrEmpty(e.TargetId) ? null : e.TargetId);
        var amount = e.GetDouble("amount") ?? 0;
        if (MinecraftLearning.IsCause(e, "lava"))
        {
            PlayerMemory.Note(ctx, $"Levei {amount:0.#} de dano de LAVA perto de {Where()}: cavar devagar por ali.", "perigo", 0.7);
            PlayerVoice.Say(ctx, "Lava! Saindo daqui.", important: true);
        }
        else if (MinecraftLearning.IsCause(e, "fall") && amount >= 4)
        {
            PlayerMemory.Note(ctx, $"Caí e levei {amount:0.#} de dano perto de {Where()}.", "perigo", 0.5);
        }

        return Task.CompletedTask;
    }

    private static string Where() => Hero.Position is { } p ? $"({p.X:0}, {p.Y:0}, {p.Z:0})" : "algum lugar";
}
