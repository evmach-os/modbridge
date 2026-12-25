// OnMediaError — ação de evento "media.error": uma ferramenta de mídia falhou.
//
// e.ToMediaError() traz a ferramenta (screenshot | audio_clips | video) e a mensagem do bridge. Os clipes de áudio
// viram aviso; as demais ferramentas (de outros projetos ou programas) só aparecem no nível debug.

[OnEvent("media.error")]
public sealed class OnMediaError : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        if (e.ToMediaError() is not { } error)
        {
            return Task.CompletedTask;
        }

        if (error.Tool == MediaToolNames.AudioClips)
        {
            var count = ctx.State.Increment("errosDeAudio");
            ctx.Log.Warn($"clipes de áudio: {error.Message} ({count}º erro).");
        }
        else
        {
            ctx.Log.Debug(error.ToString());
        }

        return Task.CompletedTask;
    }
}
