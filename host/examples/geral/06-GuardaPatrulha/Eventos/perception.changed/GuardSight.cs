// GuardSight — ação de evento "perception.changed".
//
// Chega quando o que um NPC vê ou ouve muda (a sessão precisa de events.perception): e.SourceId = o observador;
// e.GetStringList("gained_seen") = quem ele passou a ver; e.GetStringList("lost_seen") = quem saiu de vista.
// Se o observador é o nosso guarda e o jogador entrou na vista, soa o alarme; se saiu, desliga.
//
// O ID do guarda é escolhido na conexão (muda de jogo para jogo), por isso o filtro é feito aqui, e não com
// [OnEvent("perception.changed", EntityId = "...")], que serve para IDs fixos.

[OnEvent("perception.changed")]
public sealed class GuardSight : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var guardId = Guard.Id;
        var playerId = Guard.PlayerId;
        if (guardId is null || playerId is null || e.SourceId != guardId)
        {
            return Task.CompletedTask;
        }

        if (e.GetStringList("gained_seen").Contains(playerId))
        {
            var sightings = ctx.State.Increment("avistamentos");
            ctx.Log.Info($"o guarda avistou o jogador ({sightings}ª vez).");
            ctx.Actions.Run("soar-alarme", ActionArgs.Of(("ligado", true)));
        }
        else if (e.GetStringList("lost_seen").Contains(playerId))
        {
            ctx.Actions.Run("soar-alarme", ActionArgs.Of(("ligado", false)));
        }

        return Task.CompletedTask;
    }
}
