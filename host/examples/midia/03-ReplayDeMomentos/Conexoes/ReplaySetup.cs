// ReplaySetup — conexão: liga o replay buffer de 30 s e desliga ao encerrar.
//
// O replay buffer guarda em memória os últimos Moments.ReplaySeconds do jogo já codificados (H.264 + AAC do áudio
// do jogo); nada vai para o disco até alguém pedir SaveReplay. Capacidade: media.clips (do bridge; exige Media
// Foundation com encoder H.264 no Windows).
//
// A cada hot reload a conexão desliga e liga de novo (o conteúdo do buffer recomeça do zero).

public sealed class ReplaySetup : IConnectionHandler
{
    public async Task OnConnectedAsync(ScriptContext ctx)
    {
        Moments.SetReady(false);
        if (!ctx.Session.Capabilities.Has(MediaCapabilities.Clips))
        {
            ctx.Log.Warn(
                "o bridge não tem media.clips (rodando com --no-media, ou Windows sem encoder H.264): "
                + "o projeto segue, mas sem replay.");
            return;
        }

        try
        {
            var status = await ctx.Client.Media.StartVideoClipsAsync(Moments.Options(ctx), ctx.CancellationToken);
            Moments.SetReady(true);
            var target = string.IsNullOrEmpty(status.VideoTarget) ? ctx.Session.Id : status.VideoTarget;
            ctx.Log.Info(
                $"replay buffer ligado: últimos {Moments.ReplaySeconds} s de {target} (até 1280x720, 15 fps, com o áudio "
                + $"do jogo). Momentos marcantes viram MP4 em {status.OutputDir}.");
        }
        catch (ModBridgeException ex)
        {
            // Ex.: o mock não tem janela; o jogo está minimizado; o encoder H.264 recusou a resolução.
            ctx.Log.Warn($"não deu para ligar o replay buffer: {ex.Message}");
        }
    }

    public async Task OnDisconnectedAsync(ScriptContext ctx, string reason)
    {
        if (!Moments.Ready)
        {
            return;
        }

        Moments.SetReady(false);
        try
        {
            await ctx.Client.Media.StopVideoClipsAsync(CancellationToken.None);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"parar o replay buffer: {ex.Message}");
        }

        ctx.Log.Info($"replay buffer desligado ({reason}).");
    }
}
