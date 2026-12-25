// PartnerChores — a AUTONOMIA do parceiro com IA: "o que eu faço agora?".
//
// Quando o dono não dá ordens há um tempo, o Principal (Principal/PartnerBrain.cs, a cada 5 s) chama MaybeWake: se tudo
// estiver calmo, ele acorda o cérebro de IA com o motivo "autonomia" (ctx.Brains.Wake). A IA vê a lista de tarefas
// POSSÍVEIS agora (Possible: pelo que ele carrega, pela hora e pelas capacidades do jogo) e escolhe UMA com a
// ferramenta fazer_tarefa(tarefa, aviso) — ou nenhuma ("-"), se nada for útil. A tarefa roda na ação "tarefa-util"
// (Acoes/Assincronas/UsefulChore.cs), que AVISA numa frase curta antes de começar. Sem o motor, a primeira possível
// numa ordem sensata (PickDefault).
//
// Tarefas: recolher (os itens do chão, entregando ao dono), madeira (8 troncos), pedra (16, com picareta), tochas (8,
// com carvão) e vigiar (à noite, colado no dono, olhando em volta). Obter e procurar usam no máximo 32 m a partir do
// dono — sempre perto, e o jogo nunca passa de 64.
// Limites (decisões do usuário):
// - a opção "autonomia" (Compartilhado/PartnerOptions.cs) desliga tudo;
// - só no modo "seguir", com o dono vivo a até 20 m, sem tarefa nem coleta rodando, sem perigo (o estado não é
//   defender/recuar/ficar perto), sem o reflexo de combate agindo, ligado (não desligado);
// - 2 min sem ordens e no mínimo 4 min entre uma escolha e outra;
// - uma ordem do dono (chat, comando, clique, ferramenta) cancela a tarefa útil na hora e tem prioridade
//   (Partner.OwnerOrdered);
// - não fala sem motivo: só o aviso de começo (e, em "recolher", só se achou algo); a narração do andamento fica só no
//   importante.

public static class PartnerChores
{
    /// <summary>O motivo do Wake que o cérebro de IA reconhece como "escolha uma tarefa útil".</summary>
    public const string WakeReason = "autonomia";

    /// <summary>Tempo sem ordens do dono antes de escolher uma tarefa.</summary>
    public static readonly TimeSpan IdleBeforeChore = TimeSpan.FromMinutes(2);

    /// <summary>Tempo mínimo entre uma escolha e outra (dê certo ou não).</summary>
    public static readonly TimeSpan ChoreCooldown = TimeSpan.FromMinutes(4);

    /// <summary>Só escolhe com o dono a até tantos metros.</summary>
    public const double NearOwner = 20;

    /// <summary>Raio (m, a partir do dono) das tarefas que andam: obter madeira/pedra.</summary>
    public const double ChoreRadius = 32;

    /// <summary>As tarefas úteis: chave (o que a IA escolhe), o que é (para a IA) e o aviso padrão (sem a IA).</summary>
    public static readonly Chore[] All =
    [
        new("recolher", "recolher os itens caídos no chão aqui perto e entregar ao dono", "Achei umas coisas no chão: vou recolher pra você."),
        new("madeira", "juntar madeira (8 troncos) a até 32 blocos do dono", "Vou juntar um pouco de madeira aqui perto."),
        new("pedra", "juntar pedra (16) a até 32 blocos do dono — você tem picareta", "Vou juntar umas pedras aqui perto."),
        new("tochas", "fazer 8 tochas com o carvão que você carrega", "Tenho carvão: vou fazer umas tochas."),
        new("vigiar", "vigiar: ficar colado no dono olhando em volta (é noite)", "Tá escuro: vou ficar de olho em volta."),
    ];

    private static readonly object Sync = new();
    private static DateTimeOffset _askedAt = DateTimeOffset.MinValue;

    /// <summary>A tarefa pela chave ("madeira", "Tochas"...), ou nula.</summary>
    public static Chore? Find(string? key)
    {
        var plain = PartnerGear.Plain(key);
        return All.FirstOrDefault(c => c.Key == plain);
    }

