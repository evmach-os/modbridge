// SkyrimMind — (só na versão com IA) a parte do cérebro de IA (Cerebros/PartnerMind.cs) que é do SKYRIM: o pedido de sistema e
// as ferramentas da companheira. O núcleo (memória, níveis 1–4, planos, conversa) é o mesmo do Minecraft; muda o que ela
// SABE FAZER.
//
// Ferramentas (só com o que o jogo declarar): esperar(passear), interagir(acao, alvo), usar_habilidade(habilidade, alvo),
// curar_jogador(), mudar_aparencia(aparencia). Todas são ENCOMENDAS: a IA escolhe, o cérebro cumpre pelas rotinas de
// SkyrimActs.cs/PartnerObjects.cs depois da resposta e fala o resultado que o jogo deu. O alvo é a PALAVRA do dono ("barril"):
// quem acha o objeto é o host. As ordens comuns ("vem comigo", "abre o baú") nem chegam aqui (PartnerHearing.FastOrder).

public static class SkyrimMind
{
    /// <summary>Argumentos de esperar.</summary>
    /// <param name="Passear">sim = passear à toa por perto; não = ficar parada (texto: modelos pequenos escrevem "não").</param>
    public sealed record WaitArgs(string? Passear);

    /// <summary>Argumentos de interagir.</summary>
    /// <param name="Acao">abrir, fechar, destrancar, usar, pegar, minerar ou revistar.</param>
    /// <param name="Alvo">A palavra que a pessoa usou: porta, baú, barril, alavanca, corpo, veio...</param>
    public sealed record UseArgs(string? Acao, string? Alvo);

    /// <summary>Argumentos de curar_jogador.</summary>
    public sealed record HealArgs();

    /// <summary>Argumentos de usar_habilidade.</summary>
    /// <param name="Habilidade">O nome da habilidade.</param>
    /// <param name="Alvo">O nome do alvo (vazio = você mesma ou o inimigo).</param>
    public sealed record AbilityArgs(string Habilidade, string? Alvo);

    /// <summary>Argumentos de mudar_aparencia.</summary>
    /// <param name="Aparencia">O nome da aparência (padrão = a de sempre).</param>
    public sealed record LookArgs(string? Aparencia);

    /// <summary>As ferramentas que ficam no Skyrim (as outras do GameToolset e do Minecraft saem: contexto enxuto).</summary>
    public static readonly string[] ToolNames =
    [
        "mudar_modo", "esperar", "interagir", "usar_habilidade", "curar_jogador", "mudar_aparencia", "ir_para_lugar", "marcar_lugar",
        "entregar_itens", "equipar", "parar_tarefa", "prometer", "mudar_nome", "fazer_plano", "anotar", "lembrar", "opiniao", "olhar_tela",
    ];

    /// <summary>O pedido de sistema do Skyrim.</summary>
    public static string SystemPrompt(ScriptContext? ctx)
    {
        IReadOnlyList<string> avatars = ctx is null ? [] : SkyrimActs.Avatars(ctx);
        return $"Você é {Partner.Name}, companheira de aventura de {Partner.OwnerName ?? "um viajante"} em Skyrim: direta, leal, "
               + $"com humor seco. Fale em português. {PartnerSpeech.Style}\n"
               + "Pediram uma AÇÃO? Chame a ferramenta. Quem conta o resultado é o jogo: NUNCA diga que fez algo. Exemplos: "
               + "\"vem comigo\" → mudar_modo(modo: seguir); \"fica aí\" → esperar(); \"abre o barril\" → interagir(acao: abrir, alvo: barril); "
               + "\"dá uma olhada naquele baú\" → interagir(acao: abrir, alvo: baú); \"revista o corpo\" → interagir(acao: revistar, alvo: corpo); "
               + "\"me cura\" → curar_jogador(); \"me dá a poção\" → entregar_itens(item: poção). Várias etapas → fazer_plano(objetivo).\n"
               + "Não há ferramenta para o pedido (voar, construir, cozinhar)? Diga que não sabe fazer.\n"
               + "Pergunta ou conversa? Só responda, sem ferramenta, com o que está nas notas (\"Memória\", \"Agora\", \"Objetos por "
               + "perto\"). O que não está lá você não sabe: não invente lembranças nem feitos.\n"
               + (avatars.Count == 0 ? string.Empty : $"Suas aparências: {string.Join(", ", avatars)}.");
    }

