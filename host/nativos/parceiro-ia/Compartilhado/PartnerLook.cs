// PartnerLook — a parte da APARÊNCIA que o script controla (protocolo 1.6): a ANTENA e a cara de "pensando".
//
// A viseira dele é uma tela com expressões em pixel art, e o jogo escolhe sozinho pela ação (atacando → bravo,
// seguindo → feliz, parado → descansando zZ, minerando/fabricando → concentrado, levou dano → dor, vida baixa → triste,
// ganhou item → surpreso, curou com minério → coração, falando → boca mexendo). O script só FORÇA o que o jogo não sabe:
// - ANTENA: "on" (acesa, verde-ciano) = a IA está conectada; "blink" = a IA está pensando agora; "off" (cinza) = sem
//   IA. O padrão do jogo é "off": quem liga é este nativo — o Principal confere o motor a cada 10 s
//   (KeepAntennaAsync) e o cérebro de IA pisca durante o ciclo (ThinkingAsync → DoneThinkingAsync);
// - "thinking" (… animado) enquanto a IA responde, por no máximo 30 s; no fim, "auto" devolve a cara ao jogo.
// Tudo por Companions.ExpressAsync (ação "expression", capacidade companion.control). Só chama o jogo quando muda.
// Jogo sem a ação (ModBridge antes do 0.3.6): um aviso e nunca mais tenta. Desligado: a viseira é do jogo (apagada).

public static class PartnerLook
{
    /// <summary>Quanto dura a cara de "pensando" (se a resposta não chegar antes).</summary>
    private static readonly TimeSpan ThinkingFor = TimeSpan.FromSeconds(30);

    /// <summary>Mesmo sem mudança, a antena é reenviada a cada tanto.</summary>
    private static readonly TimeSpan ResendEvery = TimeSpan.FromMinutes(1);

    private static readonly object Sync = new();
    private static string? _antenna;
    private static DateTimeOffset _sentAt = DateTimeOffset.MinValue;
    private static bool _unsupported;
    private static DateTimeOffset _thinkingSince = DateTimeOffset.MinValue;

    /// <summary>Antena acesa se o motor de IA está no ar, apagada se não (não mexe enquanto a IA está pensando).</summary>
    public static async Task KeepAntennaAsync(ScriptContext ctx, string id, CancellationToken ct)
    {
        var up = await ctx.Ai().IsAvailableAsync(ct); // resposta guardada por alguns segundos: barato
        lock (Sync)
        {
            if (DateTimeOffset.UtcNow - _thinkingSince < ThinkingFor + TimeSpan.FromSeconds(15))
            {
                return; // pensando: a antena pisca (DoneThinkingAsync volta ao normal)
            }
        }

        await SetAsync(ctx, id, null, null, up ? CompanionAntenna.On : CompanionAntenna.Off, ct);
    }

    /// <summary>O cérebro de IA começou a pensar: cara de "pensando" e antena piscando.</summary>
    public static Task ThinkingAsync(ScriptContext ctx, string id, CancellationToken ct)
    {
        lock (Sync)
        {
            _thinkingSince = DateTimeOffset.UtcNow;
        }

        return SetAsync(ctx, id, CompanionFaces.Thinking, ThinkingFor, CompanionAntenna.Blink, ct);
    }

    /// <summary>A IA respondeu (ou não: <paramref name="aiAnswered"/> falso = caiu no Fallback): a cara volta ao jogo e a antena acende ou apaga.</summary>
    public static Task DoneThinkingAsync(ScriptContext ctx, string id, bool aiAnswered, CancellationToken ct)
    {
        lock (Sync)
        {
            _thinkingSince = DateTimeOffset.MinValue;
        }

        return SetAsync(ctx, id, CompanionFaces.Auto, null, aiAnswered ? CompanionAntenna.On : CompanionAntenna.Off, ct);
    }

    // Manda a expressão/antena; sem expressão, só se a antena mudou. Nunca lança (um "não" do jogo vira log).
    private static async Task SetAsync(ScriptContext ctx, string id, string? face, TimeSpan? duration, string antenna, CancellationToken ct)
    {
        if (!PartnerGame.IsMinecraft)
        {
            return; // a viseira e a antena são do robô do Minecraft (no Skyrim, uma pessoa: sem cara de "pensando")
        }

        lock (Sync)
        {
            // Sem mudança, só reenvia a cada minuto (ex.: ao religar, o jogo pode ter apagado a antena).
            if (_unsupported || (face is null && antenna == _antenna && DateTimeOffset.UtcNow - _sentAt < ResendEvery))
            {
                return;
            }
        }

        if (Partner.PoweredOff || !ctx.Session.Capabilities.Has(CapabilityNames.CompanionControl))
        {
            return;
        }

        try
        {
            await ctx.Session.Companions.ExpressAsync(id, face, duration, antenna, ct);
            lock (Sync)
            {
                _antenna = antenna;
                _sentAt = DateTimeOffset.UtcNow;
            }
        }
        catch (ModBridgeException ex) when (ex is CapabilityMissingException or ModBridgeInvalidArgumentException)
        {
            lock (Sync)
            {
                _unsupported = true;
            }

            Partner.WarnOnce(ctx, "semExpressao", $"o jogo não muda a viseira/antena do parceiro ({ex.Message}); precisa do ModBridge 0.3.6 (protocolo 1.6).");
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"expressão/antena recusada agora: {ex.Message}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            ctx.Log.Debug("o jogo demorou a responder à expressão/antena.");
        }
    }
}
