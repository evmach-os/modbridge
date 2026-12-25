// SayHello — ação síncrona "dizer-oi" (argumento opcional "mensagem").
//
// O jogador escreve no chat do jogo (útil no mock, que não tem teclado). O jogo devolve o evento player.chat e o
// NPC mais perto responde (Eventos/player.chat/NpcAnswers.cs). ctx.Fire: dispara sem segurar a fila do componente.

[Action("dizer-oi", Description = "O jogador escreve no chat; o NPC mais perto responde (argumento opcional: mensagem).")]
public sealed class SayHello : ISyncAction
{
    public void Run(ScriptContext ctx, ActionArgs args)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerChat))
        {
            ctx.Log.Warn("sem player.chat nesta sessão: escreva no chat do jogo para conversar.");
            return;
        }

        var message = args.Get("mensagem", "Olá! O que tem de bom por aqui?");
        var ct = ctx.CancellationToken;
        ctx.Fire(() => ctx.Session.Player.ChatAsync(message, ct: ct), "escrever no chat");
    }
}
