// Guide — estado compartilhado do guia (pausa) e os "verbos" do passeio: andar, girar, pular, narrar, emote.
//
// Pausa: um TaskCompletionSource que fica pendente enquanto o passeio está pausado. O passeio chama
// WaitWhilePausedAsync antes de cada fala e de cada trecho de caminhada; pausar/retomar vem de qualquer lugar —
// do toggle do avatar (Eventos/), do botão "Executar ação" (Acoes/Sincronas/) ou de ficar AFK.
//
// Tudo que fala com o jogo trata ModBridgeException aqui dentro: no VRChat, girar é só relativo (TurnAsync) e o
// chatbox tem limite (uma mensagem a cada 1,5 s); no mock e em outros jogos, o que faltar só vira aviso no log.
// Os componentes rodam em filas diferentes (e o passeio em segundo plano), por isso há lock.

public static class Guide
{
    /// <summary>Parâmetro bool do avatar que pausa (true) e retoma (false) o passeio.</summary>
    public const string PauseParameter = "MB_Pausar";

    public const string AfkParameter = "AFK";
    public const string EmoteParameter = "VRCEmote";

    public static readonly TimeSpan ChatInterval = TimeSpan.FromSeconds(1.5);
    public static readonly TimeSpan EmoteDuration = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan WalkChunk = TimeSpan.FromMilliseconds(500);

    private static readonly object Sync = new();
    private static readonly SemaphoreSlim ChatGate = new(1, 1);
    private static DateTimeOffset _lastChat = DateTimeOffset.MinValue;
    private static bool _paused;
    private static string _pauseReason = string.Empty;
    private static TaskCompletionSource _resumed = CompletedSignal();
    private static bool _freshStart;
    private static bool _noTurning;

    /// <summary>O passeio está pausado?</summary>
    public static bool IsPaused
    {
        get
        {
            lock (Sync)
            {
                return _paused;
            }
        }
    }

    /// <summary>Quem pausou (vazio se não está pausado).</summary>
    public static string PauseReason
    {
        get
        {
            lock (Sync)
            {
                return _pauseReason;
            }
        }
    }

