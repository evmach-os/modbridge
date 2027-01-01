using System.Text.Json;
using System.Text.Json.Serialization;
using ModBridge.Coop.Rules;
using ModBridge.Sdk;

namespace ModBridge.Coop;

/// <summary>Uma mensagem da sala. <see cref="From"/> é preenchido pelo host ao repassar: o que vier de fora é ignorado.</summary>
public abstract record CoopNote
{
    /// <summary>De quem é a novidade.</summary>
    public uint From { get; init; }
}

/// <summary>Convidado → host, ao entrar e ao voltar de uma queda: "estou pronto, me mande tudo".</summary>
public sealed record HelloNote(string Token) : CoopNote;

/// <summary>Quem é e o que leva. <paramref name="Hands"/> = está em VR agora: as poses dele trazem cabeça e mãos.</summary>
public sealed record ProfileNote(string Name, string Avatar, CompanionInfo? Companion, bool Hands = false, string Body = "") : CoopNote;

/// <summary>Host → todos: a aparência de cada jogador (o número dele e o id dela).</summary>
public sealed record LooksNote(IReadOnlyDictionary<uint, string> Looks) : CoopNote;

/// <summary>A companheira de alguém.</summary>
public sealed record CompanionInfo(string Name, string Base, string Avatar);

/// <summary>Onde e como está o jogador (1 por segundo, e na hora quando muda de lugar).</summary>
/// <param name="World">O mundo, como nas poses.</param>
/// <param name="Place">O mundo aceito pelo teleporte.</param>
/// <param name="X">Metros.</param>
/// <param name="Y">Metros.</param>
/// <param name="Z">Metros.</param>
/// <param name="Yaw">Graus.</param>
/// <param name="InCombat">Em combate.</param>
/// <param name="Downed">Caído.</param>
/// <param name="Ready">O jogo respondeu (falso = carregando uma área).</param>
/// <param name="Health">De 0 a 1.</param>
/// <param name="Near">Os outros mapas que o jogo dele tem carregados no mesmo chão, separados por vírgula.</param>
public sealed record WhereNote(
    string World, string Place, double X, double Y, double Z, float Yaw, bool InCombat, bool Downed, bool Ready, double Health, string Near = "") : CoopNote;

/// <summary>O equipamento visível de uma entidade.</summary>
public sealed record EquipNote(uint Key, IReadOnlyList<string> Worn, string MainHand, string OffHand) : CoopNote;

/// <summary>Um gesto de uma entidade.</summary>
public sealed record ActionNote(uint Key, string Action, string Hand) : CoopNote;

/// <summary>Uma porta aberta ou fechada.</summary>
public sealed record DoorNote(string World, string Id, bool Open) : CoopNote;

/// <summary>Conversa.</summary>
public sealed record ChatNote(string Text) : CoopNote;

/// <summary>Host → um convidado: um aviso para mostrar.</summary>
public sealed record NoticeNote(string Text) : CoopNote;

/// <summary>O jogo desta pessoa não pôde ir ao capítulo em que a sala está.</summary>
public sealed record ApartNote(string Place) : CoopNote;

/// <summary>Host → todos: as regras. <paramref name="About"/> só vai no convite.</summary>
public sealed record RulesNote(CoopOptions Options, CoopAbout? About = null) : CoopNote;

/// <summary>Host → todos: hora e clima.</summary>
public sealed record SkyNote(string World, long TimeOfDayMs, long DayLengthMs, string Weather) : CoopNote;

/// <summary>Host → todos: inimigos que entraram.</summary>
public sealed record EnemiesNote(IReadOnlyList<EnemyInfo> Enemies) : CoopNote;

/// <summary>Um inimigo da sala.</summary>
/// <param name="Key">A chave.</param>
/// <param name="Id">O id no jogo do host (vale nos outros se <paramref name="Dynamic"/> for falso).</param>
/// <param name="Base">A forma base.</param>
/// <param name="Name">O nome.</param>
/// <param name="Dynamic">Criado durante a partida: não existe nos outros jogos.</param>
/// <param name="World">Onde.</param>
/// <param name="X">Metros.</param>
/// <param name="Y">Metros.</param>
/// <param name="Z">Metros.</param>
/// <param name="Health">Vida.</param>
/// <param name="MaxHealth">Vida cheia.</param>
/// <param name="Dead">Morto.</param>
/// <param name="Birth">De onde ele nasceu; nulo = não se sabe.</param>
public sealed record EnemyInfo(uint Key, string Id, string Base, string Name, bool Dynamic, string World, double X, double Y, double Z, double Health, double MaxHealth, bool Dead, BirthInfo? Birth = null);

