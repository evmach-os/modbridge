// PartnerTalk — falas e animações do parceiro, as frases que dependem da memória (cumprimento, humor, presentes),
// as da mineração e chamadas "seguras" (um "não" do jogo vira log, não erro). Os nomes dos itens em português ficam
// no Compartilhado/PartnerGear.cs.
//
// Animações do companheiro no Minecraft (entidade modbridge:companion): idle, walk, wave, attack, pickup, give,
// talk, sit, dance e celebrate. Nome desconhecido → INVALID_ARGUMENT com a lista. O mock aceita qualquer nome.
// As falas aparecem no chat dos jogadores por perto com o nome em cima dele: "<Nova> texto" (ou "<Nova (Pedro)> texto"
// com mais jogadores no mundo — Compartilhado/PartnerNames.cs).
// Chamadas "seguras": um "não" do jogo (ModBridgeException) ou o prazo da chamada estourado (OperationCanceledException
// sem o nosso token cancelado) viram log, nunca erro.
//
// Afinidade (relação na memória, de -1 a 1): presentes (itens de verdade, protocolo 1.4) sobem, pancadas descem. Ela
// muda o tom das falas — o parceiro não "esquece" quem bateu nele, nem depois de reiniciar o jogo.

public static class PartnerTalk
{
    /// <summary>Gestos do modo ocioso. Ocioso ele não fala: frase periódica só para mostrar que está ativo enche o chat.</summary>
    public static readonly string[] IdleAnimations = ["wave", "dance", "sit", "celebrate"];

    public static readonly string[] DefendLines =
    [
        "Deixa comigo!",
        "Fica atrás de mim!",
        "Ninguém mexe com o meu parceiro!",
    ];

    public static readonly string[] VictoryLines =
    [
        "Esse não volta mais!",
        "Mais um!",
        "Tranquilo, tranquilo.",
    ];

    public static readonly string[] UnarmedLines =
    [
        "Tem {0} ali e eu estou sem arma! Vou ficar colado em você.",
        "{0} chegando e eu de mãos vazias... Fico do seu lado. Me passa uma espada?",
        "Sem arma eu não encaro {0}! Fico perto de você.",
    ];

    /// <summary>Comandos do chat (para "!ajuda"), em duas falas.</summary>
    public static readonly string[] HelpLines =
    [
        "Fale comigo no chat (me chame pelo nome)! Comandos: !marcar <lugar>, !lugares, !ir <lugar>, !esquecer <lugar>, !lembra [palavra], "
        + "!seguir, !coletar, !ficar, !nome <novo>.",
        "Equipamento: !minerar <ferro|carvão|pedra|madeira|minério...> [quantidade], !pegar [item], !me-da <item> [quantidade], "
        + "!inventario, !equipar [item]. Para me dar um item: agachado + clique em mim com ele na mão, ou jogue perto (Q).",
    ];

    /// <summary>Uma opção ao acaso.</summary>
    public static string Pick(string[] options) => options[Random.Shared.Next(options.Length)];

    /// <summary>O que o parceiro diz ao trocar de modo.</summary>
    public static string ModeLine(PartnerState mode) => mode switch
    {
        PartnerState.Follow => "Certo, vou com você!",
        PartnerState.Collect => "Vou catar o que tiver pelo chão e te entregar.",
        PartnerState.Idle => "Vou ficar por aqui, de boa.",
        PartnerState.GoTo => "Já vou!",
        _ => "Entendido!",
    };

    /// <summary>Como o parceiro se sente sobre alguém, pela afinidade (-1 a 1).</summary>
    public static string Feeling(double affinity) => affinity switch
    {
        >= 0.6 => "você é o meu melhor amigo",
        >= 0.25 => "gosto de você",
        > -0.25 => "a gente se dá bem",
        > -0.6 => "ainda estou chateado com você",
        _ => "não confio em você",
    };

    /// <summary>Um complemento ao cumprimento, pelo humor (vazio quando neutro).</summary>
    public static string MoodSuffix(double affinity) => affinity switch
    {
        >= 0.5 => " Que bom te ver!",
        <= -0.3 => " ...Mas não esqueci o que você fez.",
        _ => string.Empty,
    };

    /// <summary>
    /// Agradecimento por um item recebido, já com a afinidade nova. <paramref name="kind"/> = PartnerGear.GiftKind;
    /// <paramref name="slot"/> e <paramref name="equipped"/> = onde o jogo pôs o item (companion.item_received).
    /// </summary>
    public static string ThanksLine(string who, string kind, string name, string slot, bool equipped, double affinity)
    {
        var thanks = kind switch
        {
            "comida" => $"Hmm, {name}! Valeu, {who}!",
            "flor" => $"Uma flor? Obrigado, {who}!",
            _ when equipped && slot == "main" => $"{Capitalize(name)} na mão! Agora sim eu te defendo, {who}.",
            _ when equipped && slot == "off" => $"{Capitalize(name)} na outra mão. Valeu, {who}!",
            _ when equipped => $"Vesti {name}. Ficou ótimo! Valeu, {who}!",
            "equipamento" => $"{Capitalize(name)}! Guardei na mochila, uso quando precisar. Valeu, {who}!",
            _ => $"Guardei {name} na mochila. Valeu, {who}!",
        };
        return affinity >= 0.6 ? thanks + " Você é demais." : thanks;
    }

