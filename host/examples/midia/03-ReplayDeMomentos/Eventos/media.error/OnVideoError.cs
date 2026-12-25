// OnVideoError — ação de evento "media.error": avisa quando a gravação de vídeo falha.
//
// e.ToMediaError() traz a ferramenta (screenshot | audio_clips | video) e a mensagem. Só "video" interessa aqui; o
// próximo "salvar-momento" mostra se o replay ainda funciona.

[OnEvent("media.error")]
public sealed class OnVideoError : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        if (e.ToMediaError() is { Tool: MediaToolNames.Video } error)
        {
            ctx.Log.Warn($"replay: {error.Message}");
        }

        return Task.CompletedTask;
    }
}
