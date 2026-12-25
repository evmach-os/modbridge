// Vision — os olhos do Player IA: print da janela do VRChat + modelo de imagem (IA local), só quando é útil e com
// intervalo.
//
// O OSC não diz nada do mundo (nem posição, nem quem está perto). O caminho é olhar a tela como uma pessoa olharia:
// ctx.Ai().WithScreen() tira o print da janela do jogo pelo bridge (media.screen) e o modelo responde num JSON tipado
// (Sight, abaixo) três perguntas — "tem gente na frente?", "parede/obstáculo à frente?", "onde parece interessante?" —
// mais os nomes legíveis acima das cabeças e uma descrição curta.
//
// Quando olha (sempre por LookAsync, que respeita o intervalo):
// - antes de andar (habilidade andar, a cada 2 passos) e ao virar "para onde parece interessante"/"para a gente";
// - procurando gente quando está sozinho, ou conferindo se a pessoa ainda está ali durante uma conversa (principal);
// - a ação olhar (forçado).
// Um olhar vale por "intervaloVisao" segundos (padrão 8): dentro disso, quem pede recebe o último (não tira outro print).
// Um olhar por vez; prioridade baixa no motor (a conversa passa na frente). Sem media.screen, com a opção usarVisao
// desligada ou sem IA: nulo — quem chama segue "às cegas".

/// <summary>Um lado, para onde está a gente ou para onde ir.</summary>
public enum Lado
{
    Nenhum,
    Esquerda,
    Frente,
    Direita,
    Atras,
}

/// <summary>A resposta do modelo de imagem (o esquema JSON sai do tipo; nomes em camelCase).</summary>
/// <param name="Pessoas">Quantos avatares de OUTRAS pessoas aparecem.</param>
/// <param name="GentePerto">Alguém a menos de ~3 m (perto o bastante para conversar).</param>
/// <param name="OndeGente">Onde está a maioria das pessoas.</param>
/// <param name="Obstaculo">Parede, móvel ou outro obstáculo bem à frente, a menos de ~2 m.</param>
/// <param name="Interessante">Para onde parece mais interessante andar.</param>
/// <param name="Nomes">Nomes legíveis nas plaquinhas acima das cabeças.</param>
/// <param name="Descricao">O lugar, em poucas palavras.</param>
public sealed record Sight(int Pessoas, bool GentePerto, Lado OndeGente, bool Obstaculo, Lado Interessante, List<string> Nomes, string Descricao);

/// <summary>Um olhar: o que viu, quando e por quê.</summary>
public sealed record Seen(Sight Sight, DateTimeOffset At, string Reason);

public static class Vision
{
    private const string Role =
        "Você é os olhos de um jogador de VRChat (visão em primeira pessoa). Responda só com o JSON pedido e não invente: "
        + "na dúvida, 0, falso, nenhum ou lista vazia.";

    private const string Question =
        "Olhe o print da tela do VRChat (primeira pessoa) e responda: pessoas = quantos avatares de OUTRAS pessoas aparecem "
        + "(ignore o seu próprio reflexo em espelhos, menus, o chatbox e o HUD); gentePerto = alguém a menos de uns 3 metros, "
        + "perto o bastante para conversar; ondeGente = onde está a maioria das pessoas (esquerda, frente, direita ou "
        + "nenhum); obstaculo = parede, móvel ou outro obstáculo bem à frente, a menos de uns 2 metros (andar para a frente "
        + "bateria); interessante = para onde parece mais interessante andar (esquerda, frente, direita ou atras; nunca "
        + "para o obstáculo); nomes = nomes legíveis nas plaquinhas acima das cabeças (só os que dá para ler com certeza); "
        + "descricao = o lugar em até 12 palavras.";

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly object Sync = new();
    private static Seen? _last;
    private static DateTimeOffset _lastTry = DateTimeOffset.MinValue;
    private static DateTimeOffset _lastWarn = DateTimeOffset.MinValue;

    /// <summary>O último olhar (nulo se ainda não olhou).</summary>
    public static Seen? Last
    {
        get
        {
            lock (Sync)
            {
                return _last;
            }
        }
    }

    /// <summary>A visão pode funcionar (opção ligada e a sessão tem media.screen)?</summary>
    public static bool Enabled(ScriptContext ctx) =>
        Settings.Current.UseVision && ctx.Session.Capabilities.Has(CapabilityNames.MediaScreen);

    /// <summary>O último olhar, se tiver no máximo <paramref name="maxAge"/>; senão nulo.</summary>
    public static Seen? Recent(TimeSpan maxAge)
    {
        var last = Last;
        return last is not null && DateTimeOffset.UtcNow - last.At <= maxAge ? last : null;
    }

