// Moments — configuração e estado compartilhado do replay.
//
// Ajuste aqui:
// - WindowTitle: vazio = a janela do jogo da sessão; para um jogo sem shim (bridge em --mock), parte do título;
// - ReplaySeconds: quantos segundos o bridge guarda em memória (replay buffer, H.264 já codificado);
// - SaveSeconds: quantos desses segundos vão para cada MP4 salvo;
// - AfterEvent: espera depois do momento, para o vídeo mostrar também o que veio logo depois;
// - Cooldown: intervalo mínimo entre dois replays (vários momentos seguidos viram um só vídeo).
//
// Ready diz se o replay buffer está ligado (a conexão liga/desliga). Os handlers só chamam Trigger(...).

public static class Moments
{
    public const string WindowTitle = "";
    public const uint ReplaySeconds = 30;
    public const int SaveSeconds = 20;
    public static readonly TimeSpan AfterEvent = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(10);

    private static readonly object Sync = new();
    private static bool _ready;
    private static DateTimeOffset _lastSave = DateTimeOffset.MinValue;

    /// <summary>O replay buffer está ligado?</summary>
    public static bool Ready
    {
        get
        {
            lock (Sync)
            {
                return _ready;
            }
        }
    }

    public static void SetReady(bool ready)
    {
        lock (Sync)
        {
            _ready = ready;
        }
    }

    /// <summary>Reserva um salvamento; falso se o último foi há menos de <see cref="Cooldown"/>.</summary>
    public static bool TryBeginSave()
    {
        lock (Sync)
        {
            var now = DateTimeOffset.UtcNow;
            if (now - _lastSave < Cooldown)
            {
                return false;
            }

            _lastSave = now;
            return true;
        }
    }

    /// <summary>Só o replay buffer (sem clipes contínuos), até 1280x720 a 15 fps, com o áudio do jogo.</summary>
    public static VideoClipOptions Options(ScriptContext ctx)
    {
        var options = VideoClipOptions.ReplayOnly(ReplaySeconds) with { IncludeAudio = true };
        return string.IsNullOrWhiteSpace(WindowTitle)
            ? options with { Session = ctx.Session.Id }
            : options with { WindowTitle = WindowTitle };
    }

    /// <summary>Algo marcante aconteceu: pede um replay à ação "salvar-momento" (se o buffer estiver ligado).</summary>
    public static void Trigger(ScriptContext ctx, string reason)
    {
        if (!Ready)
        {
            ctx.Log.Debug($"momento ignorado (replay desligado): {reason}");
            return;
        }

        ctx.Actions.Run("salvar-momento", ActionArgs.Of(("motivo", reason)));
    }
}
