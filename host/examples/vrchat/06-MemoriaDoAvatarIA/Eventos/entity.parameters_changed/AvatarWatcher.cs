// AvatarWatcher — ação de evento "entity.parameters_changed": o que o avatar faz vira memória.
//
// - AFK (do VRChat): o tempo ausente não conta como tempo jogado;
// - VRCEmote (do VRChat): cada emote SEU entra no histórico (o do próprio assistente não — Avatar.IsOwnEmote); a cada
//   10 do mesmo emote, um comentário pronto;
// - MB_Humor (seu, int 0 a 4): o humor mudou → fato "humor" + uma lembrança "humor do dono: feliz → cansado";
// - MB_Marcar (seu, bool): ligou → um momento na memória DESTE mundo;
// - MB_Lembrar (seu, bool): ligou → roda a ação o-que-voce-lembra (a IA resume no chatbox).
// Aqui só se ANOTA: quem comenta a volta do AFK, o humor e o momento é o cérebro (Cerebros/Assistente.cs, que acorda
// com o mesmo evento) — senão o assistente falaria duas vezes. O evento chega agrupado (a cada 50 ms) e só com o que
// mudou; tudo aqui é rápido e não segura a fila de eventos.

[OnEvent("entity.parameters_changed")]
public sealed class AvatarWatcher : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        if (e.TryGetChangedParameter<bool>(Avatar.AfkParameter, out var afk) && Diary.SetAfk(afk) is { } away)
        {
            ctx.Log.Info($"voltou do AFK ({Memories.Duration(away)} fora, que não contam no tempo jogado).");
        }

        if (e.TryGetChangedParameter<int>(Avatar.EmoteParameter, out var emote) && emote > 0 && !Avatar.IsOwnEmote(emote))
        {
            var count = Diary.RecordEmote(ctx, emote);
            ctx.Log.Info($"emote \"{Avatar.EmoteName(emote)}\" (nº {count} de todos os tempos).");
            if (count % 10 == 0)
            {
                Chatbox.Say($"{count}ª vez que você faz \"{Avatar.EmoteName(emote)}\"! Anotado.");
            }
        }

        if (e.TryGetChangedParameter<int>(Avatar.MoodParameter, out var moodValue) && Diary.RecordMood(ctx, moodValue) is { } mood)
        {
            ctx.Log.Info($"humor: {mood}.");
        }

        if (e.TryGetChangedParameter<bool>(Avatar.MarkParameter, out var mark) && mark)
        {
            ctx.Log.Info($"momento nº {Diary.MarkMoment(ctx)} guardado.");
        }

        if (e.TryGetChangedParameter<bool>(Avatar.RecallParameter, out var recall) && recall)
        {
            ctx.Actions.Run("o-que-voce-lembra");
        }

        return Task.CompletedTask;
    }
}