    /// <summary>
    /// Põe as ferramentas da companheira do Skyrim (as que o jogo deixa) em <paramref name="tools"/>.
    /// <paramref name="order"/> = guarda a encomenda (nome, o que é, a rotina que devolve "ok: ..."/"erro: ...").
    /// </summary>
    public static GameToolset AddTools(
        GameToolset tools, ScriptContext ctx, string id, string? askerId, string? message, Func<string, string, Func<CancellationToken, Task<string>>, Task<string>> order)
    {
        var caps = ctx.Session.Capabilities;
        tools.Add<WaitArgs>("esperar", "Fica esperando aqui (passear: sim = acampa, andando por perto).",
            (a, _) => order("esperar", "esperar", async ct =>
            {
                var sandbox = PartnerGear.Plain(a.Passear) is "sim" or "true" or "s";
                using var body = await Partner.TakeBodyAsync(ct);
                SkyrimActs.WaitStyle = (sandbox, 0);
                Partner.ChosenMode = PartnerState.Idle;
                Partner.Current = PartnerState.Idle;
                return Result(await SkyrimActs.WaitAsync(ctx, id, sandbox, 0, null, ct));
            }));
        if (caps.Has(CapabilityNames.CompanionInteract))
        {
            tools.Add<UseArgs>("interagir", "Mexe num objeto do mundo. acao: abrir, fechar, destrancar, usar, pegar, minerar, revistar. "
                + "alvo: a palavra que a pessoa disse (porta, baú, barril, alavanca, corpo, veio).",
                (a, _) =>
                {
                    var what = Target(a.Alvo, message);
                    if (Verb(a.Acao) is not { } verb)
                    {
                        return order($"interagir {a.Acao}", a.Acao!, _ => Task.FromResult($"erro: Não sei {a.Acao} coisas."));
                    }

                    return order($"interagir {verb} {what}", $"{verb} {PartnerObjects.LabelFor(what)}", async ct => Result(verb == "destrancar"
                        ? await SkyrimActs.UnlockAsync(ctx, id, what, ct)
                        : verb == "revistar" && PartnerGear.Plain(what) is "" or "corpo"
                            ? await SkyrimActs.LootAsync(ctx, id, null, ct)
                            : await PartnerObjects.UseAsync(ctx, id, what, verb, ct)));
                });
        }

        if (caps.Has(CapabilityNames.CompanionAbilities))
        {
            tools.Add<AbilityArgs>("usar_habilidade", $"Usa uma habilidade sua: {string.Join(", ", SkyrimActs.Abilities(ctx))}. alvo: o nome de quem (vazio = você ou o inimigo).",
                (a, _) => order($"usar_habilidade {a.Habilidade} {a.Alvo}", $"usar {a.Habilidade}", async ct =>
                    Result(await SkyrimActs.UseAbilityAsync(ctx, id, a.Habilidade, await SomeoneAsync(ctx, a.Alvo, ct), null, ct))));
            if (SkyrimActs.HealAbility(ctx) is not null)
            {
                tools.Add<HealArgs>("curar_jogador", "Cura quem pediu com a sua magia.",
                    (_, _) => order("curar_jogador", "curar você", async ct => Result(await SkyrimActs.HealOwnerAsync(ctx, id, askerId, ct))));
            }
        }

        if (caps.Has(CapabilityNames.CompanionAppearance))
        {
            tools.Add<LookArgs>("mudar_aparencia", "Troca a sua aparência (padrão = a de sempre).",
                (a, _) => order($"mudar_aparencia {a.Aparencia}", "mudar a aparência", async ct =>
                    askerId is not null && askerId != Partner.OwnerId
                        ? "erro: Só o dono troca a minha aparência."
                        : Result(await SkyrimActs.AppearanceAsync(ctx, id, a.Aparencia, Partner.OwnerName, ct))));
        }

        return tools;
    }

    /// <summary>
    /// O alvo de um interagir: a palavra da IA, se é um objeto que o host sabe procurar (ou um id); senão, o objeto que o DONO
    /// citou na mensagem.
    /// </summary>
    public static string? Target(string? given, string? message)
    {
        var said = PartnerObjects.Mentioned(message);
        var alvo = SkyrimActs.Blank(given);
        return alvo is null ? said
            : said is not null && !PartnerObjects.Knows(alvo) && !PartnerObjects.LooksLikeId(alvo) ? said
            : said is not null && PartnerObjects.LooksLikeId(alvo) ? said // um id a IA só pode ter inventado: vale o que o dono disse
            : alvo;
    }

    /// <summary>O verbo do interagir, com os sinônimos que a IA usa; nulo = um que ela não sabe ("trancar": usar ABRIRIA a porta).</summary>
    public static string? Verb(string? acao) => PartnerGear.Plain(acao).Split(' ')[0] switch
    {
        "fechar" or "fecha" => "fechar",
        "destrancar" or "destranca" or "desbloquear" => "destrancar",
        "pegar" or "pega" or "coletar" or "recolher" => "pegar",
        "minerar" or "minera" or "quebrar" => "minerar",
        "revistar" or "saquear" or "vasculhar" => "revistar",
        "abrir" or "abre" or "olhar" or "ver" or "checar" or "" => "abrir",
        "usar" or "usa" or "puxar" or "apertar" or "acionar" or "ativar" or "empurrar" or "mexer" or "interagir" => "usar",
        _ => null,
    };

    // O alvo de uma habilidade pelo nome ("lobo" → o lobo mais perto) ou id; nulo = o padrão do jogo.
    private static async Task<string?> SomeoneAsync(ScriptContext ctx, string? who, CancellationToken ct)
    {
        var name = SkyrimActs.Blank(who);
        if (name is null || PartnerObjects.LooksLikeId(name) || !ctx.Session.Capabilities.Has(CapabilityNames.NpcQuery) || Partner.OwnerPosition is not { } near)
        {
            return name;
        }

        var plain = PartnerGear.Plain(name);
        return (await ctx.Session.Npcs.ListAsync(near: near, radius: 32, ct: ct))
            .Where(n => n.Alive && PartnerGear.Plain(n.Name).Contains(plain, StringComparison.Ordinal))
            .OrderBy(n => n.Position is { } p ? p.DistanceTo(near) : double.MaxValue).FirstOrDefault()?.Id;
    }

    // O resultado como as outras rotinas: "ok: <frase>" ou "erro: <frase>".
    public static string Result(ActResult result) => result.Success ? $"ok: {result.Line}" : $"erro: {result.Line}";
}
