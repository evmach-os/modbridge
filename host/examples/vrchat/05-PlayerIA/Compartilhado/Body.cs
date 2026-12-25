// Body — o corpo do Player IA no VRChat: andar, virar, pular, emotes e parâmetros do avatar, tudo pelo OSC.
//
// O OSC é como um controle: "aperte para a frente por 0,6 s", "gire o analógico", "pule". Não há posição, não há
// "ande até ali" nem "olhe para tal direção" (player.look é só RELATIVO no VRChat: TurnAsync(graus)). Por isso:
// - andar é em PASSOS curtos (StepAsync: 0,6 s para a frente, o jogo solta sozinho logo depois), e quem anda confere
//   entre os passos: a visão (parede? gente na frente?) e a velocidade do avatar (saiu do lugar? — Avatar.SpeedSince);
// - virar é relativo (+ direita, − esquerda); o giro é por tempo, então o ângulo real varia com o FPS;
// - emote = VRCEmote n por alguns segundos e volta a 0 (nos avatares padrão: 1 acenar, 2 aplaudir, 3 apontar,
//   4 comemorar, 5 dançar); parâmetro = um parâmetro gravável do avatar por alguns segundos, e volta ao valor de antes.
// Tudo que fala com o jogo pode lançar ModBridgeException: quem chama (as habilidades) trata. StopAsync e a volta do
// emote usam um token próprio e curto (o do plano pode já estar cancelado).

public enum StepOutcome
{
    /// <summary>Andou (a velocidade subiu).</summary>
    Walked,

    /// <summary>Apertou para a frente, mas não saiu do lugar (parede, móvel, gente).</summary>
    Blocked,

    /// <summary>O avatar não manda velocidade: não dá para saber.</summary>
    Unknown,
}

public static class Body
{
    public static readonly TimeSpan StepTime = TimeSpan.FromMilliseconds(600);
    public static readonly TimeSpan EmoteTime = TimeSpan.FromSeconds(3);
    private const double StuckSpeed = 0.3;

    private static readonly string[] EmoteNames = ["", "acenar", "aplaudir", "apontar", "comemorar", "dançar"];

    private static readonly object Sync = new();
    private static bool _noTurning;

    public static bool CanWalk(ScriptContext ctx) => ctx.Session.Capabilities.Has(CapabilityNames.PlayerMovement);

    public static bool CanTurn(ScriptContext ctx)
    {
        lock (Sync)
        {
            return !_noTurning && ctx.Session.Capabilities.Has(CapabilityNames.PlayerLook);
        }
    }

    public static bool CanJump(ScriptContext ctx) => ctx.Session.Capabilities.Has(CapabilityNames.PlayerJump);

    public static bool CanGesture(ScriptContext ctx) => ctx.Session.Capabilities.Has(CapabilityNames.EntityParameters);

    /// <summary>"dançar" para 5; "emote 9" para números fora da lista.</summary>
    public static string EmoteName(int emote) =>
        emote > 0 && emote < EmoteNames.Length ? EmoteNames[emote] : $"emote {emote}";

    /// <summary>Número do emote pelo nome ("dançar", "dancar", "acena") ou pelo número ("5"); nulo se não reconhecer.</summary>
    public static int? ParseEmote(string? text)
    {
        var value = (text ?? string.Empty).Trim();
        if (int.TryParse(value, out var number))
        {
            return number is > 0 and < 256 ? number : null;
        }

        var compare = System.Globalization.CultureInfo.InvariantCulture.CompareInfo;
        const System.Globalization.CompareOptions loose =
            System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace;
        for (var i = 1; i < EmoteNames.Length; i++)
        {
            // "acena", "dança", "aplausos": basta começar igual (4 letras).
            var name = EmoteNames[i];
            var prefix = Math.Min(4, Math.Min(name.Length, value.Length));
            if (prefix >= 4 && compare.Compare(name, 0, prefix, value, 0, prefix, loose) == 0)
            {
                return i;
            }
        }

        return null;
    }

