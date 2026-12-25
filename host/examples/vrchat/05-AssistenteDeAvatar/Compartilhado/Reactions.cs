// Reactions — o que o assistente faz a cada mudança de modo: uma mensagem no chatbox e, às vezes, um emote.
//
// Síncrono (serve para o script principal e para a ação de evento): a mensagem vai para Chatbox.Post (o envio,
// com o limite do VRChat, é do principal) e o emote é a ação assíncrona "emote", que roda em segundo plano.

public static class Reactions
{
    public const int WaveEmote = 1;
    public const int ClapEmote = 2;
    public const int CheerEmote = 4;
    public const int DanceEmote = 5;

    public static void Apply(ScriptContext ctx, ModeChange? change)
    {
        if (change is null)
        {
            return;
        }

        ctx.Log.Info($"assistente: {Assistant.Describe(change.From)} → {Assistant.Describe(change.To)} ({change.Reason}).");
        switch (change.To)
        {
            case AssistantMode.Away:
                Chatbox.Post("Volto já! (AFK)");
                break;
            case AssistantMode.Idle:
                Chatbox.Post("Só observando por aqui...");
                break;
            case AssistantMode.Seated:
                Chatbox.Post("Sentado e confortável.");
                break;
            case AssistantMode.Off:
                Chatbox.Post("Assistente desligado. Até mais!");
                break;
            case AssistantMode.Active when change.From == AssistantMode.Away:
                Chatbox.Post("Voltei!");
                Emote(ctx, WaveEmote);
                break;
            case AssistantMode.Active when change.From == AssistantMode.Off:
                Chatbox.Post("Assistente ligado!");
                Emote(ctx, CheerEmote);
                break;
            case AssistantMode.Active:
                Chatbox.Post("De volta à ação!");
                break;
        }
    }

    /// <summary>Roda a ação assíncrona "emote" (fila: emotes seguidos não se atropelam).</summary>
    public static void Emote(ScriptContext ctx, int emote, double seconds = 3) =>
        ctx.Actions.Run("emote", ActionArgs.Of(("numero", emote), ("segundos", seconds)));
}
