// Memories — as duas memórias do assistente, os nomes do que fica guardado nelas e ajudantes pequenos.
//
// ctx.Memory(nome) abre a memória PERSISTENTE de um personagem — ela sobrevive a parar o projeto, fechar o jogo e
// desligar o PC. Abrir é barato: o mesmo nome devolve a mesma memória (também depois de um hot reload, porque ela vive
// no host e não no script), então nada aqui guarda a memória num campo. O escopo é escolha do script:
//   Owner(ctx) = ctx.Memory("Assistente", global: true) → GLOBAL, vale em todos os mundos: quem é o dono (nome,
//                preferências), sessões, tempo jogado, emotes, humor e rotinas;
//   World(ctx) = ctx.Memory("Assistente")               → DESTE MUNDO: lugares e momentos marcados, visitas e tempo.
// O VRChat não diz pelo OSC em que mundo você está (não há world.query): a memória "deste mundo" fica sempre em
// "vrchat-padrao" (o host avisa uma vez no log). No mock ela fica em "mock-world"; num jogo com world.query
// (Minecraft), uma por save/servidor.
//
// Três tipos de lembrança:
// - FATOS (SetFact/GetFact/HasFact/RemoveFact): chave → valor (texto, número, data, lista, dicionário; viram JSON na
//   hora). As chaves estão em Fact, abaixo — ficam legíveis no arquivo e na aba Memória do Studio;
// - EPISÓDIOS (Remember/Recent/Recall): o que aconteceu, com hora, tipo ("sessao", "humor", "lugar"...), sobre quem
//   ou o quê e importância (0 a 1). Recall acha pelas palavras (sem acento), pela recência e pela importância;
// - RELAÇÕES (Met/Adjust/About): aqui só uma, o "dono" — encontros = sessões; a afinidade cresce com o tempo junto.
//
// Gravação: automática alguns segundos depois de cada mudança ("autosaveSeconds" do manifesto), ao parar e a cada
// recarga; a ação salvar-memoria força com SaveAsync. CharacterMemory é thread-safe, mas "ler, somar e gravar" um fato
// são três passos: Add e AddTo fazem isso dentro de um lock (o principal, o evento e as ações rodam em filas
// diferentes, e podem mexer no mesmo contador ao mesmo tempo).

using ModBridge.Memory;

public static class Memories
{
    /// <summary>Nome do personagem (é também o nome do arquivo: .state/memoria/&lt;mundo&gt;/Assistente.json).</summary>
    public const string Name = "Assistente";

    /// <summary>Quem é o dono nas relações e no "sobre" dos episódios (o nome de verdade fica no fato "dono").</summary>
    public const string OwnerKey = "dono";

    /// <summary>Lock de quem lê-soma-grava fatos (Diary e os ajudantes abaixo).</summary>
    public static readonly object Sync = new();

    private static readonly string[] PeriodWords = ["madrugada", "manhã", "tarde", "noite"];

    /// <summary>A memória GLOBAL (todos os mundos).</summary>
    public static CharacterMemory Owner(ScriptContext ctx) => ctx.Memory(Name, global: true);

    /// <summary>A memória DESTE MUNDO (no VRChat, sempre "vrchat-padrao").</summary>
    public static CharacterMemory World(ScriptContext ctx) => ctx.Memory(Name);

    /// <summary>Nome do dono ("" se o assistente ainda não sabe).</summary>
    public static string OwnerName(CharacterMemory owner) => owner.GetFact<string>(Fact.Owner) ?? string.Empty;

    /// <summary>", Pedro" (ou "" sem nome): para "Oi de novo, Pedro!".</summary>
    public static string Comma(CharacterMemory owner) =>
        OwnerName(owner) is { Length: > 0 } name ? $", {name}" : string.Empty;

    /// <summary>Soma <paramref name="delta"/> a um fato numérico (ausente = 0) e devolve o valor novo.</summary>
    public static long Add(CharacterMemory memory, string key, long delta = 1)
    {
        lock (Sync)
        {
            var value = memory.GetFact<long>(key) + delta;
            memory.SetFact(key, value);
            return value;
        }
    }

    /// <summary>Soma num contador dentro de um fato-dicionário (ex.: "emotes" = {"dançar": 3}) e devolve o valor novo.</summary>
    public static long AddTo(CharacterMemory memory, string key, string item, long delta = 1)
    {
        lock (Sync)
        {
            var map = memory.GetFact<Dictionary<string, long>>(key) ?? new Dictionary<string, long>();
            var value = map.GetValueOrDefault(item) + delta;
            map[item] = value;
            memory.SetFact(key, map);
            return value;
        }
    }

