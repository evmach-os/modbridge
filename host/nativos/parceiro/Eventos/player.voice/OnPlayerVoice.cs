// OnPlayerVoice — ação de evento "player.voice": o DONO falou no microfone (ligado por ele na tela Áudio do Studio; o
// texto já vem transcrito, nesta máquina). data: "text", "confidence", "push_to_talk" (Compartilhado/PartnerCall.cs).
//
// Uma ordem curta ("vem", "Nova, fica aí", "me dá pão") vira o comando do chat na hora (Compartilhado/PartnerSpoken.cs) e
// passa pelas mesmas regras dele (Eventos/player.chat/OnChatCommand.cs). O resto é conversa: na versão com IA, quem ouve é
// o cérebro; na sem IA, só o chamado pelo nome.

[OnEvent("player.voice")]
public sealed class OnPlayerVoice : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var text = e.GetString("text")?.Trim();
        if (string.IsNullOrEmpty(text) || Partner.CompanionId is null)
        {
            return;
        }

        if (await PartnerCall.PassOnAsync(ctx, text, ctx.CancellationToken))
        {
            return; // chamou o parceiro de outro jogador: quem responde é ele
        }

        var command = PartnerSpoken.Fast(ctx, e);
        ctx.Log.Info($"ouvi: \"{text}\"{(command is null ? "" : $" → {command}")}");
        await new OnChatCommand().HandleAsync(ctx, PartnerSpoken.AsChat(e, command ?? text.TrimStart('!')));
    }
}
