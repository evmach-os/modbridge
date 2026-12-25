// PartnerSkills — as HABILIDADES e as CONDIÇÕES do parceiro para os PLANOS (ctx.Plans; proposta NIVEL-4-E-PLANOS §9).
//
// Um plano é uma sequência de passos; cada passo chama uma HABILIDADE registrada aqui (ctx.Plans.RegisterSkill), com
// argumentos em português (os mesmos nomes das ferramentas da IA). O runner do ModBridge roda os passos em ordem, pula
// os que já estão feitos ("pular_se"), confere o resultado ("pronto_quando"), tenta as alternativas e avisa quando um
// passo fica "parado" (15 s sem andamento). As receitas ficam em Planos/*.json; quem começa e conta um plano é a ação
// "plano" (Acoes/Assincronas/CarryOutPlan.cs) — ver Compartilhado/PartnerPlans.cs. Quem registra é o Principal, no
// começo do projeto (Principal/PartnerBrain.cs, OnStart: PartnerSkills.Register).
//
// Cada habilidade espera o fim pelo MESMO mecanismo das ações: as decididas pelo HOST (obter, minerar, procurar,
// cavar_escada — protocolo 1.8, ModBridge.Voxels) pelo PartnerTasks.RunHostAsync (espera o reflexo de combate soltar o
// corpo, começa o trabalho do host e espera o WorkResult); as do jogo (fabricar, colocar) pelo PartnerTasks.RunAsync
// (manda e espera "companion.action_finished"). Se o plano for cancelado, o corpo para também.
// guarda na memória o que as ações guardam (o que obteve e onde, o que fabricou, a escada, os lugares que mudaram) e
// devolve o resultado do jogo em palavras: SkillResult(sucesso, motivo = a frase do jogo — "Não deu para conseguir
// ferro: não achei nada a até 64 blocos de você." —, dados "codigo" = o reason cru e "obtido" = os itens). Não fala no
// chat por conta própria: quem conta o plano é a ação "plano" (no começo e no fim) e o nível 4 (quando muda o caminho);
// as etapas continuam narradas sem spam pelo Eventos/host.work_progress (e companion.task_progress, das tarefas do jogo)
// — e cada etapa vira o andamento do passo (ISkillContext.Report, que zera o relógio de "parado").
// Interrompida por uma luta (reason "interrupted"), a habilidade espera o reflexo soltar o corpo e tenta de novo (até
// duas vezes, Partner.MaxResumes) em vez de falhar.
//
// | Habilidade   | Argumentos                                   | O que faz                                                |
// | ------------ | -------------------------------------------- | -------------------------------------------------------- |
// | obter        | alvo, quantidade, raio                       | o "obter" do host: a tarefa completa (atalho e reserva)   |
// | minerar      | alvo, quantidade, raio                       | junta: à vista primeiro, senão túnel/escada procurando    |
// | fabricar     | item, quantidade                             | fabrica com o que carrega (gravetos/tábuas/mesa sozinho)  |
// | colocar      | bloco, recolher                              | põe à frente dele um bloco que carrega                    |
// | procurar     | alvo, distancia                              | acha o melhor lugar (caverna, ravina, paredão, minério)   |
// | cavar_escada | profundidade                                 | desce em degraus                                          |
// | ir_ate       | lugar (marcado, "dono" ou "x y z") ou x/y/z  | anda até lá                                               |
// | seguir       | segundos                                     | volta para perto do dono (e segue)                        |
// | entregar     | item, quantidade, para                       | a ação "entregar-item" (a mesma do "!me-da")              |
// | equipar      | item, slot                                   | põe na mão (ou no corpo)                                  |
// | esperar      | segundos                                     | espera parado                                             |
// | falar        | texto                                        | fala no chat                                              |
//
// CONDIÇÕES ("pular_se"/"pronto_quando"; a lista é E; uma condição desconhecida é falsa):
// | tem:<item>[>=n]       | ele carrega (mão, corpo, mochila) pelo menos n — apelidos do PartnerGear ("ferro" = ferro
// |                       | bruto, "madeira" = qualquer tronco, "pedra" = pedregulho, "carvao" = carvão ou vegetal,
// |                       | "tabuas", "graveto", "mesa", "tocha", "picareta" = qualquer uma) ou um ID ("stone_pickaxe").
// |                       | Também ">", "<=", "<", "=". Lê o inventário de Partner.Gear (relido a cada 5 s pelo Principal
// |                       | e no fim de cada passo pelas habilidades).
// | picareta:<material>   | tem uma picareta desse material OU MELHOR (madeira < pedra/cobre < ferro < diamante < netherite)
// | perto_do_dono[:m]     | a até m metros do dono (padrão: a distância de seguir + 6)
// | noite / dia           | pela hora do jogo (Partner.IsNight)
// | vida>=<pct>           | a vida dele, em % (também "vida<30")
// | algum:<c1>;<c2>...    | OU: verdadeira se alguma das condições for ("algum:picareta:pedra;tem:ferro>=3")
// | !<condição>           | NÃO (do próprio ModBridge): "!tem:tocha" = não tem tocha
//
// MULTI-JOGO (Compartilhado/PartnerGame.cs): a tabela acima é a do MINECRAFT. No Skyrim, quem registra é a outra parte
// desta classe (Compartilhado/Jogos/Skyrim/PartnerSkills.Skyrim.cs): seguir, esperar, vaguear, ir_ate, interagir,
// saquear_corpo, usar_habilidade, curar_jogador, mudar_aparencia, entregar, equipar e falar — só com as primitivas do
// protocolo 1.9 — e as condições magia, dono_ferido, habilidade, local e missao (que valem em qualquer jogo).
// Available, Find e ArgsFor respondem pelo perfil do jogo da sessão.

using System.Globalization;

public static partial class PartnerSkills
{
    /// <summary>Uma habilidade: o nome (o das receitas e da IA), para que serve, os argumentos, como a IA preenche e o prazo sugerido.</summary>
    /// <param name="Name">"obter", "fabricar"...</param>
    /// <param name="Description">Para que serve (vai para o Studio e para a IA).</param>
    /// <param name="Arguments">Os argumentos, como nas receitas.</param>
    /// <param name="AiHint">Como a IA preenche "alvo" e "quantidade" ao compor um plano.</param>
    /// <param name="Timeout">Prazo sugerido de um passo com ela.</param>
    public sealed record SkillSpec(string Name, string Description, string Arguments, string AiHint, TimeSpan Timeout);

    /// <summary>Como um passo terminou, para a fala do fim do plano (o que obteve, o motivo da falha).</summary>
    /// <param name="StepId">O passo (ou a alternativa).</param>
    /// <param name="Skill">A habilidade.</param>
    /// <param name="Success">Deu certo?</param>
    /// <param name="Line">A frase do resultado (a do jogo, em português).</param>
    /// <param name="Items">O que ele obteve (vazio = nada).</param>
    public sealed record StepOutcome(string StepId, string Skill, bool Success, string? Line, IReadOnlyList<ItemCount> Items);

    /// <summary>As habilidades do perfil do jogo da sessão (Minecraft: <see cref="All"/>; Skyrim: <see cref="Skyrim"/>).</summary>
    public static IReadOnlyList<SkillSpec> Available => PartnerGame.IsSkyrim ? Skyrim : PartnerGame.IsGeneric ? Generic : All;

    /// <summary>As de um jogo sem perfil próprio: as que não dependem de blocos.</summary>
    public static IReadOnlyList<SkillSpec> Generic =>
        All.Where(s => s.Name is "ir_ate" or "seguir" or "entregar" or "equipar" or "esperar" or "falar").ToList();

