// ObjectUsed — ação de evento "companion.action_finished": o fim do interact (porta, baú, corpo) e da habilidade (cura).
// "interrupted" (o jogo pegou ela no meio) guarda o alvo para retomar no control_restored.

[OnEvent("companion.action_finished")]
public sealed class ObjectUsed : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        if (e.SourceId != Aventura.Id)
        {
            return;
        }

        var action = e.GetString("action");
        var success = e.GetBool("success") ?? false;
        var reason = e.GetString("reason");
        if (action == "interact")
        {
            if (!success && reason == "interrupted" && e.GetString("target") is { Length: > 0 } target)
            {
                Aventura.Resume = target;
                return;
            }

            await Aventura.SayAsync(ctx, success
                ? (e.GetString("kind"), e.GetString("state")) switch
                {
                    ("door", "open") => "Porta aberta.",
                    ("door", _) => "Porta fechada.",
                    ("container", "open") => "Vamos ver o que tem aqui.",
                    ("corpse", _) => "Revistei.",
                    _ => "Feito.",
                }
                : reason == "locked" ? "Trancado." : reason == "too_far" ? "Longe demais." : "Não deu.");
        }
        else if (action == "use_ability" && !success && reason == "no_magicka")
        {
            await Aventura.SayAsync(ctx, "Sem magia agora.");
        }
    }
}