    /// <summary>Pausa ou retoma. Falso se já estava assim (nada mudou).</summary>
    public static bool SetPaused(bool paused, string reason)
    {
        lock (Sync)
        {
            if (_paused == paused)
            {
                return false;
            }

            _paused = paused;
            _pauseReason = paused ? reason : string.Empty;
            if (paused)
            {
                _resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            else
            {
                _resumed.TrySetResult();
            }

            return true;
        }
    }

    /// <summary>
    /// Pausa/retoma e avisa (log + chatbox); ao pausar, solta o movimento. Síncrono: serve para ações síncronas e
    /// handlers (as chamadas ao jogo vão com ctx.Fire).
    /// </summary>
    public static void ApplyPause(ScriptContext ctx, bool paused, string reason)
    {
        if (!SetPaused(paused, reason))
        {
            return;
        }

        ctx.Log.Info(paused ? $"passeio pausado ({reason})." : $"passeio retomado ({reason}).");
        if (paused)
        {
            ctx.Fire(() => StopWalkingAsync(ctx), "soltar o movimento");
        }

        var text = paused ? "Pausa rápida no passeio..." : "Continuando o passeio!";
        ctx.Fire(() => NarrateAsync(ctx, text, ctx.CancellationToken), "aviso de pausa");
    }

    /// <summary>Espera enquanto o passeio estiver pausado (retorna na hora se não estiver).</summary>
    public static async Task WaitWhilePausedAsync(ScriptContext ctx, CancellationToken ct)
    {
        Task signal;
        lock (Sync)
        {
            signal = _resumed.Task;
        }

        if (signal.IsCompleted)
        {
            return;
        }

        ctx.Log.Debug("passeio parado esperando retomar...");
        await signal.WaitAsync(ct);
    }

    /// <summary>Pede que o próximo passeio comece da primeira parada (ação "encerrar-passeio").</summary>
    public static void RequestFreshStart()
    {
        lock (Sync)
        {
            _freshStart = true;
        }
    }

    /// <summary>Consome o pedido de recomeço. Verdadeiro se havia um.</summary>
    public static bool TakeFreshStart()
    {
        lock (Sync)
        {
            var value = _freshStart;
            _freshStart = false;
            return value;
        }
    }

    /// <summary>Anda para a frente por <paramref name="duration"/>, em trechos curtos que respeitam a pausa.</summary>
    public static async Task WalkAsync(ScriptContext ctx, TimeSpan duration, CancellationToken ct)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerMovement))
        {
            return;
        }

        var remaining = duration;
        while (remaining > TimeSpan.Zero)
        {
            await WaitWhilePausedAsync(ctx, ct);
            var chunk = remaining < WalkChunk ? remaining : WalkChunk;

            // A duração passa um pouco do trecho: o próximo comando chega antes de o jogo soltar (sem engasgo), e se
            // o script parar o avatar para sozinho logo depois.
            await ctx.Session.Player.SetMovementAsync(forward: 1, duration: chunk + TimeSpan.FromMilliseconds(200), ct: ct);
            await Task.Delay(chunk, ct);
            remaining -= chunk;
        }

        await ctx.Session.Player.StopAsync(ct: ct);
    }

    /// <summary>Giro relativo (o único que o VRChat aceita). Se o jogo recusar, avisa uma vez e segue sem girar.</summary>
    public static async Task TurnAsync(ScriptContext ctx, float degrees, CancellationToken ct)
    {
        if (degrees == 0 || !ctx.Session.Capabilities.Has(CapabilityNames.PlayerLook))
        {
            return;
        }

        lock (Sync)
        {
            if (_noTurning)
            {
                return;
            }
        }

        try
        {
            await ctx.Session.Player.TurnAsync(degrees, ct: ct);
        }
        catch (ModBridgeInvalidArgumentException ex)
        {
            lock (Sync)
            {
                _noTurning = true;
            }

            ctx.Log.Warn($"o jogo não aceitou giro relativo ({ex.Message}); o passeio segue sem girar.");
        }
    }

    public static async Task JumpAsync(ScriptContext ctx, CancellationToken ct)
    {
        if (ctx.Session.Capabilities.Has(CapabilityNames.PlayerJump))
        {
            await ctx.Session.Player.JumpAsync(ct: ct);
        }
    }

    /// <summary>
    /// Uma fala no chatbox, respeitando o limite de 1 mensagem a cada 1,5 s (espera o que faltar). Sem player.chat,
    /// a fala só vai para o log.
    /// </summary>
    public static async Task NarrateAsync(ScriptContext ctx, string text, CancellationToken ct)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerChat))
        {
            ctx.Log.Info($"(guia) {text}");
            return;
        }

        await ChatGate.WaitAsync(ct);
        try
        {
            var wait = _lastChat + ChatInterval - DateTimeOffset.UtcNow;
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, ct);
            }

            var message = text.Length <= 144 ? text : text[..143] + "…";
            await ctx.Session.Player.ChatAsync(message, ct: ct);
            _lastChat = DateTimeOffset.UtcNow;
            ctx.Log.Info($"(guia) {message}");
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"o chatbox recusou a fala: {ex.Message}");
        }
        finally
        {
            ChatGate.Release();
        }
    }

    /// <summary>Tempo para ler uma fala antes da próxima (entre 2,5 e 6 s).</summary>
    public static TimeSpan ReadingTime(string text) =>
        TimeSpan.FromMilliseconds(Math.Clamp(text.Length * 60, 2500, 6000));

    /// <summary>
    /// Emote do avatar: VRCEmote = n, espera, volta a 0 (mesmo se cancelado). Sem entity.parameters, não faz nada.
    /// </summary>
    public static async Task PlayEmoteAsync(ScriptContext ctx, int emote, CancellationToken ct)
    {
        if (emote <= 0 || !ctx.Session.Capabilities.Has(CapabilityNames.EntityParameters))
        {
            return;
        }

        try
        {
            await ctx.Session.World.SetEntityParametersAsync(null, EmoteParameter, emote, ct);
            await Task.Delay(EmoteDuration, ct);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"o emote {emote} não tocou: {ex.Message}");
        }
        finally
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try
            {
                await ctx.Session.World.SetEntityParametersAsync(null, EmoteParameter, 0, timeout.Token);
            }
            catch (Exception ex) when (ex is ModBridgeException or OperationCanceledException or ObjectDisposedException)
            {
                // O VRChat solta o emote sozinho quando ele acaba.
            }
        }
    }

    /// <summary>Solta o movimento (com token próprio e curto: serve também quando o passeio foi cancelado).</summary>
    public static async Task StopWalkingAsync(ScriptContext ctx)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerMovement))
        {
            return;
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await ctx.Session.Player.StopAsync(ct: timeout.Token);
        }
        catch (Exception ex) when (ex is ModBridgeException or OperationCanceledException or ObjectDisposedException)
        {
            ctx.Log.Debug($"não deu para soltar o movimento: {ex.Message}");
        }
    }

    private static TaskCompletionSource CompletedSignal()
    {
        var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        signal.SetResult();
        return signal;
    }
}
