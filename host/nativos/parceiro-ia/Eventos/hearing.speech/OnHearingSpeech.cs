// OnHearingSpeech — ação de evento "hearing.speech": alguém falou no SOM DO JOGO (um NPC, ou outra pessoa no chat de voz),
// ligado pelo usuário na tela Áudio do Studio. Não diz quem falou.
//
// É CONTEXTO, nunca uma ordem: entra nas falas ouvidas (Compartilhado/PartnerChronicle.cs), que a IA lê e o "!falas"
// mostra. Nenhum comando sai daqui e o cérebro não acorda com isto. No Skyrim, o que já veio pelas legendas
// ("dialogue.line") não entra de novo.

[OnEvent("hearing.speech")]
public sealed class OnHearingSpeech : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var text = e.GetString("text")?.Trim();
        if (!string.IsNullOrEmpty(text) && !PartnerSpoken.AlreadyHeard(text))
        {
            PartnerChronicle.Heard(ctx, "alguém no jogo (não é um pedido)", text, choice: false);
        }

        return Task.CompletedTask;
    }
}