/// <summary>Como a ficha de um inimigo do mapa estava quando um jogo o autorizou a nascer: onde, o lugar do mapa, e o resto num texto que só o conector entende.</summary>
public sealed record BirthInfo(double X, double Y, double Z, double Yaw, string? Place = null, string? Sheet = null);

/// <summary>Host → todos: os aliados que o jogo dá a quem joga. Um só na sala: quem não o tem não ganha outro.</summary>
public sealed record AlliesNote(IReadOnlyList<EnemyInfo> Allies) : CoopNote;

/// <summary>Host → todos: como um aliado está (<paramref name="State"/>, do jeito que o conector escreve).</summary>
public sealed record AllyNote(uint Key, string State) : CoopNote;

/// <summary>Convidado → host: dei esta ordem ao aliado (<c>near</c> ou <c>away</c>) ou o socorri (<c>up</c>). Vale a última que chega.</summary>
public sealed record AllyOrderNote(uint Key, string Order) : CoopNote;

/// <summary>Host → todos: vida e morte que mudaram.</summary>
public sealed record LivesNote(IReadOnlyList<LifeInfo> Lives) : CoopNote;

/// <summary>A vida de um inimigo.</summary>
public sealed record LifeInfo(uint Key, double Health, double MaxHealth, bool Dead);

/// <summary>Host → todos: inimigos que saíram da região (<see cref="GoneNote.Keys"/>).</summary>
public sealed record GoneNote(IReadOnlyList<uint> Keys) : CoopNote;

/// <summary>Host → quem chega ou volta: os únicos inimigos e aliados que existem agora. Os outros saíram enquanto ele não ouvia.</summary>
public sealed record OnlyNote(IReadOnlyList<uint> Keys) : CoopNote;

/// <summary>Host → todos: os lugares que o jogo dele tem carregados, com todos os inimigos já anunciados, e os que ainda chegam.</summary>
public sealed record PlacesNote(IReadOnlyList<string> Places, IReadOnlyList<string> Coming) : CoopNote;

/// <summary>Convidado → host: um gatilho fez este inimigo nascer aqui, e aí ele não existe.</summary>
public sealed record StrayNote(string Id, BirthInfo? Birth = null, bool Fell = false) : CoopNote;

/// <summary>Host → um convidado: este não nasce aqui, porque já foi derrotado. <paramref name="Lifted"/> = isso já não vale: o host carregou um save.</summary>
public sealed record RefusedNote(string Id, bool Lifted = false) : CoopNote;

/// <summary>Convidado → host: acertei isto. <paramref name="By"/> = o jogador ou a companheira dele.</summary>
public sealed record HitNote(uint Key, uint By, double Amount, string Cause) : CoopNote;

/// <summary>Host → um convidado: você (ou a sua companheira) levou isto; o jogo dele aplica a armadura.</summary>
public sealed record HurtNote(uint Key, double Amount, string Cause) : CoopNote;

/// <summary>Convidado → host: caí.</summary>
public sealed record FellNote : CoopNote;

/// <summary>Convidado → host: comecei a ajudar este amigo.</summary>
public sealed record HelpNote(uint Peer) : CoopNote;

/// <summary>Host → todos: quem está caído e quantos segundos faltam.</summary>
public sealed record DownedNote(IReadOnlyDictionary<uint, int> Seconds) : CoopNote;

/// <summary>Host → um convidado: levante-se (com esta parte da vida) ou desista.</summary>
public sealed record RiseNote(bool Up, double Health) : CoopNote;

/// <summary>Convidado → host: morri e estou esperando. <paramref name="Home"/> = onde o jogo daqui me faria nascer.</summary>
public sealed record DiedNote(string Home) : CoopNote;

/// <summary>Convidado → host: descansei neste lugar.</summary>
public sealed record RestedNote(string Place) : CoopNote;

/// <summary>Convidado → host: estou vivo de novo.</summary>
public sealed record ReturnedNote : CoopNote;

/// <summary>Host → todos: quem está morto, esperando.</summary>
public sealed record DeadNote(IReadOnlyList<uint> Peers) : CoopNote;

/// <summary>Host → quem espera: pode voltar neste lugar; vazio = onde o jogo dele quiser.</summary>
public sealed record BackNote(string Place) : CoopNote;

