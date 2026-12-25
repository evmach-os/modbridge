// Settings — o objetivo e os pesos do Player IA, lidos das opções do manifesto (painel "Opções" do Studio).
//
// Opções (modbridge.project.json → "options"; o valor escolhido fica em "optionValues"):
//   objetivoTexto   texto livre (padrão "Conhecer pessoas e manter boas conversas");
//   pesoSocial, pesoExploracao, pesoDescanso, pesoRespeito   de 0 (ignora a necessidade) a 10 (prioridade máxima);
//   usarVisao       print + modelo de imagem (padrão sim);
//   intervaloVisao  menor tempo entre dois prints, em segundos (padrão 8).
// Mudar uma opção com o projeto rodando grava o manifesto e RECARREGA o projeto (hot reload): o OnStart da versão nova
// chama Load de novo.
//
// O peso EFETIVO de cada necessidade = a opção + o "ajuste do objetivo": ao começar, se o objetivoTexto não for o
// padrão, a IA lê o texto e devolve quanto somar a cada peso (de -3 a +3) — "explorar o mundo e mostrar os lugares"
// puxa a exploração para cima, por exemplo. Sem IA, o ajuste é zero e valem só as opções.

public static class Settings
{
    public const string DefaultObjective = "Conhecer pessoas e manter boas conversas";

    private static readonly object Sync = new();
    private static Values _values = Values.Default;
    private static GoalBias _bias = GoalBias.None;

    /// <summary>As opções lidas do manifesto.</summary>
    public sealed record Values(
        string Objective,
        double Social,
        double Exploration,
        double Rest,
        double Respect,
        bool UseVision,
        TimeSpan VisionInterval)
    {
        public static Values Default { get; } = new(DefaultObjective, 7, 4, 3, 8, true, TimeSpan.FromSeconds(8));
    }

    /// <summary>O ajuste que a IA tirou do objetivoTexto (somado aos pesos).</summary>
    public sealed record GoalBias(int Social, int Exploration, int Rest, int Respect, string Summary)
    {
        public static GoalBias None { get; } = new(0, 0, 0, 0, string.Empty);
    }

    /// <summary>O que a IA devolve ao ler o objetivo (o esquema JSON sai do tipo; nomes em camelCase).</summary>
    public sealed record GoalReading(int Social, int Exploracao, int Descanso, int Respeito, string Resumo);

    public static Values Current
    {
        get
        {
            lock (Sync)
            {
                return _values;
            }
        }
    }

    public static GoalBias Bias
    {
        get
        {
            lock (Sync)
            {
                return _bias;
            }
        }
    }

    /// <summary>Lê as opções (chame no OnStart; nunca lança: opção inválida = o padrão).</summary>
    public static Values Load(ScriptContext ctx)
    {
        var options = ctx.Options;
        var objective = (options.Get("objetivoTexto", DefaultObjective) ?? string.Empty).ReplaceLineEndings(" ").Trim();
        if (objective.Length == 0)
        {
            objective = DefaultObjective;
        }

        if (objective.Length > 300)
        {
            objective = objective[..300].Trim();
        }

        var values = new Values(
            objective,
            Weight(options.Get("pesoSocial", 7.0)),
            Weight(options.Get("pesoExploracao", 4.0)),
            Weight(options.Get("pesoDescanso", 3.0)),
            Weight(options.Get("pesoRespeito", 8.0)),
            options.Get("usarVisao", true),
            TimeSpan.FromSeconds(Math.Clamp(options.Get("intervaloVisao", 8.0), 3, 120)));
        lock (Sync)
        {
            _values = values;
        }

        return values;
    }

    /// <summary>O peso efetivo (opção + ajuste do objetivo), de 0 a 10.</summary>
    public static double Weight(Need need)
    {
        Values values;
        GoalBias bias;
        lock (Sync)
        {
            values = _values;
            bias = _bias;
        }

        var (option, delta) = need switch
        {
            Need.Social => (values.Social, bias.Social),
            Need.Exploration => (values.Exploration, bias.Exploration),
            Need.Rest => (values.Rest, bias.Rest),
            _ => (values.Respect, bias.Respect),
        };
        return Math.Clamp(option + delta, 0, 10);
    }

