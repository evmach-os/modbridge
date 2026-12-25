// ParameterWatcher — ação de evento "entity.parameters_changed": alimenta a máquina de estados.
//
// - MB_Assistente (bool, toggle seu): liga/desliga o assistente;
// - AFK (bool, do VRChat): ausente;
// - Seated (bool, do VRChat): sentado;
// - qualquer outro parâmetro (gestos, toggles, voz...) conta como atividade — menos os de física, que mudam o
//   tempo todo (a velocidade é tratada pelo script principal), e o VRCEmote que o próprio assistente mexe.

[OnEvent("entity.parameters_changed")]
public sealed class ParameterWatcher : IEventHandler
{
    private static readonly HashSet<string> NotActivity = new(StringComparer.Ordinal)
    {
        Assistant.AfkParameter,
        Assistant.SeatedParameter,
        Assistant.ToggleParameter,
        Assistant.EmoteParameter,
        "VelocityX",
        "VelocityY",
        "VelocityZ",
        "VelocityMagnitude",
        "AngularY",
        "Grounded",
        "Upright",
    };

    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        if (e.TryGetChangedParameter<bool>(Assistant.ToggleParameter, out var enabled))
        {
            Reactions.Apply(ctx, Assistant.SetEnabled(enabled));
        }

        if (e.TryGetChangedParameter<bool>(Assistant.AfkParameter, out var afk))
        {
            Reactions.Apply(ctx, Assistant.SetAfk(afk));
        }

        if (e.TryGetChangedParameter<bool>(Assistant.SeatedParameter, out var seated))
        {
            Reactions.Apply(ctx, Assistant.SetSeated(seated));
        }

        var activity = e.ChangedParameters.Keys.FirstOrDefault(name => !NotActivity.Contains(name));
        if (activity is not null)
        {
            Reactions.Apply(ctx, Assistant.ReportActivity($"parâmetro {activity}"));
        }

        return Task.CompletedTask;
    }
}