    /// <summary>As habilidades do MINECRAFT, na ordem em que vão para a IA.</summary>
    public static readonly IReadOnlyList<SkillSpec> All =
    [
        new("obter", "A tarefa COMPLETA (atalho): faz a ferramenta que faltar, junta o que está à vista, vai a uma caverna/ravina/paredão com o alvo, senão cava procurando (túnel ou escada), e volta com tudo se for o último passo (no meio de um plano, guarda para os próximos).",
            "alvo (ferro, carvão, cobre, ouro, diamante, redstone, lápis, esmeralda, madeira, pedra ou minério), quantidade (padrão 1), raio (m de busca à vista, até 64; 0 = 24)",
            "alvo = o recurso (ferro, carvão, madeira, pedra, cobre...); quantidade", TimeSpan.FromMinutes(15)),
        new("conseguir", "Consegue um material OU um item fabricado, do zero: planeja de trás para frente (ferramentas, materiais, fornalha), junta, funde e fabrica o que faltar. Fica com ele; não volta.",
            "item (ferro, madeira, picareta de ferro, balde, fornalha...), quantidade (fica com pelo menos isso; padrão 1)",
            "alvo = o material ou o item (madeira, picareta de ferro, fornalha...); quantidade", TimeSpan.FromMinutes(15)),
        new("minerar", "Junta blocos como um jogador: o que está à vista primeiro; sem nada à vista, cava procurando (túnel 3x3 ou escada).",
            "alvo (ferro, carvão, pedra, madeira, terra, areia, cascalho, minério ou um ID), quantidade (blocos, padrão 1), raio (m, até 64; 0 = 64)",
            "alvo = o bloco à vista (ferro, carvão, pedra, madeira, terra...); quantidade de blocos", TimeSpan.FromMinutes(4)),
        new("fabricar", "Fabrica um item com o que carrega (gravetos, tábuas e a mesa que faltarem ele faz sozinho; outro material, não).",
            "item (tocha, mesa, graveto, picareta de madeira, picareta de pedra, fornalha, baú...), quantidade (padrão 1)",
            "alvo = o item (tocha, mesa, picareta de pedra, fornalha...); quantidade", TimeSpan.FromMinutes(5)),
        new("colocar", "Coloca à frente dele um bloco que carrega.",
            "bloco (tocha, mesa, fornalha, baú, terra, pedra...), recolher (sim = pega de volta depois)",
            "alvo = o bloco (tocha, mesa, terra, pedra...)", TimeSpan.FromSeconds(30)),
        new("procurar", "Só ACHA o melhor lugar e vai até lá (não minera): caverna, ravina, paredão ou onde um minério está à vista.",
            "alvo (caverna, ravina, montanha ou um material: ferro, carvão...), distancia (m do dono; 0 = 64)",
            "alvo = caverna, ravina, montanha ou um material (ferro, carvão...)", TimeSpan.FromMinutes(5)),
        new("cavar_escada", "Cava uma escada para baixo, em degraus (dá para voltar subindo).",
            "profundidade (blocos, padrão 16, até 48)",
            "quantidade = a profundidade em blocos (padrão 16)", TimeSpan.FromMinutes(7)),
        new("ir_ate", "Anda até um lugar marcado neste mundo, até o dono ou até uma coordenada.",
            "lugar (um lugar marcado, \"dono\" ou \"x y z\") — ou x, y, z",
            "alvo = um lugar marcado, \"dono\" ou \"x y z\"", TimeSpan.FromMinutes(2)),
        new("seguir", "Volta para perto do dono e fica seguindo (o \"voltar\" das receitas).",
            "segundos (opcional: segue por esse tempo; vazio = até chegar perto)",
            "quantidade = segundos (0 = até chegar perto do dono)", TimeSpan.FromMinutes(2)),
        new("entregar", "Entrega itens que carrega a um jogador.",
            "item (vazio = a mochila toda), quantidade (vazio = a pilha toda), para (vazio = o dono)",
            "alvo = o item (vazio = a mochila toda); quantidade (0 = a pilha toda)", TimeSpan.FromMinutes(1)),
        new("equipar", "Põe na mão (ou no corpo) um item que carrega.",
            "item (espada, picareta, machado, escudo...; vazio = o melhor de tudo), slot (main, off, head, chest, legs, feet ou auto)",
            "alvo = o item (espada, picareta, machado, escudo...)", TimeSpan.FromSeconds(30)),
        new("esperar", "Espera parado alguns segundos.",
            "segundos (padrão 5, até 300)",
            "quantidade = segundos", TimeSpan.FromMinutes(6)),
        new("falar", "Fala uma frase curta no chat.",
            "texto",
            "alvo = a frase", TimeSpan.FromSeconds(15)),
    ];

    /// <summary>Rodadas de "fabricar o básico que falta e tentar de novo" (a mesma regra da ação "fabricar").</summary>
    private const int MaxCraftRounds = 2;

    /// <summary>De quanto em quanto tempo os arredores (para o nível 4) são relidos durante um plano.</summary>
    private static readonly TimeSpan AroundEvery = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan CraftTimeout = TimeSpan.FromSeconds(90);

    private static readonly object Sync = new();

    // As condições: nome → teste (registradas no ctx.Plans e usadas também aqui, no "algum" e na fala do começo).
    private static readonly Dictionary<string, Func<ScriptContext, string?, bool>> Conditions = new(StringComparer.Ordinal)
    {
        ["tem"] = Has,
        ["picareta"] = HasPickaxeTier,
        ["perto_do_dono"] = NearOwner,
        ["noite"] = (_, _) => Partner.IsNight,
        ["dia"] = (_, _) => !Partner.IsNight,
        ["vida"] = HealthAtLeast,
        ["algum"] = AnyOf,
        // Do núcleo, usadas pelas receitas do Skyrim (Compartilhado/Jogos/Skyrim/PartnerSkills.Skyrim.cs):
        ["magia"] = MagickaAtLeast,
        ["dono_ferido"] = OwnerHurt,
        ["habilidade"] = HasAbility,
        ["local"] = AtLocation,
        ["missao"] = OnQuest,
    };

    // Grupos de itens para "tem:" (apelido sem acento, no singular → o ID sem o "minecraft:").
    private static readonly Dictionary<string, Func<string, bool>> ItemGroups = new(StringComparer.Ordinal)
    {
        ["madeira"] = IsLog,
        ["tronco"] = IsLog,
        ["tronco de madeira"] = IsLog,
        ["lenha"] = IsLog,
        ["arvore"] = IsLog,
        ["tabua"] = p => p.EndsWith("_planks", StringComparison.Ordinal),
        ["tabuas de madeira"] = p => p.EndsWith("_planks", StringComparison.Ordinal),
        ["graveto"] = p => p == "stick",
        ["vareta"] = p => p == "stick",
        ["pedra"] = p => p is "cobblestone" or "cobbled_deepslate" or "blackstone",
        ["pedregulho"] = p => p is "cobblestone" or "cobbled_deepslate" or "blackstone",
        ["carvao"] = p => p is "coal" or "charcoal",
        ["ferro"] = p => p == "raw_iron",
        ["ferro bruto"] = p => p == "raw_iron",
        ["terra"] = p => p is "dirt" or "coarse_dirt" or "rooted_dirt",
        ["tocha"] = p => p == "torch",
        ["mesa"] = p => p == "crafting_table",
        ["mesa de trabalho"] = p => p == "crafting_table",
        ["bancada"] = p => p == "crafting_table",
        ["comida"] = p => PartnerGear.GiftKind("minecraft:" + p) == "comida",
    };

    // Picaretas: material do ID → nível (madeira e ouro 0, pedra e cobre 1, ferro 2, diamante 3, netherite 4).
    private static readonly Dictionary<string, int> PickaxeTiers = new(StringComparer.Ordinal)
    {
        ["wooden"] = 0, ["golden"] = 0, ["stone"] = 1, ["copper"] = 1, ["iron"] = 2, ["diamond"] = 3, ["netherite"] = 4,
        ["madeira"] = 0, ["ouro"] = 0, ["pedra"] = 1, ["cobre"] = 1, ["ferro"] = 2, ["diamante"] = 3,
    };

    // O passo rodando agora (o andamento do jogo vai para ele) e como terminaram os passos de cada execução.
    private static ISkillContext? _current;
    private static readonly Dictionary<string, List<StepOutcome>> Outcomes = new(StringComparer.Ordinal);
    private static readonly Queue<string> OutcomeOrder = new();

    // O estado dele (para as condições e o nível 4), relido durante os planos.
    private static Vec3? _selfPosition;
    private static double? _selfHealth;
    private static double? _selfMagicka;
    private static string? _around;
    private static DateTimeOffset _aroundAt = DateTimeOffset.MinValue;

    private delegate Task<Outcome> SkillBody(ISkillContext s, ActionArgs a, string id, CancellationToken ct);