/// <summary>Um corpo, baú ou item no chão, do jeito que todos entendem: a chave da sala, ou o id que já existe em todos.</summary>
public sealed record LootRef(uint Key, string Id);

/// <summary>Um item.</summary>
public sealed record LootItem(string Id, string Name, int Count, bool Quest = false, bool Money = false);

/// <summary>Convidado → host: abri isto. <paramref name="Quest"/> = os itens de missão que existem no save dele.</summary>
public sealed record OpenNote(LootRef Object, IReadOnlyList<LootItem> Quest, bool TakeAll) : CoopNote;

/// <summary>Host → um convidado: o que falta da cópia dele.</summary>
public sealed record OfferNote(LootRef Object, string Name, IReadOnlyList<LootItem> Items) : CoopNote;

/// <summary>Host → um convidado: isto não é dividido; use o do seu save.</summary>
public sealed record OwnNote(LootRef Object) : CoopNote;

/// <summary>Convidado → host: quero estes (nulo = todos).</summary>
public sealed record TakeNote(LootRef Object, IReadOnlyList<LootItem>? Items) : CoopNote;

/// <summary>Host → um convidado: são seus. Repetido até a confirmação; o mesmo número só vale uma vez.</summary>
public sealed record GrantNote(string Grant, LootRef Object, IReadOnlyList<LootItem> Items) : CoopNote;

/// <summary>Convidado → host: recebi.</summary>
public sealed record GotNote(string Grant) : CoopNote;

/// <summary>
/// Host → todos: <paramref name="By"/> ficou com estes itens, que eram um só para todos: saem do corpo ou baú de cada jogo.
/// </summary>
public sealed record LootGoneNote(LootRef Object, uint By, IReadOnlyList<LootItem> Items) : CoopNote;

/// <summary>Host → um jogador: a experiência por um inimigo derrotado.</summary>
public sealed record XpNote(uint Key, double Amount) : CoopNote;

/// <summary>Convidado → host: larguei um item. <paramref name="Tag"/> volta na resposta.</summary>
public sealed record DropNote(string Tag, LootItem Item, string World, double X, double Y, double Z) : CoopNote;

/// <summary>Host → todos: há um item no chão.</summary>
public sealed record DroppedNote(uint Key, uint Owner, string Tag, LootItem Item, string World, double X, double Y, double Z) : CoopNote;

/// <summary>Host → todos: itens que saíram do chão. <paramref name="Taken"/> falso = quem largou saiu e ficou com ele.</summary>
public sealed record DropsGoneNote(IReadOnlyList<uint> Keys, bool Taken) : CoopNote;

/// <summary>
/// Progresso feito com a sala aberta (§26.8). Do convidado ao host, o que ele fez; do host a cada um, o que os outros fizeram.
/// </summary>
public sealed record ProgressNote(IReadOnlyList<ProgressMark> Marks) : CoopNote;

/// <summary>Uma marca do progresso.</summary>
/// <param name="Key">A chave do jogo.</param>
/// <param name="State">O estado; só cresce.</param>
/// <param name="Who">O nome de quem fez (o host preenche: o que o convidado escrever é ignorado).</param>
/// <param name="Kind">O tipo, para o jogo de quem ainda não carregou a área da marca.</param>
/// <param name="Name">O nome para mostrar, pelo mesmo motivo.</param>
/// <param name="Old">Já era assim no mundo do host quando a pessoa entrou.</param>
/// <param name="Act">O que se fez (<see cref="ModBridge.Sdk.CoopProgressInfo.Act"/>), para o aviso.</param>
/// <param name="Detail">O nome de quem ou do lugar.</param>
public sealed record ProgressMark(string Key, uint State, string Who = "", string Kind = "", string Name = "", bool Old = false, string Act = "", string Detail = "")
{
    /// <summary>A passagem da história de <see cref="State"/>.</summary>
    public uint Round { get; init; }

    /// <summary>Numa escolha, o caminho.</summary>
    public string Choice { get; init; } = "";

    /// <summary>Num grupo, quem o jogo do host tem.</summary>
    public IReadOnlyList<CoopMember>? Members { get; init; }
}

/// <summary>Host → um convidado: que campanha é esta. Com o número, o jogo dele acha o registro de outro dia.</summary>
public sealed record CampaignNote(string Id) : CoopNote;

