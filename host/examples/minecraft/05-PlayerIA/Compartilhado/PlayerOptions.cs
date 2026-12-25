// PlayerOptions — as OPÇÕES do Player IA: o que se ajusta no painel "Opções" do Studio, sem mexer no código.
//
// O manifesto declara cada opção (seção "options"); o valor escolhido fica em "optionValues" do manifesto e os scripts
// leem com ctx.Options. Mudou no painel com o projeto rodando: o projeto recarrega (hot reload), o plano em andamento
// é cancelado pela recarga e o sistema de utilidade (Compartilhado/PlayerGoals.cs) escolhe de novo, já com os valores
// novos — é assim que se muda o objetivo ou os pesos "ao vivo".
//
// - "objetivo"        (choice, padrão "diamante") diamante | recursos | abrigo | explorar | livre;
// - "objetivoTexto"   (string) o objetivo em texto livre: com "livre", a IA o transforma em plano (sem IA, palavras-chave
//                     escolhem a receita); com os outros, é só um lembrete que entra no pedido à IA;
// - "pesoSeguranca", "pesoFome", "pesoFerramentas", "pesoRecursos", "pesoAbrigo", "pesoExploracao" (0 a 10): quanto
//                     cada necessidade pesa na escolha do que fazer agora (pontos = urgência × peso; 0 = nunca);
// - "expedicaoMax"    (int, padrão 1000) até quantos metros uma EXPEDIÇÃO anda atrás de um recurso que não existe por
//                     perto (Compartilhado/PlayerWork.cs: madeira no deserto...); 0 = sem teto (só a noite, a fome, a
//                     vida ou outra necessidade param). O parceiro (nativos) não usa: ele não se afasta do dono;
// - "narrar"          (bool, padrão sim) conta no chat o que está fazendo (Compartilhado/PlayerVoice.cs);
// - "modelo"          (choice) o perfil de IA dos níveis 2, 3 e 4 — o nome de um perfil de "ai.profiles";
// - "reflexao"        (bool, padrão sim) o nível 4 (Cerebros/PlayerMind.cs, Reflection);
// - "reflexos"        (bool, padrão sim) o reflexo de combate (Reflexos/HeroReflex.cs) — quem lê é o próprio reflexo;
// - "treinoReflexos"  (bool, padrão não) o modo treino do reflexo.
// Um valor que não converte (tipo errado) vale o padrão daqui.

public static class PlayerOptions
{
    public const string ObjectiveKey = "objetivo";
    public const string ObjectiveTextKey = "objetivoTexto";
    public const string NarrateKey = "narrar";
    public const string ModelKey = "modelo";
    public const string ReflectKey = "reflexao";
    public const string ReflexesKey = "reflexos";
    public const string ReflexTrainingKey = "treinoReflexos";
    public const string ExpeditionKey = "expedicaoMax";

    /// <summary>O teto padrão de uma expedição (m).</summary>
    public const int DefaultExpedition = 1000;

    // Os objetivos (valores da opção "objetivo").
    public const string Diamond = "diamante";
    public const string Resources = "recursos";
    public const string Shelter = "abrigo";
    public const string Explore = "explorar";
    public const string Free = "livre";

    private static readonly string[] Objectives = [Diamond, Resources, Shelter, Explore, Free];

    // Peso de cada necessidade (Compartilhado/PlayerGoals.cs, NeedKeys): a chave da opção e o padrão.
    private static readonly Dictionary<string, (string Key, double Default)> Weights = new(StringComparer.Ordinal)
    {
        [NeedKeys.Safety] = ("pesoSeguranca", 9),
        [NeedKeys.Hunger] = ("pesoFome", 7),
        [NeedKeys.Tools] = ("pesoFerramentas", 6),
        [NeedKeys.Resources] = ("pesoRecursos", 5),
        [NeedKeys.Shelter] = ("pesoAbrigo", 6),
        [NeedKeys.Explore] = ("pesoExploracao", 3),
    };

    /// <summary>O objetivo escolhido (diamante, recursos, abrigo, explorar ou livre; outro valor = diamante).</summary>
    public static string Objective(ScriptContext ctx)
    {
        var text = Read(ctx, ObjectiveKey, Diamond).Trim().ToLowerInvariant();
        return Objectives.Contains(text, StringComparer.Ordinal) ? text : Diamond;
    }

    /// <summary>O objetivo em texto livre (vazio = nenhum).</summary>
    public static string ObjectiveText(ScriptContext ctx) => Read(ctx, ObjectiveTextKey, string.Empty).Trim();

    /// <summary>O peso de uma necessidade (0 a 10).</summary>
    public static double Weight(ScriptContext ctx, string need)
    {
        if (!Weights.TryGetValue(need, out var weight))
        {
            return 5;
        }

        var value = Read(ctx, weight.Key, weight.Default);
        return double.IsFinite(value) ? Math.Clamp(value, 0, 10) : weight.Default;
    }