    /// <summary>
    /// Um olhar com no máximo um intervalo da visão de idade: o último, se ainda vale; senão um print novo (se o intervalo
    /// desde a última tentativa já passou). <paramref name="force"/> = um print novo agora (ação olhar). Nulo = sem visão.
    /// </summary>
    public static async Task<Seen?> LookAsync(ScriptContext ctx, string reason, bool force, CancellationToken ct)
    {
        if (!Enabled(ctx))
        {
            return null;
        }

        var interval = Settings.Current.VisionInterval;
        if (!force && Recent(interval) is { } fresh)
        {
            return fresh;
        }

        await Gate.WaitAsync(ct);
        try
        {
            var now = DateTimeOffset.UtcNow;
            if (!force)
            {
                // Quem esperou na porta pode já ter o olhar novo; e nunca mais de um print por intervalo.
                if (Recent(interval) is { } meanwhile)
                {
                    return meanwhile;
                }

                lock (Sync)
                {
                    if (now - _lastTry < interval)
                    {
                        return _last;
                    }
                }
            }

            lock (Sync)
            {
                _lastTry = now;
            }

            Sight sight;
            try
            {
                sight = await ctx.Ai()
                    .Prompt(Question)
                    .WithSystem(Role)
                    .WithScreen()
                    .Priority(-1)
                    .Tag("visao")
                    .Timeout(TimeSpan.FromSeconds(30))
                    .DecideAsync<Sight>(ct);
            }
            catch (AiException ex)
            {
                WarnThrottled(ctx, $"a visão não respondeu ({ex.Message}); segue às cegas.");
                return null;
            }

            var seen = new Seen(Normalize(sight), DateTimeOffset.UtcNow, reason);
            lock (Sync)
            {
                _last = seen;
            }

            Social.SeenByVision(seen.Sight, seen.At);
            ctx.Log.Debug($"visão ({reason}): {Describe(seen)}");
            return seen;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            WarnThrottled(ctx, $"a visão falhou ({ex.Message}); segue às cegas.");
            return null;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>"2 pessoas (perto, à frente); sem obstáculo; interessante: esquerda — sala com espelho".</summary>
    public static string Describe(Seen seen)
    {
        var s = seen.Sight;
        var people = s.Pessoas == 0
            ? "ninguém à vista"
            : $"{s.Pessoas} pessoa(s) ({(s.GentePerto ? "alguém perto" : "longe")}, {Side(s.OndeGente)})";
        var names = s.Nomes.Count > 0 ? $"; nomes lidos: {string.Join(", ", s.Nomes)}" : string.Empty;
        return $"{people}; {(s.Obstaculo ? "OBSTÁCULO à frente" : "caminho livre à frente")}; interessante: {Side(s.Interessante)}{names}"
            + (s.Descricao.Length > 0 ? $" — {s.Descricao}" : string.Empty);
    }

    /// <summary>O último olhar em texto, com a idade (vazio se não há ou tem mais de 2 min) — para a IA.</summary>
    public static string Describe(DateTimeOffset now)
    {
        var last = Last;
        return last is null || now - last.At > TimeSpan.FromMinutes(2)
            ? string.Empty
            : $"há {Social.Ago(now - last.At)}: {Describe(last)}";
    }

    public static string Side(Lado side) => side switch
    {
        Lado.Esquerda => "à esquerda",
        Lado.Frente => "à frente",
        Lado.Direita => "à direita",
        Lado.Atras => "atrás",
        _ => "nenhum lado",
    };

    private static Sight Normalize(Sight sight)
    {
        var people = Math.Clamp(sight.Pessoas, 0, 40);
        var names = (sight.Nomes ?? [])
            .Select(n => Social.Clean(n))
            .Where(n => n.Length >= 2)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(5)
            .ToList();
        var description = (sight.Descricao ?? string.Empty).ReplaceLineEndings(" ").Trim();
        if (description.Length > 120)
        {
            description = description[..120].Trim() + "…";
        }

        return people == 0
            ? new Sight(0, false, Lado.Nenhum, sight.Obstaculo, sight.Interessante, [], description)
            : new Sight(people, sight.GentePerto, sight.OndeGente, sight.Obstaculo, sight.Interessante, names, description);
    }

    private static void WarnThrottled(ScriptContext ctx, string message)
    {
        lock (Sync)
        {
            var now = DateTimeOffset.UtcNow;
            if (now - _lastWarn < TimeSpan.FromMinutes(1))
            {
                return;
            }

            _lastWarn = now;
        }

        ctx.Log.Warn(message);
    }
}
