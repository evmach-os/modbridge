// Downed — ação de evento "companion.downed": ela caiu (no Skyrim, a seguidora essencial fica "sangrando" e levanta
// sozinha). O jogo segura o corpo (control_released com cause "downed") até ela levantar: aqui só conta as quedas.

[OnEvent("companion.downed")]
public sealed class Downed : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        if (e.SourceId != Aventura.Id)
        {
            return Task.CompletedTask;
        }

        var falls = ctx.State.Increment("quedas");
        Aventura.Held = "downed";
        ctx.Log.Warn($"{Aventura.Name} caiu ({e.GetString("cause") ?? "dano"}; {falls}ª vez). O jogo a levanta; o script espera.");
        return Task.CompletedTask;
    }
}