    /// <summary>A chave da opção do peso de uma necessidade ("pesoFome"...).</summary>
    public static string WeightKey(string need) => Weights.TryGetValue(need, out var weight) ? weight.Key : need;

    /// <summary>Até quantos metros uma expedição anda (sem teto = infinito; padrão 1000).</summary>
    public static double ExpeditionLimit(ScriptContext ctx)
    {
        var value = Read(ctx, ExpeditionKey, (double)DefaultExpedition);
        return !double.IsFinite(value) ? DefaultExpedition : value <= 0 ? double.PositiveInfinity : value;
    }

    /// <summary>Narrar no chat (padrão sim)?</summary>
    public static bool Narrate(ScriptContext ctx) => Read(ctx, NarrateKey, true);

    /// <summary>O modelo escolhido na opção "modelo" (tipo ai-model), ou nulo = o modelo de IA padrão do ModBridge.</summary>
    public static string? Model(ScriptContext ctx)
    {
        var text = Read(ctx, ModelKey, string.Empty);
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    /// <summary>
    /// O perfil de IA do modelo escolhido: vazio = o perfil padrão do projeto (modelo padrão do ModBridge); um perfil
    /// do manifesto pelo nome; qualquer outro modelo do motor vira "modelo:&lt;nome&gt;" com os limites do padrão.
    /// </summary>
    public static string Profile(ScriptContext ctx) => ctx.Ai().ProfileForModel(Model(ctx));

    /// <summary>O nível 4 (refletir) está ligado (padrão sim)?</summary>
    public static bool Reflect(ScriptContext ctx) => Read(ctx, ReflectKey, true);

    /// <summary>O reflexo de combate está ligado (padrão sim)?</summary>
    public static bool Reflexes(ScriptContext ctx) => Read(ctx, ReflexesKey, true);

    /// <summary>O modo treino do reflexo está ligado (padrão não)?</summary>
    public static bool ReflexTraining(ScriptContext ctx) => Read(ctx, ReflexTrainingKey, false);

    /// <summary>Nome falado de um objetivo.</summary>
    public static string ObjectiveLabel(string objective) => objective switch
    {
        Diamond => "chegar ao diamante",
        Resources => "juntar recursos",
        Shelter => "abrigo e sobrevivência",
        Explore => "explorar",
        Free => "objetivo livre",
        _ => objective,
    };

    /// <summary>O objetivo em uma frase (para o log, a IA e o nível 4).</summary>
    public static string DescribeObjective(ScriptContext ctx)
    {
        var objective = Objective(ctx);
        var text = ObjectiveText(ctx);
        var line = objective switch
        {
            Diamond => $"chegar ao diamante ({PlayerGoals.DiamondGoal} diamantes): madeira → pedra → ferro → picareta de ferro → "
                       + $"descer em escada até a camada do diamante (y ≈ {PlayerGoals.DiamondLayer}) → minerar",
            Resources => "juntar um estoque de madeira, pedra, carvão e ferro",
            Shelter => "sobreviver: abrigo toda noite, comida e blocos de reserva",
            Explore => "explorar: achar cavernas, ravinas e paredões e lembrar onde ficam",
            _ => text.Length > 0 ? $"livre: \"{text}\"" : "livre (sem texto: junta recursos)",
        };
        return objective != Free && text.Length > 0 ? $"{line} (lembrete: \"{text}\")" : line;
    }

    /// <summary>As opções em uso, para o log do começo.</summary>
    public static string Describe(ScriptContext ctx)
    {
        var weights = string.Join(", ", NeedKeys.All.Select(n => $"{NeedKeys.Label(n)} {Weight(ctx, n):0.#}"));
        return $"objetivo: {DescribeObjective(ctx)}; pesos: {weights}; narrar {(Narrate(ctx) ? "sim" : "não")}; "
               + $"expedição até {(double.IsPositiveInfinity(ExpeditionLimit(ctx)) ? "sem teto" : $"{ExpeditionLimit(ctx):0} m")}; "
               + $"refletir {(Reflect(ctx) ? "sim" : "não")}; reflexos {(Reflexes(ctx) ? (ReflexTraining(ctx) ? "sim (treino)" : "sim") : "não")}; "
               + $"modelo {Model(ctx) ?? "o padrão do projeto"}";
    }

    // O valor da opção (o salvo, senão o padrão do manifesto); sem a opção, ou com um valor que não converte, o padrão
    // daqui (Get com reserva nunca lança).
    private static T Read<T>(ScriptContext ctx, string key, T fallback)
    {
        var value = ctx.Options.Get(key, fallback);
        return value is null ? fallback : value;
    }
}