    /// <summary>Onde ele está, a vida (0 a 1) e os arredores curtos — o último lido (nulos = não se sabe).</summary>
    public static (Vec3? Position, double? Health, string? Around) Self
    {
        get
        {
            lock (Sync)
            {
                return (_selfPosition, _selfHealth, _around);
            }
        }
    }

    // ------------------------------------------------------------------ registro

    /// <summary>
    /// Registra as habilidades e as condições no ctx.Plans (no começo do projeto e a cada recarga — registrar de novo troca).
    /// Sem os planos no host, só avisa: o resto do parceiro funciona igual.
    /// </summary>
    public static void Register(ScriptContext ctx)
    {
        try
        {
            var plans = ctx.Plans;
            if (PartnerGame.IsSkyrim)
            {
                RegisterSkyrim(ctx, plans); // Compartilhado/Jogos/Skyrim/PartnerSkills.Skyrim.cs
                return;
            }

            plans.RegisterSkill("obter", Describe("obter"), (s, a, ct) => GuardAsync(s, a, ct, CapabilityNames.CompanionDig, ObtainAsync));
            plans.RegisterSkill("conseguir", Describe("conseguir"), (s, a, ct) => GuardAsync(s, a, ct, CapabilityNames.CompanionDig, ReachAsync));
            plans.RegisterSkill("minerar", Describe("minerar"), (s, a, ct) => GuardAsync(s, a, ct, CapabilityNames.CompanionDig, MineAsync));
            plans.RegisterSkill("fabricar", Describe("fabricar"), (s, a, ct) => GuardAsync(s, a, ct, CapabilityNames.CompanionCraft, CraftAsync));
            plans.RegisterSkill("colocar", Describe("colocar"), (s, a, ct) => GuardAsync(s, a, ct, CapabilityNames.CompanionCraft, PlaceAsync));
            plans.RegisterSkill("procurar", Describe("procurar"), (s, a, ct) => GuardAsync(s, a, ct, CapabilityNames.WorldBlocks, ExploreAsync));
            plans.RegisterSkill("cavar_escada", Describe("cavar_escada"), (s, a, ct) => GuardAsync(s, a, ct, CapabilityNames.CompanionDig, StairsAsync));
            plans.RegisterSkill("ir_ate", Describe("ir_ate"), (s, a, ct) => GuardAsync(s, a, ct, CapabilityNames.CompanionControl, GoToAsync));
            plans.RegisterSkill("seguir", Describe("seguir"), (s, a, ct) => GuardAsync(s, a, ct, CapabilityNames.CompanionControl, FollowAsync));
            plans.RegisterSkill("entregar", Describe("entregar"), (s, a, ct) => GuardAsync(s, a, ct, CapabilityNames.CompanionControl, DeliverAsync));
            plans.RegisterSkill("equipar", Describe("equipar"), (s, a, ct) => GuardAsync(s, a, ct, CapabilityNames.CompanionInventory, EquipAsync));
            plans.RegisterSkill("esperar", Describe("esperar"), (s, a, ct) => GuardAsync(s, a, ct, null, WaitAsync));
            plans.RegisterSkill("falar", Describe("falar"), (s, a, ct) => GuardAsync(s, a, ct, null, SayAsync));
            foreach (var (name, test) in Conditions)
            {
                plans.RegisterCondition(name, test);
            }

            ctx.Log.Debug($"planos: {All.Count} habilidades e {Conditions.Count} condições registradas.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            ctx.Log.Warn($"não deu para registrar as habilidades dos planos ({ex.Message}); os pedidos usam as tarefas de sempre.");
        }
    }

    /// <summary>A habilidade pelo nome ("obter", "cavar escada" → cavar_escada), ou nula.</summary>
    public static SkillSpec? Find(string? name)
    {
        var key = PartnerGear.Plain(name).Replace(' ', '_').Replace('-', '_');
        return Available.FirstOrDefault(s => s.Name == key);
    }

    /// <summary>
    /// Os argumentos de um passo composto pela IA (habilidade, alvo, quantidade) — validados: um alvo que ele não entende
    /// (ou uma frase vazia para "falar") = nulo, e o passo é descartado. Quantidade 0 = o padrão da habilidade.
    /// </summary>
    public static IReadOnlyDictionary<string, object?>? ArgsFor(string skill, string? target, int quantity)
    {
        var alvo = (target ?? string.Empty).Trim();
        int? n = quantity > 0 ? quantity : null;
        Dictionary<string, object?> Args(params (string Key, object? Value)[] items) =>
            items.Where(i => i.Value is not null).ToDictionary(i => i.Key, i => i.Value, StringComparer.Ordinal);

        if (PartnerGame.IsSkyrim)
        {
            return SkyrimArgsFor(skill, alvo, n);
        }

        return skill switch
        {
            "obter" => PartnerTasks.ObtainTargetFor(alvo) is null ? null : Args(("alvo", alvo), ("quantidade", Math.Clamp(n ?? 1, 1, 64))),
            "conseguir" => PartnerTasks.IsObtainAlias(alvo) ? Args(("item", PartnerTasks.ObtainTargetFor(alvo)!.Target), ("quantidade", Math.Clamp(n ?? 1, 1, 64)))
                : PartnerTasks.CraftItemFor(alvo, Partner.Gear) is { } made ? Args(("item", made.Id), ("quantidade", Math.Clamp(n ?? 1, 1, 64))) : null,
            "minerar" => PartnerGear.MineTargetFor(alvo) is null ? null : Args(("alvo", alvo), ("quantidade", Math.Clamp(n ?? 1, 1, 64))),
            "fabricar" => PartnerTasks.CraftItemFor(alvo, Partner.Gear) is null ? null : Args(("item", alvo), ("quantidade", Math.Clamp(n ?? 1, 1, 64))),
            "colocar" => PartnerTasks.PlaceBlockFor(alvo) is null ? null : Args(("bloco", alvo)),
            "procurar" => PartnerTasks.ExploreTargetFor(alvo) is null ? null : Args(("alvo", alvo)),
            "cavar_escada" => Args(("profundidade", Math.Clamp(n ?? 16, 1, 48))),
            "ir_ate" => alvo.Length == 0 ? null : Args(("lugar", alvo)),
            "seguir" => Args(("segundos", n is { } seconds ? (object)Math.Clamp(seconds, 1, 600) : null)),
            "entregar" => Args(("item", alvo), ("quantidade", n ?? 0)),
            "equipar" => Args(("item", alvo)),
            "esperar" => Args(("segundos", Math.Clamp(n ?? 5, 1, 300))),
            "falar" => alvo.Length == 0 ? null : Args(("texto", alvo)),
            _ => null,
        };
    }

    /// <summary>
    /// A reserva de um passo composto pela IA: minerar/procurar um recurso comum que o "obter" do mod sabe buscar ganha
    /// a alternativa "obter" (o atalho do mod), como nas receitas. Nulo = sem reserva.
    /// </summary>
    public static IReadOnlyList<PlanStep>? ReserveFor(string skill, IReadOnlyDictionary<string, object?> args)
    {
        if (!PartnerGame.IsMinecraft || skill is not ("minerar" or "procurar") || !args.TryGetValue("alvo", out var target) || target is not string alvo || !PartnerTasks.IsObtainAlias(alvo))
        {
            return null;
        }

        var count = args.TryGetValue("quantidade", out var q) && q is int n ? n : 1;
        var label = PartnerTasks.ObtainTargetFor(alvo)?.Label ?? alvo;
        return
        [
            new PlanStep(
                $"reserva_obter_{PartnerGear.Plain(alvo).Replace(' ', '_')}",
                "obter",
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["alvo"] = alvo, ["quantidade"] = count },
                $"Deixar o jogo buscar {label} do começo ao fim (atalho do mod)",
                Timeout: TimeSpan.FromMinutes(15)),
        ];
    }

    // ------------------------------------------------------------------ condições

