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
        "Fica atrás de mim.",
        "Peraí que eu resolvo isso.",
    ];

    public static readonly string[] VictoryLines =
    [
        "Esse aí já era.",
        "Mais um pra conta.",
        "Foi fácil, vai.",
    ];

    public static readonly string[] UnarmedLines =
    [
        "Tem {0} ali e eu tô sem arma. Vou ficar perto de você.",
        "Olha, {0} chegando e eu de mãos vazias. Me passa uma espada?",
        "Sem arma eu não encaro {0}, vou ficar do seu lado.",
    ];

    /// <summary>Comandos do chat (para "!ajuda"), em três falas.</summary>
    public static readonly string[] HelpLines =
    [
        "Fale comigo no chat (me chame pelo nome): \"procura ferro\", \"acha uma caverna\", \"faz uma picareta\", \"vem aqui\", \"vem comigo\", "
        + "\"para\", \"fica verde\". Ou comandos: !seguir, !vem, !coletar, !ficar, !parar, !marcar <lugar>, !ir <lugar>, !lugares, "
        + "!lembra [palavra], !nome <novo>, !cor <cor>.",
        "Tarefas: !obter <ferro|carvão|madeira|pedra...> [n], !procurar <caverna|ravina|montanha|ferro...>, !fabricar <item> [n], "
        + "!colocar <bloco>, !escada [profundidade], !minerar <alvo> [n] (só o que está à vista), !plano <receita> [n] (sem nome: lista as receitas).",
        "Itens: !pegar [item], !me-da <item> [n], !entregar <jogador>, !inventario, !equipar [item]. Me dê itens agachado + clique "
        + "(ou jogue perto). Um minério me cura — e, se eu desligar, me religa.",
    ];

    /// <summary>O aviso ao desligar (uma vez): pede um minério.</summary>
    public const string ShutdownLine = "Desliguei. Me dá um minério, carvão ou ferro, que eu volto mais rápido.";

    /// <summary>Ao religar.</summary>
    public static readonly string[] RebootLines =
    [
        "Voltei. Onde a gente tava?",
        "Pronto, liguei de novo.",
        "Tô de volta, bora continuar.",
    ];

    /// <summary>
    /// Comentário de uma cura com minério (só às vezes: quem decide é o handler). <paramref name="given"/> = o jogador
    /// deu (senão, ele comeu da mochila sozinho).
    /// </summary>
    public static string HealLine(string itemName, bool given) =>
        given
            ? Pick([$"Com {itemName} eu já fico bem melhor.", "Valeu, tava precisando.", "Agora sim, tô com energia."])
            : Pick([$"Comi {itemName} da mochila, já melhorou.", "Usei o que eu tinha na mochila pra recarregar."]);

    // As últimas escolhas de Pick: a próxima é outra.
    private static readonly Queue<string> Recent = new();

    /// <summary>Uma opção ao acaso, diferente das últimas (se houver outra).</summary>
    public static string Pick(string[] options)
    {
        lock (Recent)
        {
            var fresh = options.Where(o => !Recent.Contains(o)).ToArray();
            var pick = fresh.Length > 0 ? fresh[Random.Shared.Next(fresh.Length)] : options[Random.Shared.Next(options.Length)];
            Recent.Enqueue(pick);
            while (Recent.Count > 4)
            {
                Recent.Dequeue();
            }

            return pick;
        }
    }

    /// <summary>De quem é o nome que não precisa ser dito: com mais de um jogador por perto, nulo (o nome diz com quem ele fala).</summary>
    public static string? Listener => Partner.PlayerNames.Count > 1 ? null : Partner.OwnerName;

    /// <summary>O que o parceiro diz ao trocar de modo.</summary>
    public static string ModeLine(PartnerState mode) => mode switch
    {
        PartnerState.Follow => "Tá, vou com você.",
        PartnerState.Collect => "Vou catar o que tiver pelo chão e te levo.",
        PartnerState.Idle => "Vou ficar por aqui, de boa.",
        PartnerState.GoTo => "Já vou.",
        _ => "Tá bom.",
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
        >= 0.5 => " Bom te ver.",
        <= -0.3 => " ...Mas não esqueci o que você fez.",
        _ => string.Empty,
    };

    /// <summary>
    /// Agradecimento por um item recebido, já com a afinidade nova. <paramref name="kind"/> = PartnerGear.GiftKind;
    /// <paramref name="slot"/> e <paramref name="equipped"/> = onde o jogo pôs o item (companion.item_received).
    /// </summary>
    public static string ThanksLine(string kind, string name, string slot, bool equipped, double affinity)
    {
        var thanks = kind switch
        {
            "comida" => $"Valeu, {name} caiu bem agora.",
            "flor" => "Uma flor? Gostei, valeu.",
            _ when equipped && slot == "main" => $"{Capitalize(name)} na mão, agora sim eu te defendo.",
            _ when equipped && slot == "off" => $"{Capitalize(name)} na outra mão, valeu.",
            _ when equipped => $"Vesti {name} e ficou ótimo, valeu.",
            "equipamento" => $"{Capitalize(name)}, boa. Guardei na mochila pra quando precisar.",
            _ => $"Guardei {name} na mochila, valeu.",
        };
        return affinity >= 0.6 ? thanks + " Cê é demais." : thanks;
    }

    /// <summary>Sem arma e com um hostil perto do dono.</summary>
    public static string UnarmedLine(string threat) => string.Format(Pick(UnarmedLines), threat);

    /// <summary>O que ele diz no fim de uma mineração (o "gather" do host: MineResult.FromTask).</summary>
    public static string MineLine(MineResult result, string label)
    {
        var got = result.Items.Count == 0 ? string.Empty : $": {PartnerGear.ListItems(result.Items)}";
        var before = result.Mined > 0 ? $" Antes, minerei {Blocks(result.Mined)}{got}." : string.Empty;
        if (result.Success)
        {
            return result.Mined > 0 ? $"Pronto, minerei {Blocks(result.Mined)} de {label}{got}." : "Pronto.";
        }

        return result.Reason switch
        {
            "missing_tool" => result.Needed is null
                ? $"Me falta a ferramenta certa para {label} (e não consegui fazer uma).{before}"
                : $"Preciso de {PartnerGear.WithArticle(result.Needed)} para {label}.{before}",
            "no_block_in_radius" => $"Não vejo {label} por perto.{before}",
            "nothing_found" => $"Não achei {label} por aqui, nem cavando.{before}",
            "unreachable" or "lava" => $"Não achei um caminho seguro até {label}.{before}",
            "inventory_full" => $"Minha mochila encheu. Me pede com !me-da pra eu esvaziar.{before}",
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
    public static string HurtLine(bool isOwner, double affinity)
    {
        if (affinity <= -0.5)
        {
            return "De novo? Vou lembrar disso, viu.";
        }

        return isOwner ? "Ei, por que me bateu?" : "Ai. Vou lembrar disso.";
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

    /// <summary>
    /// Fala no jogo e, com a voz ligada no Studio, também em voz alta (depois do texto e sem esperar). Se o jogo recusar, só
    /// registra no log (serve para ctx.Fire). <paramref name="mood"/> nulo = pela situação (PartnerMood).
    /// <paramref name="aloud"/> falso = só no chat (o andamento automático: "procurando madeira até 16 blocos...").
    /// </summary>
    public static async Task SayAsync(ScriptContext ctx, string companionId, string text, CancellationToken ct, PartnerMood? mood = null, bool aloud = true)
    {
        var (line, tagged) = PartnerMood.Read(text); // a marca de emoção nunca aparece no jogo
        line = PartnerSpeech.Natural(line, Listener);
        if (PartnerGame.IsCyberpunk)
        {
            line = CyberpunkMind.Guard(ctx, line); // nada da história que o jogador ainda não citou, venha a fala de onde vier
        }

        if (line.Length > 0 && await ShowAsync(ctx, companionId, line, ct) && aloud)
        {
            Voice(ctx, companionId, line, mood ?? tagged);
        }
    }

    private static void Voice(ScriptContext ctx, string companionId, string text, PartnerMood? mood)
    {
        if (ctx.Voice.Available)
        {
            var (emotion, intensity, urgent) = mood ?? PartnerMood.Now();
            ctx.Voice.Speak(PartnerMood.Spoken(text), emotion, intensity, urgent, companionId, PartnerOptions.Voice(ctx));
        }
    }

    // O texto no jogo. Falso = o jogo recusou.
    private static async Task<bool> ShowAsync(ScriptContext ctx, string companionId, string text, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(companionId))
        {
            return false;
        }

        try
        {
            await ctx.Session.Companions.SayAsync(companionId, text, ct: ct);
            return true;
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"o parceiro não conseguiu falar: {ex.Message}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            ctx.Log.Debug("o parceiro não conseguiu falar: o jogo demorou a responder.");
        }

        return false;
    }

    /// <summary>
    /// Fala várias linhas, uma depois da outra (com uma pausa curta para dar tempo de ler). Em voz alta é uma fala só;
    /// <paramref name="aloud"/> falso = só texto (a ajuda).
    /// </summary>
    public static async Task SayLinesAsync(ScriptContext ctx, string companionId, IReadOnlyList<string> lines, CancellationToken ct, bool aloud = true)
    {
        for (var i = 0; i < lines.Count; i++)
        {
            if (i > 0)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(700), ct);
            }

            if (await ShowAsync(ctx, companionId, lines[i], ct) && i == 0 && aloud)
            {
                Voice(ctx, companionId, string.Join(' ', lines), null);
            }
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
