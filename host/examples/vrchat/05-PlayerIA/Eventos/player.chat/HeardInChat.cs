// HeardInChat — ação de evento "player.chat": nos jogos que mandam o chat para fora, quem escreve fala com o anfitrião.
//
// O VRChat NÃO manda o que as pessoas digitam no chatbox para apps externos (o OSC só deixa escrever): lá a conversa
// entra pela ação conversar do Studio. Em jogos com chat de verdade (o mock, o Minecraft), esta é a mesma porta
// (Inbox.Receive), sem precisar do Studio. As próprias falas dele voltam no evento: são ignoradas pelo ID do jogador
// local e pelo texto (Chatbox.WasSent) — senão ele responderia a si mesmo.

[OnEvent("player.chat")]
public sealed class HeardInChat : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var text = (e.GetString("message") ?? string.Empty).Trim();
        var source = e.SourceId;
        if (text.Length == 0 || source.Length == 0 || source == Avatar.LocalId || Chatbox.WasSent(text))
        {
            return Task.CompletedTask;
        }

        var from = Social.NameOfId(source) ?? source;
        Inbox.Receive(ctx, from, text, "chat do jogo");
        return Task.CompletedTask;
    }
}
