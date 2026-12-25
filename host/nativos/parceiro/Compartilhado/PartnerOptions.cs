// PartnerOptions — as OPÇÕES do nativo: o que o jogador ajusta no painel "Opções" do Studio, sem mexer no código.
//
// O manifesto declara cada opção (seção "options": chave, rótulo, tipo, padrão, ajuda); o valor escolhido fica no
// manifesto do projeto de quem usa ("optionValues") e os scripts leem com ctx.Options:
//
//     ctx.Options.Get<double>("distanciaSeguir")   // o valor salvo, senão o padrão do manifesto
//     ctx.Options.Has("autonomia")                 // a opção existe neste projeto?
//
// Mudou no painel com o projeto rodando: o projeto recarrega (hot reload) e o OnStart lê de novo; a distância de
// seguir e a autonomia são relidas também a cada 5 s, sem recarga.
//
// Opções (as que um projeto não declarar valem o padrão daqui):
// - "nome"            (string) o nome do parceiro; vazio = um da lista (Compartilhado/PartnerNames.cs), lembrado
//                     entre mundos. Com nome nas Opções, o "!nome" não troca: o painel manda;
// - "cor"             (choice, padrão "auto") a cor do corpo dele (Compartilhado/PartnerColors.cs): azul, vermelho,
//                     verde, amarelo, roxo, laranja, rosa ou grafite. "auto" = a cor pedida no chat (lembrada entre
//                     mundos) ou, sem ela, uma cor fixa por parceiro, diferente da dos outros companheiros. Com uma cor
//                     nas Opções, o "!cor" não troca: o painel manda (como o "nome");
// - "vozPersonagem"   (ai-voice) qual voz do motor-llm fala por ele: vazio = a padrão; o nome de uma ("Lucy"); ou
//                     "masculino", "feminino", "outros". Lida a cada fala;
// - "modelo"          (choice, só com IA) o modelo do cérebro — o nome de um perfil de "ai.profiles";
// - "distanciaSeguir" (double, padrão 4,5) a que distância ele segue o dono (de 2 a 12 blocos);
// - "autonomia"       (bool, padrão sim, só com IA) sem ordens há um tempo, ele escolhe uma tarefa útil perto do dono;
// - "reflexos"        (bool, padrão sim) o reflexo de combate (Reflexos/, "parceiro-combate") que aprende a reagir ao
//                     perigo — quem lê é o próprio reflexo (r.Enabled(...));
// - "treinoReflexos"  (bool, padrão não) o modo treino do reflexo: experimenta mais para aprender mais rápido (ainda
//                     evita arriscar em perigo crítico) — também lido pelo reflexo;
// - "diasLugares"     (int, padrão 5) depois de quantos dias de jogo a lembrança de ONDE achou uma coisa (fato
//                     "achados") perde peso: lugares mudam (Compartilhado/PartnerMemory.cs, FindWeight).
// Um valor que não converte (tipo errado) vale o padrão daqui.

/// <summary>Quanto ele faz por conta própria.</summary>
public enum PartnerInitiative
{
    /// <summary>Nada sozinho.</summary>
    OnlyAsked,

    /// <summary>De vez em quando, uma tarefa útil perto do dono.</summary>
    Helps,

    /// <summary>Sempre tem um objetivo em andamento.</summary>
    Autonomous,
}

public static class PartnerOptions
{
    public const string NameKey = "nome";
    public const string ColorKey = "cor";
    public const string VoiceKey = "vozPersonagem";
    public const string ModelKey = "modelo";
    public const string FollowDistanceKey = "distanciaSeguir";
    public const string AutonomyKey = "autonomia"; // só projetos antigos: hoje é a "iniciativa"
    public const string InitiativeKey = "iniciativa";
    public const string ObjectiveKey = "objetivo";
    public const string ReachKey = "alcance";
    public const string StayKey = "ficarDepois";
    public const string WithOthersKey = "autonomoComOutros";
    public const string ReflexesKey = "reflexos";
    public const string ReflexTrainingKey = "treinoReflexos";
    public const string PlaceDaysKey = "diasLugares";

    /// <summary>A distância padrão ao seguir (m): a do FollowAsync do SDK.</summary>
    public const double DefaultFollowDistance = 4.5;

    /// <summary>Depois de quantos dias de jogo um lugar lembrado perde peso (padrão).</summary>
    public const int DefaultPlaceDays = 5;

    /// <summary>O nome escolhido nas Opções (limpo), ou nulo = vazio (um nome da lista) ou um nome que não vale.</summary>
    public static string? Name(ScriptContext ctx)
    {
        var text = Read(ctx, NameKey, string.Empty);
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var (name, error) = PartnerNames.Clean(text);
        if (name is null)
        {
            Partner.WarnOnce(ctx, "opcaoNome", $"a opção \"{NameKey}\" (\"{text}\") não vale como nome: {error} Uso o nome da memória (ou da lista).");
        }

        return name;
    }

    /// <summary>
    /// A cor escolhida nas Opções (um nome da paleta: "vermelho", "grafite"...), ou nulo = "auto" (a pedida no chat ou a
    /// automática — Compartilhado/PartnerColors.cs) ou uma cor que não vale.
    /// </summary>
    public static string? Color(ScriptContext ctx)
    {
        var text = Read(ctx, ColorKey, PartnerColors.Auto);
        if (string.IsNullOrWhiteSpace(text) || PartnerColors.IsAuto(text))
        {
            return null;
        }

        var color = CompanionSkins.FromText(text);
        if (color is null)
        {
            Partner.WarnOnce(ctx, "opcaoCor", $"a opção \"{ColorKey}\" (\"{text}\") não é uma cor que o parceiro conhece ({PartnerColors.Palette}). Uso a pedida no chat (ou a automática).");
        }

        return color;
    }