    /// <summary>
    /// Testa uma condição escrita como nas receitas ("tem:ferro>=3", "noite", "vida>=50", "algum:a;b", "!tem:tocha"), do
    /// mesmo jeito que o runner do ModBridge: o nome (letras, dígitos e "_"), o argumento depois de ":" (ou o resto:
    /// ">=50") e "!" na frente nega. Vazia = verdadeira; desconhecida = falsa (log).
    /// </summary>
    public static bool Test(ScriptContext ctx, string? condition)
    {
        var text = (condition ?? string.Empty).Trim();
        var negated = false;
        while (text.StartsWith('!'))
        {
            negated = !negated;
            text = text[1..].TrimStart();
        }

        if (text.Length == 0)
        {
            return true;
        }

        var end = 0;
        while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '_'))
        {
            end++;
        }

        var name = text[..end];
        var arg = text[end..].Trim();
        if (arg.StartsWith(':'))
        {
            arg = arg[1..].Trim();
        }

        if (!Conditions.TryGetValue(name, out var test))
        {
            ctx.Log.Debug($"condição desconhecida: \"{text}\" (vale falso).");
            return false;
        }

        var value = test(ctx, arg.Length == 0 ? null : arg);
        return negated ? !value : value;
    }

    /// <summary>O runner pularia este passo agora (todas as condições de "pular_se" verdadeiras)?</summary>
    public static bool WouldSkip(ScriptContext ctx, PlanStep step) =>
        step.SkipIf is { Count: > 0 } conditions && conditions.All(c => Test(ctx, c));

    // tem:<item>[>=n]
    private static bool Has(ScriptContext ctx, string? arg)
    {
        var (what, op, n) = Comparison(arg, 1);
        if (what.Length == 0)
        {
            return false;
        }

        if (Partner.Gear is not { } gear)
        {
            Partner.WarnOnce(ctx, "condicaoSemInventario", "as condições \"tem:\" dos planos precisam do inventário do parceiro (companion.inventory); sem ele, valem falso.");
            return false;
        }

        if (!PartnerGame.IsMinecraft)
        {
            return Compare(CountByName(gear, what), op, n); // fora do Minecraft: pelo nome, ID ou categoria (Skyrim)
        }

        if (ItemMatcher(what) is not { } match)
        {
            ctx.Log.Debug($"condição \"tem:{arg}\": não sei que item é \"{what}\" (vale falso).");
            return false;
        }

        return Compare(PartnerGear.CountCarried(gear, match), op, n);
    }

    // picareta:<material> — dessa ou melhor.
    private static bool HasPickaxeTier(ScriptContext ctx, string? arg)
    {
        var wanted = PickaxeTiers.TryGetValue(PartnerGear.Plain(arg), out var tier) ? tier : 0;
        if (Partner.Gear is not { } gear)
        {
            return false;
        }

        return PartnerGear.Carried(gear).Any(i =>
        {
            var path = PartnerGear.PathOf(i.Id);
            return path.EndsWith("_pickaxe", StringComparison.Ordinal)
                   && PickaxeTiers.TryGetValue(path[..^"_pickaxe".Length], out var have)
                   && have >= wanted;
        });
    }

    // perto_do_dono[:metros]
    private static bool NearOwner(ScriptContext ctx, string? arg)
    {
        var radius = double.TryParse(arg, NumberStyles.Float, CultureInfo.InvariantCulture, out var r) && r > 0 ? r : Partner.FollowDistance + 6;
        return DistanceToOwner() is { } distance && distance <= radius;
    }

    // vida>=<pct> (a vida dele em %; "vida<30" também vale)
    private static bool HealthAtLeast(ScriptContext ctx, string? arg)
    {
        var (_, op, n) = Comparison(arg, 50);
        if (Self.Health is not { } health)
        {
            return false;
        }

        var percent = n <= 1 && (arg ?? string.Empty).Contains('.') ? n * 100 : n; // "vida>=0.5" = 50 %
        return Compare(health * 100, op, percent);
    }

    // algum:<c1>;<c2> — OU.
    private static bool AnyOf(ScriptContext ctx, string? arg) =>
        (arg ?? string.Empty).Split(new[] { ';', '|' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Any(c => Test(ctx, c));

    // "ferro>=3" → ("ferro", ">=", 3); "madeira" → ("madeira", ">=", padrão); ">=50" → ("", ">=", 50).
    private static (string What, string Op, double N) Comparison(string? arg, double fallback)
    {
        var text = (arg ?? string.Empty).Trim();
        foreach (var op in new[] { ">=", "<=", "==", ">", "<", "=" })
        {
            var at = text.IndexOf(op, StringComparison.Ordinal);
            if (at < 0)
            {
                continue;
            }

            var number = text[(at + op.Length)..].Trim().TrimEnd('%').Trim();
            var n = double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : double.NaN;
            return (text[..at].Trim(), op == "==" ? "=" : op, n);
        }

        // sem operador: "50" (vida) ou "ferro" (tem)
        return double.TryParse(text.TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var alone)
            ? (string.Empty, ">=", alone)
            : (text, ">=", fallback);
    }

    private static bool Compare(double value, string op, double n) =>
        !double.IsNaN(n) && op switch
        {
            ">" => value > n,
            "<" => value < n,
            "<=" => value <= n,
            "=" => Math.Abs(value - n) < 0.0001,
            _ => value >= n,
        };

    // O item de "tem:": um grupo ("madeira" = qualquer tronco), uma peça sozinha ("picareta" = qualquer uma), um apelido
    // do PartnerGear ("pão", "tocha"), uma peça com material ("picareta de pedra") ou um ID. Nulo = não entendi.
    private static Func<string, bool>? ItemMatcher(string what)
    {
        var plain = PartnerGear.Plain(what);
        foreach (var form in PartnerGear.Forms(plain))
        {
            if (ItemGroups.TryGetValue(form, out var group))
            {
                return group;
            }
        }

        if (!plain.Contains(' ') && !plain.Contains(':') && PartnerGear.PieceSuffix(plain) is { } suffix)
        {
            return p => p.EndsWith("_" + suffix, StringComparison.Ordinal);
        }

        var id = PartnerGear.ItemIdFor(plain) ?? PartnerTasks.CraftItemFor(plain, null)?.Id;
        if (id is null)
        {
            return null;
        }

        var path = PartnerGear.PathOf(PartnerGear.FullIdOf(id));
        return p => p == path;
    }

    private static bool IsLog(string path) =>
        path.EndsWith("_log", StringComparison.Ordinal) || path.EndsWith("_stem", StringComparison.Ordinal);

    // ------------------------------------------------------------------ andamento e estado

    /// <summary>
    /// Uma etapa do jogo chegou (companion.task_progress): vira o andamento do passo que está rodando (zera o relógio de
    /// "parado"). Sem passo de plano rodando, nada.
    /// </summary>
    public static void Progress(string? step, string? detail, double? progress)
    {
        ISkillContext? current;
        lock (Sync)
        {
            current = _current;
        }

        if (current is null)
        {
            return;
        }

        var text = !string.IsNullOrWhiteSpace(detail) ? detail.Trim() : string.IsNullOrWhiteSpace(step) ? "andando" : step.Trim();
        try
        {
            current.Report(text, progress is { } p && double.IsFinite(p) ? Math.Clamp(p, 0, 1) : null);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            // o passo acabou de terminar
        }
    }

    /// <summary>
    /// Relê onde ele está e a vida (para "perto_do_dono", "vida" e o nível 4) e, com <paramref name="withSurroundings"/>,
    /// os arredores curtos (no máximo a cada 10 s). Um "não" do jogo só vai para o log.
    /// </summary>
    public static async Task RefreshSelfAsync(ScriptContext ctx, string id, bool withSurroundings, CancellationToken ct)
    {
        try
        {
            if (await ctx.Session.Companions.TryGetAsync(id, ct) is { } self)
            {
                lock (Sync)
                {
                    _selfPosition = self.Position;
                    _selfHealth = self.MaxHealth > 0 ? self.HealthFraction : null;
                    _selfMagicka = self.Parameters.TryGetValue("magicka", out var magicka) ? magicka.AsDouble() : null;
                }
            }

            DateTimeOffset aroundAt;
            lock (Sync)
            {
                aroundAt = _aroundAt;
            }

            if (withSurroundings && DateTimeOffset.UtcNow - aroundAt >= AroundEvery)
            {
                var options = new GameContextOptions { ObserverId = id, NearbyRadius = 16, MaxEntities = 6, IncludeIds = false };
                var text = await GameContextBuilder.BuildAsync(ctx.Session, new EventMemory(), GameContext.Nearby, options, ct);
                lock (Sync)
                {
                    _around = Shorten(text.ReplaceLineEndings(" ").Trim(), 300);
                    _aroundAt = DateTimeOffset.UtcNow;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is ModBridgeException or OperationCanceledException or InvalidOperationException)
        {
            ctx.Log.Debug($"planos: não deu para reler o estado do parceiro ({ex.Message}).");
        }
    }

    /// <summary>A distância até o dono (m), pelo último lido; nula = não se sabe.</summary>
    public static double? DistanceToOwner()
    {
        var position = Self.Position;
        var owner = Partner.OwnerPosition;
        if (position is null || owner is null)
        {
            return null;
        }

        var distance = position.DistanceTo(owner);
        return double.IsFinite(distance) ? distance : null;
    }

    /// <summary>Como terminaram os passos de uma execução (para a fala do fim), do primeiro ao último.</summary>
    public static IReadOnlyList<StepOutcome> OutcomesOf(string runId)
    {
        lock (Sync)
        {
            return Outcomes.TryGetValue(runId, out var list) ? list.ToArray() : Array.Empty<StepOutcome>();
        }
    }

    /// <summary>Esquece os resultados de uma execução que terminou.</summary>
    public static void Forget(string runId)
    {
        lock (Sync)
        {
            Outcomes.Remove(runId);
        }
    }

    // ------------------------------------------------------------------ o que toda habilidade faz

    // Sem parceiro, desligado ou sem a capacidade: falha na hora, com o motivo. Senão marca o passo (a etapa na nota
    // "Agora"), roda e guarda como terminou. Cancelado (plano cancelado, prazo, revisão): o cancelamento sobe.
    private static async Task<SkillResult> GuardAsync(ISkillContext s, ActionArgs args, CancellationToken ct, string? capability, SkillBody body)
    {
        var ctx = s.Ctx;
        Outcome outcome;
        if (Partner.CompanionId is not { } id)
        {
            outcome = new(false, "O parceiro não está no mundo agora.", "sem_parceiro");
        }
        else if (Partner.PoweredOff)
        {
            outcome = new(false, "Estou desligado (um minério me religa).", "shutdown");
        }
        else if (capability is not null && !ctx.Session.Capabilities.Has(capability))
        {
            outcome = new(false, $"Aqui eu não sei fazer isso (falta {capability}: precisa do ModBridge novo no jogo).", "sem_capacidade");
        }
        else
        {
            Partner.SetTaskStep(Lowered(s.Step.Description));
            lock (Sync)
            {
                _current = s;
            }

            try
            {
                outcome = await body(s, args, id, ct);
            }
            catch (ModBridgeException ex)
            {
                if (Partner.IsDegraded(ex))
                {
                    Partner.WarnOnce(ctx, "habilidadeRecusada:" + s.Step.Skill, $"o jogo não deixou o parceiro {s.Step.Skill} ({ex.Message}). Num servidor: falta a permissão \"companion\"/\"companion.dig\".");
                }

                outcome = new(false, $"O jogo não deixou ({ex.Message}).", Partner.IsDegraded(ex) ? "nao_deixa" : "recusado");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                outcome = new(false, "O jogo demorou a responder.", "timeout");
            }
            finally
            {
                lock (Sync)
                {
                    if (ReferenceEquals(_current, s))
                    {
                        _current = null;
                    }
                }
            }
        }

        Remember(s, outcome);
        ctx.Log.Debug($"plano, passo \"{s.Step.Id}\" ({s.Step.Skill}): {(outcome.Success ? "ok" : $"falhou ({outcome.Code})")} — {outcome.Line}");
        return outcome.ToResult();
    }

    // Uma tarefa do JOGO (craft, place) pelo PartnerTasks.RunAsync — o mesmo das ações. Interrompida por uma luta: espera
    // o reflexo e tenta de novo (até Partner.MaxResumes). Recusada ou sem resposta: a falha pronta.
    // <paramref name="quietIsOk"/> = sem o aviso de fim no prazo, a resposta do comando basta (colocar).
    private static Task<(TaskResult? Result, Outcome? Failed)> RunTaskAsync(
        ISkillContext s, string id, string gameAction, Func<Task> start, TimeSpan timeout, string what, CancellationToken ct, bool quietIsOk = false) =>
        RetryAsync(s, id, gameAction, what, () => PartnerTasks.RunAsync(s.Ctx, id, gameAction, start, timeout, ct), ct, quietIsOk);

    // Um TRABALHO DO HOST (obtain, gather, explore, staircase — protocolo 1.8) pelo PartnerTasks.RunHostAsync, com a mesma
    // regra de retomar depois de uma luta. <paramref name="counted"/> = o recurso que conta como "obtido".
    private static Task<(TaskResult? Result, Outcome? Failed)> RunWorkAsync(
        ISkillContext s, string id, string action, Func<VoxelWorker, CancellationToken, Task<WorkResult>> work, ResourceSpec? counted, string what, CancellationToken ct) =>
        RetryAsync(s, id, action, what, () => PartnerTasks.RunHostAsync(s.Ctx, id, action, work, counted, ct), ct);

    private static async Task<(TaskResult? Result, Outcome? Failed)> RetryAsync(
        ISkillContext s, string id, string gameAction, string what, Func<Task<TaskRun>> once, CancellationToken ct, bool quietIsOk = false)
    {
        var ctx = s.Ctx;
        for (var attempt = 0; ; attempt++)
        {
            PartnerTasks.BeginNarration(PartnerPlans.Quiet);
            var run = await once();
            if (run.Refused is { } refused)
            {
                if (run.Degraded)
                {
                    Partner.WarnOnce(ctx, "planoRecusado:" + gameAction, $"o jogo não deixou o parceiro {what} ({refused}). Num servidor: falta a permissão \"companion.dig\".");
                }

                return (null, new Outcome(false, $"Não consigo {what} agora ({refused}).", run.Degraded ? "nao_deixa" : "recusado"));
            }

            if (run.Result is not { } result)
            {
                if (quietIsOk)
                {
                    return (null, null);
                }

                if (Partner.CompanionId == id)
                {
                    await PartnerTasks.StopQuietlyAsync(ctx, id);
                }

                return (null, new Outcome(false, $"Demorei demais pra {what} e parei.", "timeout"));
            }

            if (result.Reason == "interrupted" && attempt < Partner.MaxResumes && !Partner.PoweredOff && Partner.CompanionId == id)
            {
                ctx.Log.Info($"plano: \"{what}\" foi interrompida (uma luta?); retomo quando o reflexo soltar o corpo.");
                s.Report($"interrompido; retomando: {what}");
                await Partner.WaitReflexCalmAsync(ctx, ct, TimeSpan.FromSeconds(60));
                continue;
            }

            return (result, null);
        }
    }

    // ------------------------------------------------------------------ as habilidades

    private static async Task<Outcome> ObtainAsync(ISkillContext s, ActionArgs a, string id, CancellationToken ct)
    {
        var ctx = s.Ctx;
        var requested = Text(a, "alvo") ?? string.Empty;
        if (PartnerTasks.ObtainTargetFor(requested) is not { } target || PartnerTasks.SpecFor(ctx, target.Target) is not { } spec)
        {
            return new(false, $"Não sei obter \"{requested}\" (use {PartnerTasks.ObtainAliases}).", "alvo_desconhecido");
        }

        var count = Math.Clamp(Int(a, "quantidade", 1), 1, 64);
        var radius = Math.Clamp(Number(a, "raio", 0), 0, 64);
        var options = new GatherOptions { Radius = radius > 0 ? (int)Math.Round(radius) : 24 };

        // Só o ÚLTIMO passo volta e entrega: no meio do plano, a madeira é para a mesa e a picareta, não para o pé do dono.
        var ownerId = Bool(a, "entregar", s.Run.Plan.Steps.LastOrDefault()?.Id == s.Step.Id) ? Partner.OwnerId : null;
        s.Report($"obter {target.Label} x{count}");
        var (result, failed) = await RunWorkAsync(
            s, id, "obtain", (w, c) => w.ObtainAsync(target.Target, count, ownerId, options, c), spec, $"obter {target.Label}", ct);
        if (failed is not null || result is null)
        {
            return failed ?? new Outcome(false, $"Não deu pra obter {target.Label}.", "sem_resposta");
        }

        var (kind, spot) = PartnerTasks.Where();
        if (PartnerMemory.LearnFromSearch(ctx, target.Label, result, radius) is { } changed)
        {
            ctx.Log.Info($"lugares mudam — {changed}.");
        }

        PartnerMemory.Obtained(ctx, target.Label, result, Partner.OwnerName, kind, spot);
        await PartnerGear.RefreshAsync(ctx, id, ct);
        return new(result.Success, PartnerTasks.ObtainLine(result, target.Label), result.Reason, [.. result.Obtained, .. result.Extras]);
    }

    // conseguir: o planejador do host, refeito a cada passo com o inventário de verdade (VoxelWorker.AchieveAsync).
    private static async Task<Outcome> ReachAsync(ISkillContext s, ActionArgs a, string id, CancellationToken ct)
    {
        var item = Text(a, "item") ?? Text(a, "alvo") ?? string.Empty;
        if (VoxelGame.For(s.Ctx.Session).Goals is not { } goals || GoalKey(goals, item, Partner.Gear) is not { } key)
        {
            return new(false, $"Não sei como conseguir \"{item}\".", "item_desconhecido");
        }

        return await ReachAsync(s, id, key, Math.Clamp(Int(a, "quantidade", 1), 1, 640),
            goals.Sources.ContainsKey(key) ? goals.Label(key) : PartnerGear.ItemName($"minecraft:{key}"), ct);
    }

    /// <summary>
    /// A chave do planejador para um material, um ID ou o nome falado de um item: "ferro" → raw_iron, "espada de pedra" →
    /// stone_sword, "tocha" → torch (o planejador só conhece materiais e IDs). Nulo = não sabe conseguir.
    /// </summary>
    public static string? GoalKey(GoalPlanner goals, string item, InventoryState? gear) =>
        goals.Knows(item) ? goals.KeyOf(item)
        : PartnerTasks.CraftItemFor(item, gear) is { } craft && goals.Knows(craft.Id) ? goals.KeyOf(craft.Id)
        : null;

    private static async Task<Outcome> ReachAsync(ISkillContext s, string id, string key, int count, string label, CancellationToken ct)
    {
        s.Report($"conseguir {label} x{count}");
        var (result, failed) = await RunWorkAsync(s, id, "achieve", (w, c) => w.AchieveAsync(key, count, null, c), null, $"conseguir {label}", ct);
        if (failed is not null || result is null)
        {
            return failed ?? new Outcome(false, $"Não deu pra conseguir {label}.", "sem_resposta");
        }

        await PartnerGear.RefreshAsync(s.Ctx, id, ct);
        return result.Success
            ? new(true, $"Consegui {label}.", null, [.. result.Obtained, .. result.Extras])
            : new(false, $"Não consegui {label}: {result.Message}.", result.Reason);
    }

    private static async Task<Outcome> MineAsync(ISkillContext s, ActionArgs a, string id, CancellationToken ct)
    {
        var ctx = s.Ctx;
        var requested = Text(a, "alvo") ?? "minério";
        if (PartnerGear.MineTargetFor(requested) is not { } target || PartnerTasks.SpecFor(ctx, target.Target) is not { } spec)
        {
            return new(false, $"Não sei minerar \"{requested}\" (use {PartnerGear.MineAliases}).", "alvo_desconhecido");
        }

        var count = Math.Clamp(Int(a, "quantidade", 1), 1, 64);
        var radius = Math.Clamp(Number(a, "raio", 0), 0, 64);
        var options = new GatherOptions { Radius = radius > 0 ? (int)Math.Round(radius) : 64 }; // perto primeiro, até 64
        s.Report($"minerar {target.Label} x{count}");
        var (done, failed) = await RunWorkAsync(s, id, "gather", (w, c) => w.GatherAsync(spec, count, options, c), spec, $"minerar {target.Label}", ct);
        if (failed is not null || done is null)
        {
            return failed ?? new Outcome(false, $"Não deu pra minerar {target.Label}.", "sem_resposta");
        }

        var result = MineResult.FromTask(done, visibleOnly: false);
        PartnerMemory.Mined(ctx, target.Label, result, Partner.OwnerName);
        await PartnerGear.RefreshAsync(ctx, id, ct);
        return new(result.Success && result.Mined > 0, PartnerTalk.MineLine(result, target.Label), result.Reason, result.Items);
    }

    private static async Task<Outcome> CraftAsync(ISkillContext s, ActionArgs a, string id, CancellationToken ct)
    {
        var ctx = s.Ctx;
        var requested = Text(a, "item") ?? Text(a, "alvo") ?? string.Empty;
        var gear = await PartnerGear.RefreshAsync(ctx, id, ct);
        if (PartnerTasks.CraftItemFor(requested, gear) is not { } item)
        {
            return new(false, requested.Length == 0 ? "Fabricar o quê? (ex.: tocha, mesa, picareta de pedra)" : $"Não sei fazer \"{requested}\".", "item_desconhecido");
        }

        var count = Math.Clamp(Int(a, "quantidade", 1), 1, 64);
        if (PartnerPlans.CanThink(ctx) && gear is not null && VoxelGame.For(ctx.Session).Goals is { } goals && goals.Knows(item.Id))
        {
            // Falta material? Vai buscar (de trás para frente) em vez de só dizer que falta.
            var key = goals.KeyOf(item.Id);
            var made = await ReachAsync(s, id, key, goals.Count(gear, key) + count, item.Label, ct);
            if (made.Success)
            {
                PartnerMemory.Crafted(ctx, [new ItemCount(item.Id, count)], Partner.OwnerName);
            }

            return made.Success ? made with { Items = [new ItemCount(item.Id, count)] } : made;
        }

        s.Report($"fabricar {item.Label} x{count}");
        for (var round = 0; ; round++)
        {
            var (result, failed) = await RunTaskAsync(
                s, id, "craft", () => ctx.Session.Companions.CraftAsync(id, item.Id, count, ct), CraftTimeout, $"fazer {item.Label}", ct);
            if (failed is not null || result is null)
            {
                return failed ?? new Outcome(false, $"Não deu pra fazer {item.Label}.", "sem_resposta");
            }

            if (result.Success)
            {
                IReadOnlyList<ItemCount> made = result.Crafted.Count > 0 ? result.Crafted : [new ItemCount(item.Id, count)];
                PartnerMemory.Crafted(ctx, made, Partner.OwnerName);
                await PartnerGear.RefreshAsync(ctx, id, ct);
                return new(true, PartnerTasks.CraftLine(result, item.Label), null, made);
            }

            // Faltou só o básico (gravetos, tábuas, mesa) e ele tem de onde tirar? Fabrica primeiro e tenta de novo.
            gear = await PartnerGear.RefreshAsync(ctx, id, ct);
            var basics = new List<(ItemCount Missing, string? Make)>();
            if (result.Reason == "missing_materials" && round < MaxCraftRounds)
            {
                basics.AddRange(result.Missing.Select(m => (m, PartnerTasks.BasicIngredient(m.Id, gear))));
            }

            if (basics.Count == 0 || basics.Any(b => b.Make is null))
            {
                return new(false, PartnerTasks.CraftLine(result, item.Label), result.Reason);
            }

            foreach (var (missing, make) in basics)
            {
                var makeId = make!;
                var amount = makeId.EndsWith("stick", StringComparison.Ordinal) ? Math.Max(4, missing.Count) : Math.Max(1, missing.Count);
                s.Report($"antes, {PartnerGear.ItemName(makeId)} x{amount}");
                var (sub, subFailed) = await RunTaskAsync(
                    s, id, "craft", () => ctx.Session.Companions.CraftAsync(id, makeId, amount, ct), CraftTimeout, $"fazer {PartnerGear.ItemName(makeId)}", ct);
                if (subFailed is not null || sub is null)
                {
                    return subFailed ?? new Outcome(false, $"Não deu pra fazer {PartnerGear.ItemName(makeId)}.", "sem_resposta");
                }

                if (!sub.Success)
                {
                    return new(false, PartnerTasks.CraftLine(sub, PartnerGear.ItemName(makeId)), sub.Reason);
                }
            }
        }
    }

    private static async Task<Outcome> PlaceAsync(ISkillContext s, ActionArgs a, string id, CancellationToken ct)
    {
        var ctx = s.Ctx;
        var requested = Text(a, "bloco") ?? Text(a, "item") ?? Text(a, "alvo") ?? "tocha";
        if (PartnerTasks.PlaceBlockFor(requested) is not { } block)
        {
            return new(false, $"Não sei colocar \"{requested}\" (ex.: tocha, mesa, fornalha, baú, pedra, terra).", "bloco_desconhecido");
        }

        var pickUp = Bool(a, "recolher", false);
        s.Report($"colocar {block.Label}");
        var (result, failed) = await RunTaskAsync(
            s, id, "place", () => ctx.Session.Companions.PlaceAsync(id, block.Id, pickUpAfter: pickUp, ct: ct), TimeSpan.FromSeconds(8), $"colocar {block.Label}", ct, quietIsOk: true);
        if (failed is not null)
        {
            return failed;
        }

        if (result is { Success: false } refused)
        {
            return new(false, PartnerTasks.ReasonLine(refused.Reason, $"colocar {block.Label}"), refused.Reason);
        }

        await PartnerGear.RefreshAsync(ctx, id, ct);
        return new(true, $"Coloquei {PartnerGear.WithArticle(block.Id)}.", null);
    }

    private static async Task<Outcome> ExploreAsync(ISkillContext s, ActionArgs a, string id, CancellationToken ct)
    {
        var ctx = s.Ctx;
        var requested = Text(a, "alvo") ?? "caverna";
        if (PartnerTasks.ExploreTargetFor(requested) is not { } target)
        {
            return new(false, $"Procurar o quê? (caverna, ravina, montanha ou {PartnerTasks.ObtainAliases}).", "alvo_desconhecido");
        }

        var radius = Math.Clamp(Number(a, "distancia", Number(a, "raio", 0)), 0, 64);
        var reach = radius > 0 ? (int)Math.Round(radius) : 64;
        s.Report($"procurar {target.Label}");
        var (found, failed) = await RunWorkAsync(
            s, id, "explore", (w, c) => w.ExploreAsync(target.Target, reach, c), null, $"procurar {target.Label}", ct);
        if (failed is not null || found is null)
        {
            return failed ?? new Outcome(false, $"Não deu pra procurar {target.Label}.", "sem_resposta");
        }

        var result = await PartnerTasks.WithArrivalAsync(ctx, id, found, VoxelWorker.ShapeOf(target.Target), ct);

        if (PartnerMemory.LearnFromSearch(ctx, target.Label, result, radius) is { } changed)
        {
            ctx.Log.Info($"lugares mudam — {changed}.");
        }

        PartnerMemory.Explored(ctx, target.Label, result, Partner.OwnerName);
        return new(result.Success, PartnerTasks.ExploreLine(result, target.Label), result.Reason);
    }

    private static async Task<Outcome> StairsAsync(ISkillContext s, ActionArgs a, string id, CancellationToken ct)
    {
        var ctx = s.Ctx;
        var depth = Math.Clamp(Int(a, "profundidade", Int(a, "quantidade", 16)), 1, 48);
        var start = await PartnerTasks.PositionAsync(ctx, id, ct);
        s.Report($"cavar uma escada de {depth} blocos");
        var (dug, failed) = await RunWorkAsync(
            s, id, "staircase", (w, c) => w.StaircaseAsync(null, depth, 1, null, c), null, "cavar a escada", ct);
        if (failed is not null || dug is null)
        {
            return failed ?? new Outcome(false, "Não deu pra cavar a escada.", "sem_resposta");
        }

        var result = await PartnerTasks.WithDescentAsync(ctx, id, dug, start, ct);

        PartnerMemory.DugStairs(ctx, result, start, Partner.OwnerName);
        await PartnerGear.RefreshAsync(ctx, id, ct);
        return new(result.Success, PartnerTasks.StairsLine(result), result.Reason);
    }

    /// <summary>O "ir_ate" sabe onde isto fica (um lugar marcado, o dono, uma coordenada)?</summary>
    public static bool KnowsPlace(ScriptContext ctx, string? place) =>
        !string.IsNullOrWhiteSpace(place) && Destination(ctx, ActionArgs.Of(("lugar", place)), place.Trim()).Item1 is not null;

    private static async Task<Outcome> GoToAsync(ISkillContext s, ActionArgs a, string id, CancellationToken ct)
    {
        var ctx = s.Ctx;
        var place = Text(a, "lugar") ?? Text(a, "alvo") ?? string.Empty;
        var (target, label) = Destination(ctx, a, place);
        if (target is null)
        {
            var known = PartnerMemory.PlaceNames(ctx);
            return new(false, $"Não sei onde fica \"{place}\" (lugares: {(known.Count == 0 ? "nenhum" : string.Join(", ", known))}).", "lugar_desconhecido");
        }

        await RefreshSelfAsync(ctx, id, false, ct);
        var distance = Self.Position is { } here ? here.DistanceTo(target) : double.PositiveInfinity;
        if (double.IsFinite(distance) && distance < 2)
        {
            return new(true, $"Já estou em {label}.", null);
        }

        var withEvents = ctx.Session.Capabilities.Has(CapabilityNames.EventsCompanion);
        var timeout = withEvents
            ? TimeSpan.FromSeconds(90)
            : TimeSpan.FromSeconds(Math.Clamp(double.IsFinite(distance) ? (distance / 3) + 5 : 20, 5, 90));
        await Partner.WaitReflexCalmAsync(ctx, ct);
        using var move = Partner.Expect(id, "move_to");
        await ctx.Session.Companions.MoveToAsync(id, target, speed: 1.2, ct: ct);
        s.Report($"indo até {label}");
        bool arrived;
        try
        {
            arrived = await PartnerClock.WaitAsync(ctx, move, timeout, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested && !ctx.IsStopping)
        {
            ctx.Fire(() => PartnerTasks.StopQuietlyAsync(ctx, id), "parar a viagem no jogo");
            throw;
        }

        if (withEvents && !arrived)
        {
            return new(false, $"Não achei o caminho até {label}.", move.Finished?.GetString("reason") ?? "blocked");
        }

        return new(true, $"Cheguei em {label}.", null);
    }

    // O destino de ir_ate: x/y/z nos argumentos, "x y z" no texto, "dono" (onde o dono está) ou um lugar marcado.
    private static (Vec3? Target, string Label) Destination(ScriptContext ctx, ActionArgs a, string place)
    {
        if (a.TryGet<double>("x", out var x) && a.TryGet<double>("y", out var y) && a.TryGet<double>("z", out var z))
        {
            return (new Vec3(x, y, z), $"({x:0}, {y:0}, {z:0})");
        }

        var numbers = place.Trim('(', ')', '[', ']').Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        if (numbers.Length == 3
            && double.TryParse(numbers[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var px)
            && double.TryParse(numbers[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var py)
            && double.TryParse(numbers[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var pz))
        {
            return (new Vec3(px, py, pz), $"({px:0}, {py:0}, {pz:0})");
        }

        if (PartnerGear.Plain(place) is "dono" or "voce" or "eu" or "mim" or "jogador")
        {
            return (Partner.OwnerPosition, Partner.OwnerName ?? "você");
        }

        var name = PartnerMemory.CleanPlaceName(place);
        return name.Length > 0 && PartnerMemory.FindPlace(ctx, name) is { } saved ? (saved.ToVec3(), $"\"{name}\"") : (null, name);
    }

    private static async Task<Outcome> FollowAsync(ISkillContext s, ActionArgs a, string id, CancellationToken ct)
    {
        var ctx = s.Ctx;
        var seconds = Math.Clamp(Int(a, "segundos", 0), 0, 600);
        await Partner.WaitReflexCalmAsync(ctx, ct);
        await ctx.Session.Companions.FollowAsync(id, minDistance: Partner.FollowDistance, maxDistance: 64, ct: ct);
        s.Report("voltando para perto do dono");
        var until = DateTimeOffset.UtcNow + (seconds > 0 ? TimeSpan.FromSeconds(seconds) : TimeSpan.FromSeconds(75));
        var near = Partner.FollowDistance + 4;
        var reportAt = DateTimeOffset.MinValue;
        var closest = double.MaxValue;
        var closerAt = DateTimeOffset.UtcNow;
        var digs = PartnerGame.IsMinecraft && ctx.Session.Capabilities.HasAll(CapabilityNames.WorldBlocks, CapabilityNames.CompanionDig) ? 3 : 0;
        while (true)
        {
            await RefreshSelfAsync(ctx, id, false, ct);
            var distance = DistanceToOwner();
            if (seconds == 0 && distance is { } d && d <= near)
            {
                return new(true, "Estou perto de você.", null);
            }

            var now = DateTimeOffset.UtcNow;
            if (distance is { } far && far < closest - 1)
            {
                (closest, closerAt) = (far, now);
            }

            // Preso (no buraco que ele mesmo cavou, do outro lado de um muro): o follow do jogo não cava; vem pelo caminho do host.
            if (seconds == 0 && digs > 0 && now - closerAt > TimeSpan.FromSeconds(6) && Partner.OwnerId is { } ownerId)
            {
                digs--;
                s.Report("saindo daqui para voltar");
                await RunWorkAsync(s, id, "come", (w, c) => w.ComeToAsync(ownerId, 2.5, c), null, "voltar para perto do dono", ct);
                await ctx.Session.Companions.FollowAsync(id, minDistance: Partner.FollowDistance, maxDistance: 64, ct: ct);
                (closest, closerAt) = (double.MaxValue, DateTimeOffset.UtcNow);
                continue;
            }

            if (now >= until)
            {
                return seconds > 0
                    ? new Outcome(true, $"Segui você por {seconds} s.")
                    : new Outcome(false, "Não consegui chegar perto de você.", "too_far");
            }

            if (now >= reportAt)
            {
                s.Report(distance is { } left ? $"a {left:0} m do dono" : "seguindo o dono");
                reportAt = now + TimeSpan.FromSeconds(3);
            }

            await Task.Delay(1000, ct);
        }
    }

    // entregar: a ação "entregar-item" (a mesma do "!me-da" e da ferramenta entregar_itens), sem falar; o resultado vem
    // pelo Partner.Report ("ok: entreguei pão x2 a Ana" / "erro: ...").
    private static async Task<Outcome> DeliverAsync(ISkillContext s, ActionArgs a, string id, CancellationToken ct)
    {
        var ctx = s.Ctx;
        var request = Guid.NewGuid().ToString("N");
        var args = ActionArgs.Of(
            ("para", Text(a, "para") ?? string.Empty),
            ("item", Text(a, "item") ?? Text(a, "alvo") ?? string.Empty),
            ("quantidade", Math.Max(0, Int(a, "quantidade", 0))),
            ("avisar", false),
            ("pedido", request));
        s.Report("entregando");
        await ctx.Actions.RunAsync(Partner.HandOverAction, args, ct);
        if (Partner.TakeReport(request) is not { } report)
        {
            return new(false, "A entrega não começou (já estou entregando outra coisa?).", "ocupado");
        }

        var ok = report.StartsWith("ok", StringComparison.Ordinal);
        var colon = report.IndexOf(':');
        var text = colon >= 0 ? report[(colon + 1)..].Trim() : report.Trim();
        return new(ok, Sentence(text), ok ? null : "entrega");
    }

    private static async Task<Outcome> EquipAsync(ISkillContext s, ActionArgs a, string id, CancellationToken ct)
    {
        var (ok, line) = await PartnerGear.EquipAsync(s.Ctx, id, Text(a, "item") ?? Text(a, "alvo"), Text(a, "slot"), ct);
        return new(ok, line, ok ? null : "equipar");
    }

    private static async Task<Outcome> WaitAsync(ISkillContext s, ActionArgs a, string id, CancellationToken ct)
    {
        var seconds = Math.Clamp(Int(a, "segundos", Int(a, "quantidade", 5)), 1, 300);
        var until = DateTimeOffset.UtcNow.AddSeconds(seconds);
        while (DateTimeOffset.UtcNow < until)
        {
            var left = until - DateTimeOffset.UtcNow;
            s.Report($"esperando ({Math.Ceiling(left.TotalSeconds):0} s)", Math.Clamp(1 - (left.TotalSeconds / seconds), 0, 1));
            await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(left.TotalSeconds, 0.1, 5)), ct);
        }

        return new(true, $"Esperei {seconds} s.", null);
    }

    private static async Task<Outcome> SayAsync(ISkillContext s, ActionArgs a, string id, CancellationToken ct)
    {
        var text = Text(a, "texto") ?? Text(a, "frase") ?? Text(a, "alvo");
        if (text is null)
        {
            return new(false, "Falar o quê?", "sem_texto");
        }

        await PartnerTalk.SayAsync(s.Ctx, id, text, ct);
        return new(true, text, null);
    }

    // ------------------------------------------------------------------ ajudantes

    private static string Describe(string name)
    {
        var spec = Available.FirstOrDefault(s => s.Name == name) ?? All.Concat(Skyrim).First(s => s.Name == name);
        return $"{spec.Description} Argumentos: {spec.Arguments}.";
    }

    private static void Remember(ISkillContext s, Outcome outcome)
    {
        var runId = s.Run.RunId;
        lock (Sync)
        {
            if (!Outcomes.TryGetValue(runId, out var list))
            {
                list = [];
                Outcomes[runId] = list;
                OutcomeOrder.Enqueue(runId);
                while (OutcomeOrder.Count > 8)
                {
                    Outcomes.Remove(OutcomeOrder.Dequeue()); // execuções velhas que ninguém esqueceu
                }
            }

            list.Add(new StepOutcome(s.Step.Id, s.Step.Skill, outcome.Success, outcome.Line, outcome.Items ?? []));
        }
    }

    // Um argumento de texto; vazio ou um "{arg}" que a receita não trocou = nulo.
    private static string? Text(ActionArgs a, string key) =>
        a.TryGet<string>(key, out var value) && !string.IsNullOrWhiteSpace(value) && !(value.StartsWith('{') && value.EndsWith('}'))
            ? value.Trim()
            : null;

    private static int Int(ActionArgs a, string key, int fallback)
    {
        if (a.TryGet<int>(key, out var n))
        {
            return n;
        }

        return a.TryGet<double>(key, out var d) && double.IsFinite(d) ? (int)Math.Round(d) : fallback;
    }

    private static double Number(ActionArgs a, string key, double fallback) =>
        a.TryGet<double>(key, out var d) && double.IsFinite(d) ? d : fallback;

    private static bool Bool(ActionArgs a, string key, bool fallback)
    {
        if (a.TryGet<bool>(key, out var b))
        {
            return b;
        }

        return Text(a, key) is { } text
            ? PartnerGear.Plain(text) is "sim" or "s" or "true" or "1" or "verdadeiro"
            : fallback;
    }

    // "entreguei pão x2 a Ana" → "Entreguei pão x2 a Ana."
    private static string Sentence(string text)
    {
        var line = text.Trim();
        if (line.Length == 0)
        {
            return "Pronto.";
        }

        line = char.ToUpperInvariant(line[0]) + line[1..];
        return line[^1] is '.' or '!' or '?' ? line : line + ".";
    }

    private static string Lowered(string? text)
    {
        var line = (text ?? string.Empty).Trim().TrimEnd('.', '!');
        return line.Length == 0 ? line : char.ToLowerInvariant(line[0]) + line[1..];
    }

    private static string Shorten(string text, int max) => text.Length <= max ? text : text[..(max - 3)].TrimEnd() + "...";

    // O resultado de uma habilidade antes de virar SkillResult (com os itens, para a fala do fim do plano).
    private sealed record Outcome(bool Success, string? Line, string? Code = null, IReadOnlyList<ItemCount>? Items = null)
    {
        public SkillResult ToResult()
        {
            var data = new Dictionary<string, object?>(StringComparer.Ordinal);
            if (Code is not null)
            {
                data["codigo"] = Code;
            }

            if (Items is { Count: > 0 })
            {
                data["obtido"] = PartnerGear.ListItems(Items);
            }

            return new SkillResult(Success, Line, data.Count == 0 ? null : data);
        }
    }
}
