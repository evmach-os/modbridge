// AvatarWatcher — ação de evento "entity.parameters_changed": o que o avatar faz vira memória.
//
// - AFK (do VRChat): o tempo ausente não conta como tempo jogado; na volta (depois de 1 min ou mais), um aviso;
// - VRCEmote (do VRChat): cada emote SEU entra no histórico (o do próprio assistente não — Avatar.IsOwnEmote); a cada
//   10 do mesmo emote, o assistente comenta;
// - MB_Humor (seu, int 0 a 4): o humor mudou → fato "humor" + uma lembrança "humor do dono: feliz → cansado";
// - MB_Marcar (seu, bool): ligou → "momento nº 3 guardado" na memória DESTE mundo;
// - MB_Lembrar (seu, bool): ligou → roda a ação o-que-voce-lembra (o resumo no chatbox).
// O evento chega agrupado (a cada 50 ms) e só com o que mudou. Tudo aqui é rápido (memória e fila do chatbox):
// nada segura a fila de eventos.

[OnEvent("entity.parameters_changed")]
public sealed class AvatarWatcher : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        if (e.TryGetChangedParameter<bool>(Avatar.AfkParameter, out var afk)
            && Diary.SetAfk(afk) is { } away
            && away >= TimeSpan.FromMinutes(1))
        {
            Chatbox.Say($"De volta! ({Memories.Duration(away)} fora, que não contam no tempo jogado)");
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
            Chatbox.Say($"Humor: {mood}. Anotado!");
        }

        if (e.TryGetChangedParameter<bool>(Avatar.MarkParameter, out var mark) && mark)
        {
            var number = Diary.MarkMoment(ctx);
            Chatbox.Say($"Momento nº {number} guardado!");
        }

        if (e.TryGetChangedParameter<bool>(Avatar.RecallParameter, out var recall) && recall)
        {
            ctx.Actions.Run("o-que-voce-lembra");
        }

        return Task.CompletedTask;
    }
}