    /// <summary>A voz escolhida nas Opções (vazio = a padrão do motor-llm).</summary>
    public static string Voice(ScriptContext ctx) => Read(ctx, VoiceKey, string.Empty)?.Trim() ?? string.Empty;

    /// <summary>O modelo (perfil de IA) escolhido nas Opções, ou nulo = o perfil padrão do projeto.</summary>
    public static string? Model(ScriptContext ctx)
    {
        var text = Read(ctx, ModelKey, string.Empty);
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    /// <summary>A distância ao seguir (de 2 a 12 m; padrão 4,5).</summary>
    public static double FollowDistance(ScriptContext ctx)
    {
        var value = Read(ctx, FollowDistanceKey, DefaultFollowDistance);
        return double.IsFinite(value) ? Math.Clamp(value, 2, 12) : DefaultFollowDistance;
    }

    /// <summary>Quanto ele faz por conta própria (opção "iniciativa"; projetos antigos com "autonomia" desligada = só quando peço).</summary>
    public static PartnerInitiative Initiative(ScriptContext ctx)
    {
        if (!ctx.Options.IsSet(InitiativeKey) && !Read(ctx, AutonomyKey, true))
        {
            return PartnerInitiative.OnlyAsked;
        }

        return PartnerGear.Plain(Read(ctx, InitiativeKey, "ajuda")) switch
        {
            "so quando peco" or "pedido" => PartnerInitiative.OnlyAsked,
            "autonomo" => PartnerInitiative.Autonomous,
            _ => PartnerInitiative.Helps,
        };
    }

    /// <summary>Ele pode escolher algo para fazer sozinho?</summary>
    public static bool Autonomy(ScriptContext ctx) => Initiative(ctx) != PartnerInitiative.OnlyAsked;

    /// <summary>O objetivo escrito nas Opções para o modo autônomo (vazio = ele escolhe).</summary>
    public static string Objective(ScriptContext ctx) => (Read(ctx, ObjectiveKey, string.Empty) ?? string.Empty).Trim();

    /// <summary>Até quantos metros do dono ele vai sozinho (16 a 64).</summary>
    public static double Reach(ScriptContext ctx) => Math.Clamp(Read(ctx, ReachKey, 64), 16, 64);

    /// <summary>Quanto tempo fica com o dono depois de um pedido, antes de voltar ao que fazia.</summary>
    public static TimeSpan StayAfter(ScriptContext ctx) => TimeSpan.FromSeconds(Math.Clamp(Read(ctx, StayKey, 60), 5, 1800));

    /// <summary>Autônomo também com outros jogadores no mundo (padrão não)?</summary>
    public static bool AutonomyWithOthers(ScriptContext ctx) => Read(ctx, WithOthersKey, false);

    /// <summary>Os reflexos estão ligados (padrão sim)? (Quem obedece é o próprio reflexo; aqui é para o log.)</summary>
    public static bool Reflexes(ScriptContext ctx) => Read(ctx, ReflexesKey, true);

    /// <summary>O modo treino dos reflexos está ligado (padrão não)?</summary>
    public static bool ReflexTraining(ScriptContext ctx) => Read(ctx, ReflexTrainingKey, false);

    /// <summary>Depois de quantos dias de jogo um lugar lembrado ("achados") perde peso (de 1 a 365; padrão 5).</summary>
    public static int PlaceDays(ScriptContext ctx) => Math.Clamp(Read(ctx, PlaceDaysKey, DefaultPlaceDays), 1, 365);

    /// <summary>As opções em uso, para o log do começo.</summary>
    public static string Describe(ScriptContext ctx, bool withAi)
    {
        var name = Name(ctx);
        var color = Color(ctx);
        var parts = new List<string>
        {
            $"nome {(name is null ? "da lista/memória" : $"\"{name}\"")}",
            $"cor {(color is null ? "automática (ou a pedida no chat)" : PartnerColors.Look(color))}",
            $"seguir a {FollowDistance(ctx):0.#} m",
            $"reflexos {(Reflexes(ctx) ? (ReflexTraining(ctx) ? "ligados (modo treino)" : "ligados") : "desligados")}",
            $"lugares lembrados perdem peso depois de {PlaceDays(ctx)} dias de jogo",
        };
        if (withAi)
        {
            parts.Add($"modelo {Model(ctx) ?? "o padrão do projeto"}");
            parts.Add($"iniciativa: {Initiative(ctx) switch { PartnerInitiative.OnlyAsked => "só quando peço", PartnerInitiative.Autonomous => "autônomo", _ => "ajuda de vez em quando" }}");
        }

        return string.Join(", ", parts);
    }

    // O valor da opção (o salvo pelo jogador, senão o padrão do manifesto); sem a opção, ou com um valor que não
    // converte, o padrão daqui (Get com reserva nunca lança).
    private static T Read<T>(ScriptContext ctx, string key, T fallback)
    {
        var value = ctx.Options.Get(key, fallback);
        return value is null ? fallback : value;
    }
}