    /// <summary>As tarefas que fazem sentido AGORA (pelo que ele carrega, pela hora e pelas capacidades do jogo).</summary>
    public static IReadOnlyList<Chore> Possible(ScriptContext ctx)
    {
        if (!PartnerGame.IsMinecraft)
        {
            // TODO(fase-8, skyrim): tarefas úteis do Skyrim (vigiar o acampamento à noite, revistar os corpos depois da
            // luta, curar o dono ferido) — as receitas já existem (Planos/skyrim/); falta a regra de "quando é útil".
            return [];
        }

        var caps = ctx.Session.Capabilities;
        var gear = Partner.Gear;
        var list = new List<Chore>();
        foreach (var chore in All)
        {
            var ok = chore.Key switch
            {
                "recolher" => caps.Has(CapabilityNames.CompanionControl),
                "madeira" => caps.Has(CapabilityNames.CompanionDig)
                             && (gear is null || PartnerGear.CountCarried(gear, p => p.EndsWith("_log", StringComparison.Ordinal)) < 16),
                "pedra" => caps.Has(CapabilityNames.CompanionDig)
                           && gear is not null
                           && PartnerGear.HasPickaxe(gear)
                           && PartnerGear.CountCarried(gear, p => p is "cobblestone" or "cobbled_deepslate") < 32,
                "tochas" => caps.Has(CapabilityNames.CompanionCraft)
                            && gear is not null
                            && PartnerGear.CountCarried(gear, p => p is "coal" or "charcoal") > 0
                            && PartnerGear.CountCarried(gear, p => p == "torch") < 16,
                "vigiar" => Partner.IsNight,
                _ => false,
            };
            if (ok)
            {
                list.Add(chore);
            }
        }

        return list;
    }

    /// <summary>A lista para a IA: "- madeira: juntar madeira...".</summary>
    public static string Describe(IReadOnlyList<Chore> chores) =>
        string.Join("\n", chores.Select(c => $"- {c.Key}: {c.Description}"));

    /// <summary>Sem a IA: a primeira possível numa ordem sensata (vigiar à noite, tochas, recolher, madeira, pedra).</summary>
    public static Chore? PickDefault(ScriptContext ctx)
    {
        var possible = Possible(ctx);
        foreach (var key in new[] { "vigiar", "tochas", "recolher", "madeira", "pedra" })
        {
            if (possible.FirstOrDefault(c => c.Key == key) is { } chore)
            {
                return chore;
            }
        }

        return null;
    }

    /// <summary>
    /// Confere se é hora de escolher uma tarefa útil e, se for, acorda o cérebro de IA (motivo "autonomia"). O
    /// Principal chama a cada 5 s; barato (não chama o jogo).
    /// </summary>
    public static void MaybeWake(ScriptContext ctx, EntityState companion, EntityState owner)
    {
        if (!PartnerOptions.Autonomy(ctx)
            || Partner.PoweredOff
            || Partner.ReflexHolds(ctx)
            || Partner.ChosenMode != PartnerState.Follow
            || Partner.Current != PartnerState.Follow
            || Partner.OnErrand(ctx)
            || ctx.Actions.IsRunning(Partner.CollectAction)
            || Partner.IsDead(owner)
            || companion.DistanceTo(owner) > NearOwner)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        if (now - Partner.LastOrderAt < IdleBeforeChore)
        {
            return;
        }

        lock (Sync)
        {
            if (now - _askedAt < ChoreCooldown)
            {
                return;
            }

            _askedAt = now;
        }

        var possible = Possible(ctx);
        if (possible.Count == 0)
        {
            return;
        }

        var idle = (int)(now - Partner.LastOrderAt).TotalMinutes;
        if (ctx.Brains.IsRunning(PartnerMind.BrainName))
        {
            ctx.Log.Info($"sem ordens há {idle} min: o cérebro escolhe uma tarefa útil ({string.Join(", ", possible.Select(c => c.Key))}).");
            ctx.Brains.Wake(PartnerMind.BrainName, WakeReason);
            return;
        }

        // Cérebro de IA parado (no Studio): a escolha padrão, sem IA.
        if (PickDefault(ctx) is { } chore)
        {
            ctx.Log.Info($"sem ordens há {idle} min e sem o cérebro de IA: tarefa útil padrão \"{chore.Key}\".");
            ctx.Actions.Run(Partner.ChoreAction, ActionArgs.Of(("tarefa", chore.Key)));
        }
    }
}

/// <summary>Uma tarefa útil que ele faz sozinho.</summary>
/// <param name="Key">A chave (o que a IA escolhe): recolher, madeira, pedra, tochas, vigiar.</param>
/// <param name="Description">O que é (para a IA).</param>
/// <param name="Announcement">O aviso padrão, antes de começar (sem a IA, ou se ela não mandar um).</param>
public sealed record Chore(string Key, string Description, string Announcement);