/// <summary>Host → um convidado: como está o mundo do host, para comparar as campanhas. Vem em partes.</summary>
public sealed record StandNote(IReadOnlyList<ProgressMark> Marks, bool Last) : CoopNote;

/// <summary>Convidado → host: isto mudou de tanto no meu jogo. <paramref name="Source"/> e <paramref name="Number"/> fazem a repetição não
/// somar de novo.</summary>
public sealed record ValueNote(string Key, long Delta, string Source, long Number) : CoopNote;

/// <summary>Convidado → host: o jogo daqui segura esta cena à espera da sala (<paramref name="On"/>), ou deixou de segurar.
/// <paramref name="Never"/>: não vai chegar, porque já a viu ou não a tem.</summary>
public sealed record ReadyNote(string Key, bool On, bool Never = false) : CoopNote;

/// <summary>Host → todos: alguém chegou a uma cena que espera por todos.</summary>
public sealed record GatherNote(string Key, string Who) : CoopNote;

/// <summary>Host → quem segura esta cena: pode começar.</summary>
public sealed record BeginNote(string Key) : CoopNote;

/// <summary>Host → todos: o total da sala, e até onde cada um já entrou nele. <paramref name="Turn"/> cresce a cada mudança: um total mais
/// velho que chegue depois não vale.</summary>
public sealed record TotalNote(string Key, long Total, long Turn, IReadOnlyDictionary<string, ValueSeen> Seen) : CoopNote;

/// <summary>Convidado → host: onde está o jogo dele, em que partida ele entrou (0 = nenhuma) e o que o jogo dele exige (só quando muda).</summary>
public sealed record StageNote(CoopStage Stage, uint Run, IReadOnlyDictionary<string, string>? Needs = null) : CoopNote;

/// <summary>Host → todos: a dificuldade em que ele joga, no nome que o jogo deu.</summary>
public sealed record DifficultyNote(string Name) : CoopNote;

/// <summary>Host → todos: a sala, com ou sem jogo. <paramref name="Run"/> = a partida de agora; 0 = o host não está no mundo.</summary>
public sealed record LobbyNote(uint Run, IReadOnlyDictionary<uint, LobbyPeer> Peers, CoopOptions Options, IReadOnlyDictionary<string, string>? Needs = null) : CoopNote;

/// <summary>Alguém da sala. <paramref name="Playing"/> = está na partida do host.</summary>
public sealed record LobbyPeer(CoopStage Stage, bool Playing, string? Problem = null);

/// <summary>Convidado → host: posso ir até você?</summary>
public sealed record VisitNote : CoopNote;

/// <summary>Host → um convidado: a resposta.</summary>
public sealed record VisitAnswerNote(string? Refused, string Place, double X, double Y, double Z, float Yaw) : CoopNote;

/// <summary>Os assuntos e a forma escrita (JSON) das mensagens.</summary>
public static class CoopWire
{
    /// <summary>A voz não é JSON: 4 bytes da chave e o <c>CompanionVoiceChunk</c>.</summary>
    public const string Voice = "voice";

    private static readonly JsonSerializerOptions s_json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        MaxDepth = 8,
    };

    private static readonly Dictionary<string, Type> s_types = typeof(CoopNote).Assembly.GetTypes()
        .Where(t => t is { IsAbstract: false } && t.IsSubclassOf(typeof(CoopNote)))
        .ToDictionary(TopicOf, StringComparer.Ordinal);

    /// <summary>O assunto de um tipo: <c>HurtNote</c> → <c>hurt</c>.</summary>
    public static string TopicOf(Type type) => type.Name[..^"Note".Length].ToLowerInvariant();

    /// <summary>Escreve.</summary>
    public static (string Topic, byte[] Data) Write(CoopNote note) => (TopicOf(note.GetType()), JsonSerializer.SerializeToUtf8Bytes(note, note.GetType(), s_json));

    /// <summary>Lê; nulo = assunto desconhecido ou conteúdo estragado (nunca lança).</summary>
    /// <param name="topic">O assunto.</param>
    /// <param name="data">O conteúdo.</param>
    /// <param name="from">Quem mandou (no host); nulo = vale o que o host escreveu.</param>
    public static CoopNote? Read(string topic, ReadOnlySpan<byte> data, uint? from = null)
    {
        if (!s_types.TryGetValue(topic, out var type))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize(data, type, s_json) is CoopNote note ? note with { From = from ?? note.From } : null;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return null;
        }
    }
}
