// OnDialogueLine — ação de evento "dialogue.line" (protocolo 1.9): uma FALA de diálogo do jogo (NPC falando, ou a escolha
// do jogador). Não sai no Minecraft (lá o chat já é o player.chat).
//
// e.SourceId = quem fala; data "text", "topic", "choice" (escolha do jogador) e "speaker_name". Vai para a crônica
// (Compartilhado/PartnerChronicle.cs): as falas recentes (para a IA e o "!falas") e, a escolha do jogador, como
// lembrança do personagem. O diálogo em si segura o corpo dela (companion.control_released, cause "dialogue"): ela
// não comenta nada aqui — combate e diálogo vêm antes de comentário.

[OnEvent("dialogue.line")]
public sealed class OnDialogueLine : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var text = e.GetString("text");
        if (string.IsNullOrWhiteSpace(text) || Partner.CompanionId is null)
        {
            return Task.CompletedTask;
        }

        var choice = e.GetBool("choice") ?? false;
        var speaker = choice
            ? Partner.OwnerName ?? "o dono"
            : e.GetString("speaker_name") is { Length: > 0 } named ? named
            : e.SourceId == Partner.CompanionId ? Partner.Name
            : Partner.NameOf(e.SourceId) ?? (string.IsNullOrEmpty(e.SourceId) ? "alguém" : e.SourceId);
        PartnerChronicle.Heard(ctx, speaker, text, choice);
        ctx.Log.Debug($"diálogo: {speaker}{(choice ? " (escolha)" : string.Empty)}: {text}");
        return Task.CompletedTask;
    }
}
