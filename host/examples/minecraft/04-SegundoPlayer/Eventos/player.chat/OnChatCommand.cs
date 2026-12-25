// OnChatCommand — ação de evento "player.chat": o NOME do parceiro pelo chat.
//
// e.SourceId = quem escreveu, data "message". No 04 os modos são por clique; o chat só cuida do nome:
//   !nome         → ele diz como se chama (qualquer jogador);
//   !nome <novo>  → o DONO troca o nome dele (de 1 a 20 letras, sem parênteses: no rótulo eles mostram o dono). Ele
//                   fala o nome novo; o rótulo em cima dele muda na hora (Compartilhado/PartnerNames.cs).
// Ele atende pelo nome: "Nova, !nome Bia" vale como "!nome Bia" (o nome na frente é tirado), e uma mensagem que chama
// "Nova" (ou "parceiro") faz ele acenar e responder. Num servidor, só o dono troca o nome; os outros só perguntam.
// As respostas saem como falas do parceiro ("<Nova> ..."), nunca como chat do jogador — assim nunca viram comando.
// No Minecraft, o chat chega pelo lado servidor (events.entity) — em singleplayer ou pelo relé.

[OnEvent("player.chat")]
public sealed class OnChatCommand : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var id = Partner.CompanionId;
        if (id is null)
        {
            return; // sem parceiro, ninguém para responder
        }

        var ct = ctx.CancellationToken;
        var text = PartnerNames.WithoutAddress((e.GetString("message") ?? string.Empty).Trim(), Partner.Name);
        if (!text.StartsWith('!'))
        {
            // Conversa normal: só responde se chamarem por ele (no máximo a cada 5 s por jogador).
            if (PartnerNames.Calls(text, Partner.Name) && ctx.Time.Every("chamado:" + e.SourceId, TimeSpan.FromSeconds(5)))
            {
                await PartnerTalk.AnimateAsync(ctx, id, "wave", TimeSpan.FromSeconds(2), ct);
                await PartnerTalk.SayAsync(ctx, id, "Me chamou? Tô aqui!", ct);
            }

            return;
        }

        var parts = text.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        var command = parts[0].ToLowerInvariant();
        var rest = parts.Length > 1 ? parts[1].Trim() : string.Empty;
        if (command != "!nome")
        {
            return; // no 04 não há outros comandos de chat
        }

        if (rest.Length == 0)
        {
            await PartnerTalk.SayAsync(ctx, id, $"Eu sou {Partner.Name}! Quem escolhe o meu nome é o meu dono: !nome <novo>.", ct);
            return;
        }

        if (e.SourceId != Partner.OwnerId)
        {
            ctx.Log.Info($"{e.SourceId} tentou trocar o nome de {Partner.Name}; só o dono troca.");
            return;
        }

        var (ok, line) = await PartnerNames.RenameAsync(ctx, id, rest, ct);
        ctx.Log.Info($"!nome {rest}: {(ok ? "ok" : "não deu")} — {line}");
        await PartnerTalk.SayAsync(ctx, id, line, ct);
    }
}