    /// <summary>O objetivo é o padrão (nada para a IA interpretar)?</summary>
    public static bool IsDefaultObjective(string objective) =>
        string.Equals(objective.Trim().TrimEnd('.'), DefaultObjective, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A IA lê o objetivoTexto e devolve o ajuste dos pesos (de -3 a +3). Objetivo padrão ou sem IA: ajuste zero.
    /// Chamado uma vez por versão, em segundo plano (ctx.Fire no OnStart).
    /// </summary>
    public static async Task InterpretObjectiveAsync(ScriptContext ctx, CancellationToken ct)
    {
        var objective = Current.Objective;
        if (IsDefaultObjective(objective))
        {
            return;
        }

        var reading = await ctx.Ai()
            .Prompt($"O objetivo deste jogador de VRChat é: \"{objective}\". Ele tem quatro vontades com pesos de 0 a 10: "
                + "social (cumprimentar e conversar), exploracao (andar pelo mundo procurando gente e lugares), descanso "
                + "(parar um pouco) e respeito (dar espaço a quem não responde). Diga quanto somar a cada peso, de -3 a +3, "
                + "para perseguir esse objetivo (0 = não muda), e resuma o objetivo em até 10 palavras.")
            .WithSystem("Você ajusta os pesos de um jogador de VRChat controlado por IA. Responda só com o JSON pedido.")
            .Tag("objetivo")
            .DecideOrDefaultAsync<GoalReading?>(null, ct);
        if (reading is null)
        {
            ctx.Log.Info("objetivo: a IA não respondeu; valem os pesos das opções, sem ajuste.");
            return;
        }

        var summary = (reading.Resumo ?? string.Empty).ReplaceLineEndings(" ").Trim();
        var bias = new GoalBias(
            Math.Clamp(reading.Social, -3, 3),
            Math.Clamp(reading.Exploracao, -3, 3),
            Math.Clamp(reading.Descanso, -3, 3),
            Math.Clamp(reading.Respeito, -3, 3),
            summary.Length > 120 ? summary[..120] : summary);
        lock (Sync)
        {
            _bias = bias;
        }

        ctx.Log.Info($"objetivo interpretado pela IA: \"{bias.Summary}\" — ajuste dos pesos: social {bias.Social:+0;-0;0}, "
            + $"exploração {bias.Exploration:+0;-0;0}, descanso {bias.Rest:+0;-0;0}, respeito {bias.Respect:+0;-0;0}.");
    }

    /// <summary>"Objetivo: ...; pesos (0 a 10): social 7, ..." — para a IA e o log.</summary>
    public static string Describe()
    {
        var values = Current;
        var bias = Bias;
        var text = $"Objetivo: {values.Objective}. Pesos (0 a 10): social {Weight(Need.Social):0}, exploração "
            + $"{Weight(Need.Exploration):0}, descanso {Weight(Need.Rest):0}, respeito {Weight(Need.Respect):0}.";
        return bias.Summary.Length > 0 ? $"{text} (A IA leu o objetivo como: {bias.Summary}.)" : text;
    }

    /// <summary>
    /// A personalidade (system) do anfitrião: vai para o cérebro, para as falas geradas e para o nível 4 (o tom da fala).
    /// </summary>
    public static string Persona() =>
        "Você é um jogador de VRChat controlado por uma IA local: um anfitrião simpático, curioso e tranquilo. "
        + $"Seu objetivo: {Current.Objective}. Fale em português do Brasil, no máximo duas frases curtas (o chatbox do "
        + "VRChat tem 144 caracteres), sem emojis, sem aspas e sem markdown. Nunca insista: se a pessoa não responde, "
        + "muda de assunto ou se afasta, dê espaço. Não invente lembranças nem nomes; use o nome que a pessoa disser. "
        + "Você só enxerga pelo print da tela e não sabe a sua posição no mundo.";

    private static double Weight(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 10) : 0;
}