    /// <summary>
    /// Um passo: "para a frente" por 0,6 s (a duração passa um pouco: o próximo passo chega antes de o jogo soltar) e a
    /// velocidade durante o passo diz se saiu do lugar.
    /// </summary>
    public static async Task<StepOutcome> StepAsync(ScriptContext ctx, bool run, CancellationToken ct)
    {
        var started = DateTimeOffset.UtcNow;
        await ctx.Session.Player.SetMovementAsync(forward: 1, sprint: run, duration: StepTime + TimeSpan.FromMilliseconds(200), ct: ct);
        await Task.Delay(StepTime, ct);
        return Avatar.SpeedSince(started + TimeSpan.FromMilliseconds(150)) is not { } speed
            ? StepOutcome.Unknown
            : speed < StuckSpeed ? StepOutcome.Blocked : StepOutcome.Walked;
    }

    /// <summary>Giro relativo (+ direita, − esquerda). Falso se não girou (sem player.look, ou o jogo recusou).</summary>
    public static async Task<bool> TurnAsync(ScriptContext ctx, double degrees, CancellationToken ct)
    {
        if (Math.Abs(degrees) < 1 || !CanTurn(ctx))
        {
            return false;
        }

        try
        {
            await ctx.Session.Player.TurnAsync((float)Math.Clamp(degrees, -180, 180), ct: ct);
        }
        catch (ModBridgeInvalidArgumentException ex)
        {
            lock (Sync)
            {
                _noTurning = true;
            }

            ctx.Log.Warn($"o jogo não aceitou giro relativo ({ex.Message}); o anfitrião segue sem virar.");
            return false;
        }

        // O giro do VRChat é por tempo (segura o analógico): um respiro antes do próximo comando.
        await Task.Delay(TimeSpan.FromMilliseconds(250 + (Math.Abs(degrees) * 3)), ct);
        return true;
    }

    public static async Task<bool> JumpAsync(ScriptContext ctx, CancellationToken ct)
    {
        if (!CanJump(ctx))
        {
            return false;
        }

        await ctx.Session.Player.JumpAsync(ct: ct);
        return true;
    }

    /// <summary>Solta o movimento (token próprio e curto: serve também quando o plano foi cancelado).</summary>
    public static async Task StopAsync(ScriptContext ctx)
    {
        if (!CanWalk(ctx))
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

    /// <summary>Emote: VRCEmote = n, espera, volta a 0 (mesmo se cancelado). Falso sem entity.parameters.</summary>
    public static async Task<bool> EmoteAsync(ScriptContext ctx, int emote, TimeSpan duration, CancellationToken ct)
    {
        if (emote <= 0 || !CanGesture(ctx))
        {
            return false;
        }

        try
        {
            await ctx.Session.World.SetEntityParameterAsync(Avatar.EmoteParameter, emote, ct: ct);
            await Task.Delay(duration, ct);
        }
        finally
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try
            {
                await ctx.Session.World.SetEntityParameterAsync(Avatar.EmoteParameter, 0, ct: timeout.Token);
            }
            catch (Exception ex) when (ex is ModBridgeException or OperationCanceledException or ObjectDisposedException)
            {
                // O VRChat solta o emote sozinho quando ele acaba.
            }
        }

        return true;
    }

    /// <summary>
    /// Um parâmetro gravável do avatar com <paramref name="value"/> por um tempo, e de volta ao valor de antes (se ele
    /// era conhecido). Falso sem entity.parameters.
    /// </summary>
    public static async Task<bool> PulseParameterAsync(ScriptContext ctx, string name, object value, TimeSpan duration, CancellationToken ct)
    {
        if (!CanGesture(ctx))
        {
            return false;
        }

        var before = Avatar.ParameterValue(name);
        try
        {
            await ctx.Session.World.SetEntityParametersAsync(null, name, value, ct);
            await Task.Delay(duration, ct);
        }
        finally
        {
            if (before is not null)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try
                {
                    await ctx.Session.World.SetEntityParametersAsync(null, name, before, timeout.Token);
                }
                catch (Exception ex) when (ex is ModBridgeException or OperationCanceledException or ObjectDisposedException)
                {
                    ctx.Log.Debug($"não deu para voltar {name}: {ex.Message}");
                }
            }
        }

        return true;
    }
}
