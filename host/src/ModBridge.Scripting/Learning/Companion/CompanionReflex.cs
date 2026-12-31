namespace ModBridge.Scripting;

/// <summary>
/// Base opcional do reflexo de combate do parceiro: um <see cref="ReflexBrain{TSense}"/> de
/// <see cref="CompanionSense"/> que já vem com a percepção (<see cref="CompanionLearning.CreateCombatPerception"/>),
/// as ações (<see cref="CompanionLearning.CompanionCombatActions"/>), os impactos
/// (<see cref="CompanionLearning.CompanionImpacts"/>) e o bom senso (<see cref="CompanionLearning.UseDefaults"/>). O
/// projeto só ajusta em <see cref="Adjust"/> (o que ele declara por cima vale: mesmo nome = o dele).
/// <code>
/// [Reflex("parceiro-combate")]
/// public sealed class PartnerReflex : CompanionReflex
/// {
///     protected override Func&lt;ScriptContext, string?&gt;? CompanionSelector =&gt; _ =&gt; Partner.CompanionId;
///
///     protected override void Adjust(ReflexBuilder&lt;CompanionSense&gt; r, ScriptContext ctx)
///     {
///         r.Enabled(ctx.Options.Get("reflexos", true));
///         r.Prior("ameaca_tipo=spider", "atacar", 1.5);
///     }
/// }
/// </code>
/// </summary>
public abstract class CompanionReflex : ReflexBrain<CompanionSense>
{
    /// <summary>
    /// Quem é o parceiro, a cada tique. Nulo (padrão) = automático (o companheiro do jogador local mais perto dele); um
    /// seletor que devolve nulo ou vazio = "agora não há parceiro" (não percebe, não age).
    /// </summary>
    protected virtual Func<ScriptContext, string?>? CompanionSelector => null;

    /// <summary>Quem é o dono. Nulo (padrão) = o do companheiro (<c>extra.owner</c>), senão o jogador local.</summary>
    protected virtual Func<ScriptContext, string?>? OwnerSelector => null;

    /// <inheritdoc />
    protected sealed override void Configure(ReflexBuilder<CompanionSense> r, ScriptContext ctx)
    {
        ArgumentNullException.ThrowIfNull(r);
        r.Perception(CompanionLearning.CreateCombatPerception(CompanionSelector, OwnerSelector));
        r.Actions(CompanionLearning.CompanionCombatActions);
        r.Impacts(CompanionLearning.CompanionImpacts);
        CompanionLearning.UseDefaults(r);
        Adjust(r, ctx);
    }

    /// <summary>
    /// Os ajustes do projeto por cima do padrão: ligar/desligar, modo treino, quem age, bom senso, travas, ações e
    /// impactos próprios, o nível 2 (<c>r.Choose</c>)... Padrão: nada.
    /// </summary>
    protected virtual void Adjust(ReflexBuilder<CompanionSense> r, ScriptContext ctx)
    {
    }
}