    /// <summary>O item com o maior contador de um fato-dicionário (nulo se vazio).</summary>
    public static string? Top(CharacterMemory memory, string key)
    {
        var map = memory.GetFact<Dictionary<string, long>>(key);
        return map is null || map.Count == 0 ? null : map.MaxBy(kv => kv.Value).Key;
    }

    /// <summary>As preferências ("pref.musica" = "lo-fi" → ("musica", "lo-fi")), na ordem em que estão.</summary>
    public static IReadOnlyList<(string Key, string Value)> Preferences(CharacterMemory owner) =>
        owner.Facts
            .Where(kv => kv.Key.StartsWith(Fact.PreferencePrefix, StringComparison.OrdinalIgnoreCase))
            .Select(kv => (Key: kv.Key[Fact.PreferencePrefix.Length..], Value: kv.Value.ToString()))
            .ToList();

    /// <summary>"menos de 1 min", "25 min", "1 h 05 min".</summary>
    public static string Duration(TimeSpan time) =>
        time.TotalMinutes < 1 ? "menos de 1 min"
        : time.TotalHours < 1 ? $"{(int)time.TotalMinutes} min"
        : $"{(int)time.TotalHours} h {time.Minutes:00} min";

    /// <summary>"1 sessão" / "3 sessões".</summary>
    public static string Plural(long count, string one, string many) => count == 1 ? $"1 {one}" : $"{count} {many}";

    /// <summary>Período do dia ("madrugada", "manhã", "tarde", "noite"): chave do fato "horarios".</summary>
    public static string PeriodWord(DateTimeOffset time) => PeriodWords[Math.Clamp(time.Hour / 6, 0, 3)];

    /// <summary>"de madrugada", "de manhã", "à tarde", "à noite".</summary>
    public static string PeriodPhrase(string word) => word switch
    {
        "madrugada" => "de madrugada",
        "manhã" => "de manhã",
        "tarde" => "à tarde",
        _ => "à noite",
    };
}

/// <summary>As chaves dos fatos (como aparecem no arquivo e na aba Memória do Studio).</summary>
public static class Fact
{
    // ── memória GLOBAL ──────────────────────────────────────────────────────────────────────────
    /// <summary>Nome do dono (ação meu-nome).</summary>
    public const string Owner = "dono";

    /// <summary>Prefixo das preferências (ação preferencia): "pref.musica", "pref.cumprimento"...</summary>
    public const string PreferencePrefix = "pref.";

    /// <summary>Preferência que o assistente usa: o emote das boas-vindas.</summary>
    public const string GreetingEmote = "pref.cumprimento";

    public const string Sessions = "sessoes";
    public const string PlayedSeconds = "segundosJogados";
    public const string FirstSeen = "primeiraVez";

    /// <summary>"Visto por último": atualizado a cada pulso de 15 s (é o sinal de que a sessão está viva).</summary>
    public const string LastSeen = "ultimaVez";

    public const string TodayDate = "hoje.data";
    public const string TodaySessions = "hoje.sessoes";

    /// <summary>Em que período do dia as sessões começam: {"noite": 5, "tarde": 2}.</summary>
    public const string DayPeriods = "horarios";

    /// <summary>Seus emotes, de sempre: {"dançar": 12, "acenar": 4}.</summary>
    public const string Emotes = "emotes";

    /// <summary>O humor atual (MB_Humor).</summary>
    public const string Mood = "humor";

    /// <summary>Tempo jogado em cada humor, em segundos: {"feliz": 5400, "cansado": 600}.</summary>
    public const string MoodSeconds = "humor.segundos";

    /// <summary>O resumo da sessão anterior ("25 min, 4 emotes (mais: dançar), humor feliz").</summary>
    public const string LastSession = "ultimaSessao";

    // A sessão em andamento (apagados quando ela fecha).
    public const string CurrentStart = "sessaoAtual.inicio";
    public const string CurrentNumber = "sessaoAtual.numero";
    public const string CurrentSeconds = "sessaoAtual.segundos";
    public const string CurrentEmotes = "sessaoAtual.emotes";
    public const string CurrentMoods = "sessaoAtual.humor";

    // ── memória DESTE MUNDO ─────────────────────────────────────────────────────────────────────
    public const string Visits = "visitas";
    public const string LastVisit = "ultimaVisita";

    /// <summary>Os nomes dos lugares marcados (ação marcar-lugar).</summary>
    public const string Places = "lugares";

    /// <summary>Quantos momentos foram marcados (toggle MB_Marcar).</summary>
    public const string Moments = "momentos";
}
