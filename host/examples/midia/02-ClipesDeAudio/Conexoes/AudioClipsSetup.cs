// AudioClipsSetup — conexão: liga e desliga os clipes de áudio do jogo.
//
// OnConnectedAsync (começo do projeto, cada hot reload e quando o jogo reconecta):
// 1. confere a capacidade media.clips (do bridge; exige Media Foundation no Windows);
// 2. liga os clipes por silêncio: AudioClipOptions.SilenceSplit() = um clipe por trecho com som, fechado depois de
//    300 ms abaixo de −45 dB (ou aos 15 s); trechos menores que 250 ms são descartados;
// 3. SendWavBytes = true pede os bytes do WAV dentro de cada evento media.audio_clip (include_data).
//
// Só o áudio do JOGO (process loopback do processo da sessão): música, chamadas de voz e outros programas ficam de
// fora. O sistema todo (SystemAudio = true) só deve ser ligado quando o usuário pedir.
//
// OnDisconnectedAsync: para os clipes (o clipe em andamento fecha com motivo "stop").

using System.Diagnostics;

public sealed class AudioClipsSetup : IConnectionHandler
{
    // Vazio = o processo do jogo da sessão. Para um jogo sem shim (bridge em --mock), ponha o nome do processo sem
    // ".exe", ex.: "witcher3".
    private const string ProcessName = "";

    // true: cada media.audio_clip traz também os bytes do WAV (veja Eventos/media.audio_clip/OnAudioClip.cs).
    private const bool SendWavBytes = true;

    private bool _started;

    public async Task OnConnectedAsync(ScriptContext ctx)
    {
        if (!ctx.Session.Capabilities.Has(MediaCapabilities.Clips))
        {
            ctx.Log.Warn(
                "o bridge não tem media.clips (rodando com --no-media, ou Windows sem Media Foundation): "
                + "o projeto segue, mas sem clipes de áudio.");
            return;
        }

        var options = AudioClipOptions.SilenceSplit() with { IncludeData = SendWavBytes };
        if (string.IsNullOrWhiteSpace(ProcessName))
        {
            options = options with { Session = ctx.Session.Id };
        }
        else
        {
            var pid = FindProcess(ProcessName);
            if (pid == 0)
            {
                ctx.Log.Warn($"processo '{ProcessName}' não encontrado: sem clipes de áudio.");
                return;
            }

            options = options with { ProcessId = pid };
        }

        try
        {
            var status = await ctx.Client.Media.StartAudioClipsAsync(options, ctx.CancellationToken);
            _started = true;
            ctx.Log.Info(
                $"clipes de áudio ligados (fonte: {status.AudioClipsSource}): um clipe por trecho com som, fechado após "
                + $"{options.SilenceDuration.TotalMilliseconds:0} ms abaixo de {options.SilenceThresholdDb:0} dB. "
                + $"Arquivos em {status.OutputDir}.");
        }
        catch (ModBridgeException ex)
        {
            // Ex.: o mock não tem processo com áudio; o jogo fechou; o Windows recusou o process loopback.
            ctx.Log.Warn($"não deu para ligar os clipes de áudio: {ex.Message}");
        }
    }

    public async Task OnDisconnectedAsync(ScriptContext ctx, string reason)
    {
        if (!_started)
        {
            return;
        }

        _started = false;
        try
        {
            await ctx.Client.Media.StopAudioClipsAsync(CancellationToken.None);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"parar os clipes de áudio: {ex.Message}");
        }

        ctx.Log.Info($"clipes de áudio desligados ({reason}).");
    }

    private static uint FindProcess(string name)
    {
        var processes = Process.GetProcessesByName(name);
        try
        {
            return processes.Length > 0 ? (uint)processes[0].Id : 0;
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }
    }
}