    /// <summary>Sem arma e com um hostil perto do dono.</summary>
    public static string UnarmedLine(string threat) => string.Format(Pick(UnarmedLines), threat);

    /// <summary>O que ele diz no fim de uma mineração (o "gather" do host: MineResult.FromWork).</summary>
    public static string MineLine(MineResult result, string label)
    {
        var got = result.Items.Count == 0 ? string.Empty : $": {PartnerGear.ListItems(result.Items)}";
        var before = result.Mined > 0 ? $" Antes, minerei {Blocks(result.Mined)}{got}." : string.Empty;
        if (result.Success)
        {
            return result.Mined > 0 ? $"Pronto! Minerei {Blocks(result.Mined)} de {label}{got}." : "Pronto!";
        }

        return result.Reason switch
        {
            "missing_tool" => result.Needed is null
                ? $"Me falta a ferramenta certa para {label}.{before}"
                : $"Preciso de {PartnerGear.WithArticle(result.Needed)} para {label}.{before}",
            "no_block_in_radius" => $"Não vejo {label} por perto.{before}",
            "nothing_found" => $"Não achei {label} por aqui, nem cavando.{before}",
            "unreachable" => $"Não achei um caminho seguro até {label}.{before}",
            "inventory_full" => $"Minha mochila encheu! Me peça com !me-da para eu esvaziar.{before}",
            "timeout" => $"Demorei demais e desisti.{before}",
            "interrupted" => $"Parei de minerar.{before}",
            "not_allowed" => "O servidor não me deixa minerar (falta a permissão companion.dig).",
            null => $"Não deu para minerar {label}.{before}",
            var other => $"Não deu para minerar {label} ({other}).{before}",
        };
    }

    /// <summary>"1 bloco", "3 blocos".</summary>
    public static string Blocks(long count) => count == 1 ? "1 bloco" : $"{count} blocos";

    /// <summary>Reação a uma pancada, já com a afinidade nova.</summary>
    public static string HurtLine(string who, bool isOwner, double affinity)
    {
        if (affinity <= -0.5)
        {
            return $"De novo, {who}? Vou lembrar disso.";
        }

        return isOwner ? $"Ei! Por que me bateu, {who}?" : $"Ai! Vou lembrar de você, {who}.";
    }

    /// <summary>"1 dia", "3 dias".</summary>
    public static string Days(long days) => days == 1 ? "1 dia" : $"{days} dias";

    /// <summary>Tempo real em palavras: "alguns segundos", "5 min", "2 horas", "3 dias".</summary>
    public static string Elapsed(TimeSpan time)
    {
        if (time < TimeSpan.FromMinutes(1))
        {
            return "alguns segundos";
        }

        if (time < TimeSpan.FromHours(1))
        {
            return $"{(int)time.TotalMinutes} min";
        }

        if (time < TimeSpan.FromDays(2))
        {
            var hours = (int)time.TotalHours;
            return hours == 1 ? "1 hora" : $"{hours} horas";
        }

        return Days((long)time.TotalDays);
    }

    /// <summary>Fala; se o jogo recusar, só registra no log (serve para ctx.Fire).</summary>
    public static async Task SayAsync(ScriptContext ctx, string companionId, string text, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(companionId))
        {
            return;
        }

        try
        {
            await ctx.Session.Companions.SayAsync(companionId, text, ct: ct);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"o parceiro não conseguiu falar: {ex.Message}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            ctx.Log.Debug("o parceiro não conseguiu falar: o jogo demorou a responder.");
        }
    }

    /// <summary>Fala várias linhas, uma depois da outra (com uma pausa curta para dar tempo de ler).</summary>
    public static async Task SayLinesAsync(ScriptContext ctx, string companionId, IReadOnlyList<string> lines, CancellationToken ct)
    {
        for (var i = 0; i < lines.Count; i++)
        {
            if (i > 0)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(700), ct);
            }

            await SayAsync(ctx, companionId, lines[i], ct);
        }
    }

    /// <summary>Toca uma animação; se o jogo recusar, só registra no log.</summary>
    public static async Task AnimateAsync(ScriptContext ctx, string companionId, string animation, TimeSpan duration, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(companionId))
        {
            return;
        }

        try
        {
            await ctx.Session.Companions.PlayAnimationAsync(companionId, animation, duration: duration, ct: ct);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"animação \"{animation}\" recusada: {ex.Message}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            ctx.Log.Debug($"animação \"{animation}\": o jogo demorou a responder.");
        }
    }

    // "espada de ferro" → "Espada de ferro".
    private static string Capitalize(string text) =>
        text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
