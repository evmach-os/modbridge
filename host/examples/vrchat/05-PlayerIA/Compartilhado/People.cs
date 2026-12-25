// People — a memória das PESSOAS (persistente, como no exemplo 06 do VRChat): quem ele já conheceu, o que cada uma
// disse e contou, a afinidade, quem não respondeu e quem saiu no meio da conversa.
//
// Uma memória GLOBAL ("Anfitriao", ctx.Memory("Anfitriao", global: true)): vale em todos os mundos — e no VRChat o OSC
// nem diz em que mundo você está. Fica em .state/memoria/_global/Anfitriao.json (JSON, na seção "memory" do
// manifesto); o Studio mostra e apaga no painel IA → Memória. É a mesma chave das LIÇÕES do nível 4
// (ReflectionOptions.Character no cérebro).
//
//   RELAÇÕES (Met/Adjust/About): uma por pessoa, pelo nome — encontros (uma vez por sessão), afinidade (sobe um pouco a
//            cada conversa que deu certo; não respondeu NÃO baixa: gente fica ocupada) e as notas do porquê;
//   EPISÓDIOS (Remember): "conversa" (o que a pessoa disse e o que ele respondeu), "encontro", "respeito" (deu espaço),
//            "saida" (saiu no meio da conversa) — o cérebro busca com Describe(sobre: nome, consulta: a mensagem);
//   FATOS: quem escreve é a IA, com a ferramenta guardar_fato ("pessoa.Ana.musica" = "lo-fi").
// O "alguém" que a visão viu sem nome não entra na memória (não dá para saber quem é).

public static class People
{
    /// <summary>O personagem da memória (o arquivo é .state/memoria/_global/Anfitriao.json).</summary>
    public const string Name = "Anfitriao";

    private static readonly object Sync = new();
    private static readonly HashSet<string> MetThisSession = new(StringComparer.OrdinalIgnoreCase);

    public static CharacterMemory Memory(ScriptContext ctx) => ctx.Memory(Name, global: true);

    /// <summary>Um nome de verdade (não "alguém", não vazio)?</summary>
    public static bool IsReal(string? name) => !Social.IsSomeone(name);

    /// <summary>Conta o encontro (uma vez por sessão) e anota "conheci"/"reencontrei".</summary>
    public static void Meet(ScriptContext ctx, string name)
    {
        if (!IsReal(name))
        {
            return;
        }

        var clean = Social.Clean(name);
        lock (Sync)
        {
            if (!MetThisSession.Add(clean))
            {
                return;
            }
        }

        var memory = Memory(ctx);
        var before = memory.About(clean);
        memory.Met(clean);
        memory.Remember(
            before.Meetings == 0 ? $"Conheci {clean}." : $"Reencontrei {clean} ({before.Meetings + 1}º encontro).",
            kind: "encontro",
            about: [clean],
            importance: before.Meetings == 0 ? 0.6 : 0.3,
            source: "anfitriao");
    }

    /// <summary>Já se conheciam antes desta sessão?</summary>
    public static bool KnewBefore(ScriptContext ctx, string? name)
    {
        if (!IsReal(name))
        {
            return false;
        }

        var clean = Social.Clean(name);
        bool metNow;
        lock (Sync)
        {
            metNow = MetThisSession.Contains(clean);
        }

        return Memory(ctx).About(clean).Meetings > (metNow ? 1 : 0);
    }

    /// <summary>A afinidade (-1 a 1; 0 = neutro ou desconhecido).</summary>
    public static double Affinity(ScriptContext ctx, string? name) =>
        IsReal(name) ? Memory(ctx).About(Social.Clean(name)).Affinity : 0;

    /// <summary>A pessoa disse algo (lembrança "conversa").</summary>
    public static void Heard(ScriptContext ctx, string name, string text)
    {
        if (!IsReal(name))
        {
            return;
        }

        Meet(ctx, name);
        var clean = Social.Clean(name);
        Memory(ctx).Remember($"{clean} disse: \"{text}\"", kind: "conversa", about: [clean], importance: 0.3, source: "conversa");
    }

    /// <summary>Ele disse algo à pessoa (lembrança "conversa", mais fraca).</summary>
    public static void Said(ScriptContext ctx, string? name, string line)
    {
        if (!IsReal(name))
        {
            return;
        }

        var clean = Social.Clean(name);
        Memory(ctx).Remember($"Eu disse a {clean}: \"{line}\"", kind: "conversa", about: [clean], importance: 0.2, source: "anfitriao");
    }

    /// <summary>Uma conversa que deu certo (a pessoa respondeu): a afinidade sobe um pouco.</summary>
    public static void Talked(ScriptContext ctx, string? name)
    {
        if (IsReal(name))
        {
            Memory(ctx).Adjust(Social.Clean(name), 0.05, "conversamos");
        }
    }

    /// <summary>Deu espaço (não respondeu, se afastou ou o nível 4 decidiu): fica anotado, sem baixar a afinidade.</summary>
    public static void GaveSpace(ScriptContext ctx, string? name, string why)
    {
        if (!IsReal(name))
        {
            return;
        }

        var clean = Social.Clean(name);
        Memory(ctx).Remember($"Dei espaço a {clean}: {why}.", kind: "respeito", about: [clean], importance: 0.4, source: "anfitriao");
    }

    /// <summary>A pessoa saiu (no meio da conversa = lembrança um pouco mais forte).</summary>
    public static void Left(ScriptContext ctx, string name, bool midConversation)
    {
        if (!IsReal(name))
        {
            return;
        }

        var clean = Social.Clean(name);
        Memory(ctx).Remember(
            midConversation ? $"{clean} saiu no meio da conversa." : $"{clean} saiu.",
            kind: "saida",
            about: [clean],
            importance: midConversation ? 0.35 : 0.15,
            source: "anfitriao");
    }

    /// <summary>O que ele lembra da pessoa (para a IA): relação, fatos e as lembranças que combinam com o assunto.</summary>
    public static string Describe(ScriptContext ctx, string? name, string? query, int maxEpisodes = 6) =>
        IsReal(name)
            ? Memory(ctx).Describe(about: Social.Clean(name), query: query, maxEpisodes: maxEpisodes)
            : string.Empty;
}
