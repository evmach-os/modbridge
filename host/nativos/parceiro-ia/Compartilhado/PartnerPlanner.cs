// PartnerPlanner — (só na versão com IA) a IA COMPÕE um plano quando o pedido não tem receita ("faz um abrigo com
// tochas e fica de vigia", "me prepara pra minerar"; proposta NIVEL-4-E-PLANOS §9.5).
//
// Uma chamada à IA em JSON (DecideAsync: o motor só deixa o modelo escrever no esquema) com o objetivo, o pedido, as
// habilidades do parceiro (Compartilhado/PartnerSkills.cs: nome, para que serve e como preencher "alvo" e
// "quantidade"), o estado agora (PartnerPlans.DescribeNow) e as lições do nível 4. A resposta é VALIDADA antes de virar
// plano: só habilidades conhecidas, alvos que ele entende (os mesmos apelidos das ferramentas), no máximo 8 passos; um
// passo inválido é descartado (e vai para o log). Os passos de minerar/procurar um recurso comum ganham a reserva
// "obter" (o atalho do mod), como nas receitas. O plano sai com origem "ia" e o objetivo que a IA resumiu.
// Quem chama: a ferramenta fazer_plano (Cerebros/PartnerMind.cs), em segundo plano — a conversa não espera a IA montar o
// plano; quando ele começa, a ação "plano" fala os passos. O modelo é o da opção "modelo" (PartnerVoice.Profile).
// MULTI-JOGO: as habilidades oferecidas são as do perfil do jogo (Compartilhado/PartnerGame.cs): no Skyrim, as de
// Compartilhado/Jogos/Skyrim/PartnerSkills.Skyrim.cs que o jogo deixa usar agora.

public static class PartnerPlanner
{
    /// <summary>Passos no máximo num plano composto pela IA.</summary>
    private const int MaxSteps = 8;

    /// <summary>Quanto a IA pode demorar para montar o plano.</summary>
    private static readonly TimeSpan ComposeTimeout = TimeSpan.FromSeconds(60);

    private static int _composed;

    /// <summary>Um passo como a IA escreve: a habilidade, o alvo, a quantidade (0 = padrão) e uma descrição curta.</summary>
    public sealed record ComposedStep(string Habilidade, string Alvo, int Quantidade, string Descricao);

    /// <summary>O plano como a IA escreve: o objetivo resumido e os passos, em ordem.</summary>
    public sealed record ComposedPlan(string Objetivo, List<ComposedStep> Passos);

    /// <summary>
    /// Pede à IA os passos para <paramref name="goal"/> e devolve o plano validado — ou o erro (sem IA, resposta
    /// inválida, nenhum passo que ele saiba fazer).
    /// </summary>
    public static async Task<(Plan? Plan, string? Error)> ComposeAsync(ScriptContext ctx, string goal, int? count, PlanOrder? order, CancellationToken ct)
    {
        var owner = Partner.OwnerName ?? "o dono";
        var available = PartnerGame.IsSkyrim ? PartnerSkills.SkyrimAvailable(ctx) : PartnerSkills.Available; // o perfil do jogo
        var skills = string.Join("\n", available.Select(s => $"- {s.Name}: {s.Description} ({s.AiHint})"));
        var lessons = PartnerPlans.Lessons(ctx);
        var asked = order?.Text is { Length: > 0 } text ? $" Pedido de {order.From ?? owner}: \"{text}\"." : string.Empty;
        var prompt =
            $"Objetivo: \"{goal}\"{(count is > 0 ? $" (quantidade: {count})" : string.Empty)}.{asked}\n"
            + $"Habilidades de {Partner.Name} (use SÓ estas; em cada passo: habilidade, alvo, quantidade — 0 = o padrão — e uma descrição curta em português):\n"
            + skills + "\n"
            + $"Agora: {PartnerPlans.DescribeNow(ctx)}\n"
            + (lessons is null ? string.Empty : $"Lições de tarefas passadas: {lessons}\n")
            + "Monte de 1 a 6 passos, na ordem certa, sem passos à toa (pule o que ele já tem). "
            + (PartnerGame.IsMinecraft
                ? "Para ter um material ou item, um passo \"conseguir\" basta (ele descobre as ferramentas e os materiais, busca e fabrica). "
                : "Termine com \"seguir\" quando o plano a levar para longe do dono. ")
            + "\"objetivo\": o objetivo em poucas palavras, começando com um verbo (ex.: "
            + (PartnerGame.IsMinecraft ? "\"Fazer um abrigo com tochas\")."
                : PartnerGame.IsSkyrim ? "\"Abrir a porta e revistar o baú\")." : "\"Ir até a casa e esperar\").");

        ComposedPlan composed;
        try
        {
            composed = await ctx.Ai(PartnerVoice.Profile(ctx))
                .Prompt(prompt)
                .WithSystem($"Você monta planos curtos e práticos para {Partner.Name}, {(PartnerGame.IsSkyrim ? "companheira" : "companheiro")} de {owner} no {PartnerGame.Title}. Responda só com o JSON pedido.")
                .MaxTokens(450)
                .Timeout(ComposeTimeout)
                .Tag("plano")
                .DecideAsync<ComposedPlan>(ct);
        }
        catch (AiException ex)
        {
            return (null, $"a IA não montou o plano ({ex.Message})");
        }

        var steps = new List<PlanStep>();
        foreach (var raw in (composed.Passos ?? []).Take(MaxSteps))
        {
            if (PartnerSkills.Find(raw.Habilidade) is not { } skill)
            {
                // Pular o passo seria fazer outra coisa e dizer que fez esta.
                return (null, $"o plano da IA pede \"{raw.Habilidade}\", que eu não sei fazer");
            }

            if (PartnerSkills.ArgsFor(skill.Name, raw.Alvo, raw.Quantidade) is not { } args)
            {
                return (null, $"o plano da IA pede {skill.Name}(alvo: \"{raw.Alvo}\"), que não dá");
            }

            if (skill.Name == "ir_ate" && !PartnerSkills.KnowsPlace(ctx, raw.Alvo))
            {
                return (null, $"o plano da IA quer ir até \"{raw.Alvo}\", que eu não conheço");
            }

            var description = string.IsNullOrWhiteSpace(raw.Descricao) ? $"{skill.Name} {raw.Alvo}".Trim() : raw.Descricao.Trim();
            steps.Add(new PlanStep(
                $"passo{steps.Count + 1}_{skill.Name}",
                skill.Name,
                args,
                description,
                Timeout: skill.Timeout,
                Alternatives: PartnerSkills.ReserveFor(skill.Name, args)));
        }

        if (steps.Count == 0)
        {
            return (null, "a IA não montou nenhum passo que eu saiba fazer");
        }

        var objective = string.IsNullOrWhiteSpace(composed.Objetivo) ? Capitalized(goal) : composed.Objetivo.Trim().TrimEnd('.');
        var number = Interlocked.Increment(ref _composed);
        ctx.Log.Info($"plano da IA para \"{goal}\": {objective} — {string.Join(" → ", steps.Select(s => $"{s.Skill}({string.Join(", ", s.Args.Select(kv => $"{kv.Key}: {kv.Value}"))})"))}.");
        return (new Plan($"ia#{number}", objective, steps, PlanOrigins.Ai), null);
    }

    private static string Capitalized(string text)
    {
        var line = text.Trim();
        return line.Length == 0 ? line : char.ToUpperInvariant(line[0]) + line[1..];
    }
}
