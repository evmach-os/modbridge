// PartnerControl — a REGRA DE CONTROLE do jogo (protocolo 1.9, CONTRACTS §22.5) e o "combate antes de comentário".
//
// O jogo sempre pode retomar o corpo dele/dela: uma cena, um diálogo, uma missão, o carregamento de uma célula ou a
// queda (no Skyrim, a companheira essencial "sangrando" no chão). Quando isso acontece, o jogo emite
// companion.control_released (data "cause") e responde UNAVAILABLE a toda ordem até o companion.control_restored. O
// parceiro NÃO briga com o jogo: enquanto o jogo segura (GameHolds), o Principal, os comandos e o cérebro de IA não
// mandam nada; quando o jogo solta, o Principal entra de novo no modo escolhido (re-emite o "seguir") e retoma a
// tarefa que foi interrompida (Partner.TakeResumable). A ordem anterior não volta sozinha no jogo: quem decide é o host.
// Duas vias, idempotentes: os eventos (Eventos/companion.control_released, control_restored) e o estado do jogo, lido
// pelo Principal a cada 0,4 s (extra["control"] = "game"/"host", extra["control_cause"]) — se um evento se perder, ou
// o projeto começar com ela presa numa cena.
// No Minecraft só a queda tira o controle, e ela já é o "desligado" de sempre (Compartilhado/PartnerPower.cs): lá esta
// regra só confirma o que o desligamento já faz.
//
// COMBATE ANTES DE COMENTÁRIO (PLANO-SKYRIM §9): um comentário que não é resposta a ninguém (o lugar novo, a missão que
// mudou) não sai no meio de uma briga — fica guardado (Postpone) e o Principal o solta quando a calma volta
// (TakeComment). Um comentário velho (mais de 2 min) é esquecido: já não faz sentido.

public static class PartnerControl
{
    /// <summary>Um comentário guardado fica válido por isto.</summary>
    public static readonly TimeSpan CommentLife = TimeSpan.FromMinutes(2);

    private static readonly object Gate = new();
    private static string? _cause;
    private static DateTimeOffset _since;
    private static (string Text, DateTimeOffset At)? _comment;

    /// <summary>O jogo está com o corpo dele/dela agora (cena, diálogo, queda...)?</summary>
    public static bool GameHolds
    {
        get
        {
            lock (Gate)
            {
                return _cause is not null;
            }
        }
    }

    /// <summary>Por que o jogo segura ("dialogue", "scene", "load", "downed", "game"); nulo = o host manda.</summary>
    public static string? Cause
    {
        get
        {
            lock (Gate)
            {
                return _cause;
            }
        }
    }

    /// <summary>Há quanto tempo o jogo segura (zero = não segura).</summary>
    public static TimeSpan HeldFor
    {
        get
        {
            lock (Gate)
            {
                return _cause is null ? TimeSpan.Zero : DateTimeOffset.UtcNow - _since;
            }
        }
    }

    /// <summary>O jogo pegou o corpo. Verdadeiro só na primeira vez (para avisar uma vez).</summary>
    public static bool Release(string? cause)
    {
        lock (Gate)
        {
            var news = _cause is null;
            _cause = string.IsNullOrWhiteSpace(cause) ? "game" : cause.Trim();
            if (news)
            {
                _since = DateTimeOffset.UtcNow;
            }

            if (news)
            {
                Partner.Current = null; // ao voltar, o Principal entra de novo no modo escolhido
            }

            return news;
        }
    }

    /// <summary>O jogo soltou o corpo. Verdadeiro se segurava (para avisar uma vez); pede para seguir de novo.</summary>
    public static bool Restore()
    {
        bool was;
        lock (Gate)
        {
            was = _cause is not null;
            _cause = null;
        }

        if (was)
        {
            Partner.Current = null;
            Partner.RequestFollow();
        }

        return was;
    }

    /// <summary>
    /// Confere o estado do jogo (extra["control"]): "game" → segura (com a causa de extra["control_cause"]); "host" →
    /// solta. Um jogo que não manda o campo não muda nada. Devolve se o jogo segura agora.
    /// </summary>
    public static bool Sync(ScriptContext ctx, EntityState companion)
    {
        if (companion.Extra.TryGetValue("control", out var control))
        {
            var who = control.AsString();
            if (who == "game")
            {
                var cause = companion.Extra.TryGetValue("control_cause", out var c) ? c.AsString() : null;
                if (Release(cause))
                {
                    ctx.Log.Info($"o jogo está com {Partner.Name} ({Cause}): o ModBridge espera ele soltar, sem mandar ordens.");
                }
            }
            else if (who == "host" && Restore())
            {
                ctx.Log.Info($"o jogo soltou {Partner.Name}: de volta ao modo {Partner.Describe(Partner.ChosenMode)}.");
            }
        }

        return GameHolds;
    }

    /// <summary>A causa em palavras, para o log e as falas.</summary>
    public static string Describe(string? cause) => cause switch
    {
        "dialogue" => "um diálogo",
        "scene" => "uma cena",
        "load" => "um carregamento",
        "downed" => "a queda",
        null or "" => "o jogo",
        _ => $"o jogo ({cause})",
    };

    // ------------------------------------------------------------------ combate antes de comentário

    /// <summary>Está brigando agora (defender, recuar, ficar perto sem arma ou o reflexo com o corpo)?</summary>
    public static bool Fighting(ScriptContext ctx) =>
        Partner.Current is PartnerState.Defend or PartnerState.Retreat or PartnerState.Cover || Partner.ReflexHolds(ctx);

    /// <summary>Guarda um comentário para depois da briga (o mais novo substitui o anterior).</summary>
    public static void Postpone(string text)
    {
        lock (Gate)
        {
            _comment = (text, DateTimeOffset.UtcNow);
        }
    }

    /// <summary>
    /// O comentário guardado, se já pode sair (sem briga, sem o jogo segurando) e ainda vale; nulo = nenhum. Quem pega,
    /// fala.
    /// </summary>
    public static string? TakeComment(ScriptContext ctx)
    {
        if (GameHolds || Fighting(ctx))
        {
            return null;
        }

        lock (Gate)
        {
            if (_comment is not { } comment)
            {
                return null;
            }

            _comment = null;
            return DateTimeOffset.UtcNow - comment.At <= CommentLife ? comment.Text : null;
        }
    }

    /// <summary>
    /// Fala um comentário por conta própria — agora, se está calmo e o jogo não segura; senão, guarda para depois da
    /// briga (Principal: TakeComment). Nunca lança.
    /// </summary>
    public static async Task CommentAsync(ScriptContext ctx, string text, CancellationToken ct)
    {
        if (Partner.CompanionId is not { } id || Partner.PoweredOff)
        {
            return;
        }

        if (GameHolds || Fighting(ctx))
        {
            Postpone(text);
            ctx.Log.Debug($"comentário guardado para depois da briga: {text}");
            return;
        }

        await PartnerTalk.SayAsync(ctx, id, text, ct);
    }
}
