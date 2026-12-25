using System.Globalization;
using System.Text;
using ModBridge.Sdk;
using EntityState = ModBridge.Protocol.V1.EntityState;
using Value = ModBridge.Protocol.V1.Value;

namespace ModBridge.Ai;

/// <summary>Um evento lembrado, já em texto curto (pt-BR) para o modelo.</summary>
/// <param name="Time">Quando aconteceu.</param>
/// <param name="Type">Tipo do evento (ex.: <c>player.chat</c>).</param>
/// <param name="Text">Descrição curta (ex.: <c>Alice no chat: "vamos minerar"</c>).</param>
/// <param name="SourceId">Origem do evento, se houver.</param>
/// <param name="TargetId">Alvo do evento, se houver.</param>
public sealed record MemoryEntry(DateTimeOffset Time, string Type, string Text, string? SourceId, string? TargetId);

/// <summary>
/// Memória curta dos eventos do jogo (um anel) e das notas do script, para o contexto da IA ("Últimos 30 s",
/// "Notas"). O host chama <see cref="Record"/> para cada evento despachado. Segura para várias threads; guarda só
/// textos (nada do script).
/// </summary>
public sealed partial class EventMemory
{
    private const int MaxNotes = 10;
    private const int MaxNames = 4096;
    private const int MaxTextLength = 200;
    private static readonly TimeSpan MaxClockSkew = TimeSpan.FromMinutes(1);

    private readonly object _gate = new();
    private readonly MemoryEntry?[] _ring;
    private readonly List<string> _notes = [];
    private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);
    private readonly TimeProvider _time;
    private int _next;
    private int _count;

    /// <summary>Cria a memória com espaço para <paramref name="capacity"/> eventos.</summary>
    public EventMemory(int capacity = 200)
        : this(capacity, TimeProvider.System)
    {
    }

    /// <summary>Cria a memória com um relógio próprio (testes).</summary>
    public EventMemory(int capacity, TimeProvider timeProvider)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _ring = new MemoryEntry?[capacity];
        _time = timeProvider;
    }

    /// <summary>Notas do script (as 10 mais recentes, da mais antiga para a mais nova).</summary>
    public IReadOnlyList<string> Notes
    {
        get
        {
            lock (_gate)
            {
                return _notes.ToList();
            }
        }
    }

    /// <summary>
    /// Guarda um evento (ignora <c>entity.updated</c>, mas aprende o nome da entidade dele). Nunca lança por causa do
    /// conteúdo do evento.
    /// </summary>
    public void Record(GameEvent e)
    {
        if (e is null)
        {
            return;
        }

        var now = _time.GetUtcNow();
        lock (_gate)
        {
            if (e.Entity is { } entity)
            {
                LearnLocked(entity);
            }

            if (e.Type == EventTypes.EntityUpdated)
            {
                return;
            }

            var time = e.TimestampMs > 0 ? e.Timestamp : now;
            if ((time - now).Duration() > MaxClockSkew)
            {
                time = now;
            }

            string text;
            try
            {
                text = DescribeLocked(e);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                text = e.Type;
            }

            var entry = new MemoryEntry(time, e.Type, text, NullIfEmpty(e.SourceId), NullIfEmpty(e.TargetId));
            _ring[_next] = entry;
            _next = (_next + 1) % _ring.Length;
            if (_count < _ring.Length)
            {
                _count++;
            }
        }
    }

    /// <summary>Guarda um fato livre do script (aparece em "Notas"; ficam as 10 últimas).</summary>
    public void Note(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        lock (_gate)
        {
            _notes.Add(Clip(text.Trim().ReplaceLineEndings(" "), 300));
            while (_notes.Count > MaxNotes)
            {
                _notes.RemoveAt(0);
            }
        }
    }

    /// <summary>
    /// Eventos dentro de <paramref name="window"/>, do mais recente para o mais antigo, no máximo
    /// <paramref name="max"/>. <paramref name="types"/> filtra por tipo (aceita curinga, ex.: <c>entity.*</c>).
    /// </summary>
    public IReadOnlyList<MemoryEntry> Recent(TimeSpan window, int max = 20, IReadOnlyCollection<string>? types = null)
    {
        if (max <= 0)
        {
            return [];
        }

        var since = _time.GetUtcNow() - window;
        List<MemoryEntry> all;
        lock (_gate)
        {
            all = new List<MemoryEntry>(_count);
            for (var i = 0; i < _count; i++)
            {
                var index = (_next - 1 - i + _ring.Length) % _ring.Length;
                if (_ring[index] is { } entry)
                {
                    all.Add(entry);
                }
            }
        }

        return all
            .Where(e => e.Time >= since && Matches(e.Type, types))
            .OrderByDescending(e => e.Time)
            .Take(max)
            .ToList();
    }

    /// <summary>
    /// Os eventos recentes em uma linha: <c>[há 4 s] Alice no chat: "oi"; [há 12 s] zombie levou 4 de dano</c> (do mais
    /// recente para o mais antigo). Vazio se não houver nenhum.
    /// </summary>
    public string Describe(TimeSpan window, int max = 12, IReadOnlyCollection<string>? types = null) =>
        string.Join("; ", DescribeEntries(window, max, types));

    /// <summary>Esquece os eventos, as notas e os nomes aprendidos.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            Array.Clear(_ring);
            _next = 0;
            _count = 0;
            _notes.Clear();
            _names.Clear();
        }
    }

    /// <summary>Cada evento recente já com o "[há N s]" (para o contexto do jogo).</summary>
    internal IReadOnlyList<string> DescribeEntries(TimeSpan window, int max, IReadOnlyCollection<string>? types)
    {
        var now = _time.GetUtcNow();
        return Recent(window, max, types).Select(e => $"[há {Ago(now - e.Time)}] {e.Text}").ToList();
    }

    /// <summary>Aprende nomes de entidades (o contexto do jogo chama com o que listou).</summary>
    internal void Learn(IEnumerable<EntityState>? entities)
    {
        if (entities is null)
        {
            return;
        }

        lock (_gate)
        {
            foreach (var entity in entities)
            {
                LearnLocked(entity);
            }
        }
    }

    /// <summary>"4 s" ou "3 min".</summary>
    internal static string Ago(TimeSpan elapsed)
    {
        var seconds = Math.Max(0, (int)Math.Round(elapsed.TotalSeconds));
        return seconds < 120
            ? seconds.ToString(CultureInfo.InvariantCulture) + " s"
            : (seconds / 60).ToString(CultureInfo.InvariantCulture) + " min";
    }

    /// <summary>Nome curto de uma entidade: o nome, senão o tipo sem o prefixo (<c>minecraft:zombie</c> → <c>zombie</c>).</summary>
    internal static string DisplayName(EntityState entity)
    {
        if (!string.IsNullOrWhiteSpace(entity.Name))
        {
            return entity.Name.Trim();
        }

        return string.IsNullOrWhiteSpace(entity.Type) ? entity.Id : ShortType(entity.Type);
    }

    /// <summary><c>minecraft:zombie</c> → <c>zombie</c>.</summary>
    internal static string ShortType(string type)
    {
        if (string.IsNullOrWhiteSpace(type))
        {
            return "entidade";
        }

        var i = type.LastIndexOf(':');
        return i >= 0 && i < type.Length - 1 ? type[(i + 1)..] : type;
    }

    internal static string FormatNumber(double value) => value.ToString("0.#", CultureInfo.InvariantCulture);

    private static bool Matches(string type, IReadOnlyCollection<string>? types) =>
        types is null || types.Count == 0 || types.Any(p => EventTypes.Matches(type, p));

    private static string? NullIfEmpty(string? s) => string.IsNullOrEmpty(s) ? null : s;

    private static string Clip(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";

    private void LearnLocked(EntityState entity)
    {
        var id = entity.Id;
        if (string.IsNullOrEmpty(id))
        {
            return;
        }

        if (_names.Count >= MaxNames && !_names.ContainsKey(id))
        {
            _names.Clear();
        }

        _names[id] = DisplayName(entity);
    }

    private string Who(string? id, string? fallback = null)
    {
        if (string.IsNullOrEmpty(id))
        {
            return fallback ?? "alguém";
        }

        return _names.TryGetValue(id, out var name) ? name : id;
    }

    private string DescribeLocked(GameEvent e)
    {
        var src = e.SourceId;
        var tgt = e.TargetId;
        switch (e.Type)
        {
            case EventTypes.PlayerChat:
            {
                var who = Who(src, e.GetString("name") ?? e.GetString("sender"));
                var message = Clip((e.GetString("message") ?? "").ReplaceLineEndings(" "), MaxTextLength);
                return $"{who} no chat: \"{message}\"";
            }

            case EventTypes.PlayerVoice:
                return Clip($"{Who(src, "o jogador")} disse no microfone: \"{(e.GetString("text") ?? "").ReplaceLineEndings(" ")}\"", MaxTextLength);

            // Pode ser um NPC ou outra pessoa: o texto diz que não é um pedido do jogador.
            case EventTypes.HearingSpeech:
                return Clip($"som do jogo, alguém disse (não é um pedido): \"{(e.GetString("text") ?? "").ReplaceLineEndings(" ")}\"", MaxTextLength);

            case EventTypes.EntityDamaged:
            {
                var sb = new StringBuilder(Who(src)).Append(" levou ");
                sb.Append(e.GetDouble("amount") is { } amount ? FormatNumber(amount) : "algum").Append(" de dano");
                if (!string.IsNullOrEmpty(tgt))
                {
                    sb.Append(" de ").Append(Who(tgt));
                }

                AppendCause(sb, e);
                return sb.ToString();
            }

            case EventTypes.EntityDied:
            {
                var sb = new StringBuilder(Who(src)).Append(" morreu");
                if (!string.IsNullOrEmpty(tgt))
                {
                    sb.Append(" (morto por ").Append(Who(tgt)).Append(')');
                }

                AppendCause(sb, e);
                return sb.ToString();
            }

            case EventTypes.EntitySpawned:
            {
                var entity = e.Entity;
                var name = entity is not null ? DisplayName(entity) : Who(src);
                var where = entity?.Position is { } p ? " em " + p.Format(1) : "";
                return $"{name} apareceu{where}";
            }

            case EventTypes.EntityRemoved:
                return $"{Who(src)} sumiu";

            case EventTypes.SoundPlayed:
            {
                var sb = new StringBuilder("som ").Append(e.GetString("sound") is { Length: > 0 } sound ? sound : "?");
                if (!string.IsNullOrEmpty(src))
                {
                    sb.Append(" de ").Append(Who(src));
                }

                if (e.GetString("category") is { Length: > 0 } category)
                {
                    sb.Append(" (").Append(category).Append(')');
                }

                return sb.ToString();
            }

            case EventTypes.CompanionInteract:
            {
                var sb = new StringBuilder(Who(src)).Append(" interagiu com ").Append(Who(tgt, "o companheiro"));
                if (e.GetString("item") is { Length: > 0 } item)
                {
                    sb.Append(" segurando ").Append(item);
                }

                if (e.GetBool("sneaking") == true)
                {
                    sb.Append(" (agachado)");
                }

                return sb.ToString();
            }

            case EventTypes.CompanionActionFinished:
            {
                var action = e.GetString("action") is { Length: > 0 } a ? a : "a ação";
                if (action == "mine")
                {
                    return Clip(DescribeMine(e, src), MaxTextLength);
                }

                if (DescribeTaskFinished(e, src, action) is { } task)
                {
                    return Clip(task, MaxTextLength);
                }

                var failed = e.GetBool("success") == false ? " (falhou)" : "";
                return $"{Who(src)} terminou {action}{failed}";
            }

            case EventTypes.CompanionTaskProgress:
            {
                var sb = new StringBuilder(Who(src, "o companheiro"));
                if (e.GetString("action") is { Length: > 0 } progressAction)
                {
                    sb.Append(" (").Append(TaskActionText(progressAction)).Append(')');
                }

                var detail = e.GetString("detail") is { Length: > 0 } d ? d.ReplaceLineEndings(" ") : null;
                var step = e.GetString("step") is { Length: > 0 } st ? st : null;
                sb.Append(": ").Append(detail ?? (step is null ? "trabalhando" : "etapa " + step));
                if (e.GetDouble("progress") is { } progress && double.IsFinite(progress))
                {
                    var percent = (int)Math.Round(Math.Clamp(progress, 0, 1) * 100);
                    sb.Append(" (").Append(percent.ToString(CultureInfo.InvariantCulture)).Append("%)");
                }

                return Clip(sb.ToString(), MaxTextLength);
            }

            // Protocolo 1.8: trabalhos do host (ModBridge.Voxels.VoxelJobs) — minerar, obter, cavar, ir até...
            case "host.work_finished":
            {
                var sb = new StringBuilder(Who(src, "o companheiro"));
                var job = TaskActionText(e.GetString("action") ?? "");
                if (e.GetBool("cancelled") == true)
                {
                    sb.Append(" parou (").Append(job).Append(')');
                }
                else
                {
                    sb.Append(e.GetBool("success") == false ? " não terminou " : " terminou ").Append(job);
                }

                if (e.GetString("message") is { Length: > 0 } message)
                {
                    sb.Append(": ").Append(message.ReplaceLineEndings(" "));
                }

                return Clip(sb.ToString(), MaxTextLength);
            }

            case "host.work_progress":
            {
                var sb = new StringBuilder(Who(src, "o companheiro")).Append(" (").Append(TaskActionText(e.GetString("action") ?? "")).Append("): ");
                sb.Append(e.GetString("detail") is { Length: > 0 } d ? d.ReplaceLineEndings(" ") : "trabalhando");
                if (e.GetDouble("progress") is { } progress && double.IsFinite(progress))
                {
                    sb.Append(" (").Append(((int)Math.Round(Math.Clamp(progress, 0, 1) * 100)).ToString(CultureInfo.InvariantCulture)).Append("%)");
                }

                return Clip(sb.ToString(), MaxTextLength);
            }

            // Protocolo 1.7: piloto automático do jogador (frases em EventMemory.PlayerTasks.cs).
            case EventTypes.PlayerTaskProgress:
                return Clip(DescribePlayerTaskProgress(e, src), MaxTextLength);

            case EventTypes.PlayerTaskFinished:
                return Clip(DescribePlayerTaskFinished(e, src), MaxTextLength);

            case EventTypes.CompanionHealed:
            {
                var sb = new StringBuilder(Who(src, "o companheiro")).Append(" comeu ")
                    .Append(e.GetString("item") is { Length: > 0 } item ? item : "um minério");
                sb.Append(e.GetString("source") switch
                {
                    "given" => " que ganhou",
                    "backpack" => " da mochila",
                    _ => "",
                });
                sb.Append(" e recuperou ")
                    .Append(e.GetDouble("amount") is { } amount ? FormatNumber(amount) : "um pouco")
                    .Append(" de vida");
                if (e.GetDouble("health") is { } health)
                {
                    sb.Append(" (agora ").Append(FormatNumber(health)).Append(')');
                }

                return Clip(sb.ToString(), MaxTextLength);
            }

            case EventTypes.CompanionShutdown:
            {
                var cause = e.GetString("cause") is { Length: > 0 } c ? ": " + c : "";
                return Clip($"{Who(src, "o companheiro")} desligou (sem vida{cause})", MaxTextLength);
            }

            case EventTypes.CompanionRebooted:
            {
                var sb = new StringBuilder(Who(src, "o companheiro")).Append(" religou");
                if (e.GetDouble("health") is { } health)
                {
                    sb.Append(" (vida ").Append(FormatNumber(health)).Append(')');
                }

                return sb.ToString();
            }

            case EventTypes.CompanionItemReceived:
            {
                var giver = !string.IsNullOrEmpty(src) ? src : e.GetString("from");
                var sb = new StringBuilder(Who(giver)).Append(" deu ")
                    .Append(e.GetString("item") is { Length: > 0 } item ? item : "um item");
                if (e.GetLong("count") is { } count && count > 1)
                {
                    sb.Append(" ×").Append(count.ToString(CultureInfo.InvariantCulture));
                }

                sb.Append(" para ").Append(Who(tgt, "o companheiro"));
                var slot = e.GetString("slot");
                if (e.GetBool("equipped") == true && !string.IsNullOrEmpty(slot) && slot != "backpack")
                {
                    sb.Append(" (equipou: ").Append(SlotText(slot)).Append(')');
                }
                else if (slot == "backpack")
                {
                    sb.Append(" (guardou na mochila)");
                }

                return Clip(sb.ToString(), MaxTextLength);
            }

            case EventTypes.EntityTargetChanged:
                return string.IsNullOrEmpty(tgt) ? $"{Who(src)} ficou sem alvo" : $"{Who(src)} agora mira {Who(tgt)}";

            case EventTypes.EntityParametersChanged:
            {
                var changed = e.ChangedParameters;
                var list = string.Join(", ", changed.Select(kv => $"{kv.Key}={DescribeValue(kv.Value)}"));
                return Clip($"{Who(src)} mudou parâmetros: {(list.Length > 0 ? list : "?")}", MaxTextLength);
            }

            case EventTypes.PerceptionChanged:
            {
                var parts = new List<string>();
                var gained = e.GetStringList("gained_seen");
                var lost = e.GetStringList("lost_seen");
                var heard = e.GetStringList("heard");
                if (gained.Count > 0)
                {
                    parts.Add("passou a ver " + string.Join(", ", gained.Select(id => Who(id))));
                }

                if (lost.Count > 0)
                {
                    parts.Add("deixou de ver " + string.Join(", ", lost.Select(id => Who(id))));
                }

                if (heard.Count > 0)
                {
                    parts.Add("ouviu " + string.Join(", ", heard));
                }

                return Clip($"{Who(src)} {(parts.Count > 0 ? string.Join("; ", parts) : "mudou a percepção")}", MaxTextLength);
            }

            // Protocolo 1.9 (CONTRACTS §22): regra de controle, queda, diálogo, missão e lugar.
            case EventTypes.CompanionControlReleased:
                return $"o jogo tomou {Who(src, "a companheira")} ({ControlCauseText(e.GetString("cause"))}); ordens esperam até ele devolver";

            case EventTypes.CompanionControlRestored:
                return $"o jogo devolveu {Who(src, "a companheira")}";

            case EventTypes.CompanionDowned:
            {
                var by = string.IsNullOrEmpty(tgt) ? "" : " por " + Who(tgt);
                var cause = e.GetString("cause") is { Length: > 0 } c ? $" ({c})" : "";
                return Clip($"{Who(src, "a companheira")} caiu{by}{cause}", MaxTextLength);
            }

            case EventTypes.CompanionRecovered:
                return $"{Who(src, "a companheira")} se levantou";

            case EventTypes.CompanionLost:
            {
                var far = e.GetDouble("distance_m") is { } d ? $" ({FormatNumber(d)} m)" : "";
                return $"{Who(src, "a companheira")} ficou longe do dono{far}";
            }

            case EventTypes.DialogueLine:
            {
                var speaker = e.GetString("speaker_name") is { Length: > 0 } name ? name : Who(src, "alguém");
                return Clip($"{speaker} disse: \"{e.GetString("text") ?? ""}\"", MaxTextLength);
            }

            case EventTypes.QuestUpdated:
            {
                var quest = e.GetString("name") is { Length: > 0 } name ? name : e.GetString("quest") ?? "uma missão";
                var text = e.GetString("state") switch
                {
                    "started" => $"missão iniciada: {quest}",
                    "completed" => $"missão concluída: {quest}",
                    "failed" => $"missão falhou: {quest}",
                    _ => $"missão {quest} avançou",
                };
                if (e.GetString("objective") is { Length: > 0 } objective)
                {
                    text += $" — {objective}";
                }

                return Clip(text, MaxTextLength);
            }

            case EventTypes.LocationChanged:
            {
                var place = e.GetString("name") is { Length: > 0 } name ? name : e.GetString("location") ?? "um lugar";
                var first = e.GetBool("discovered") == true ? " (pela primeira vez)" : "";
                return Clip($"{Who(src, "o jogador")} entrou em {place}{first}", MaxTextLength);
            }

            case MediaEventTypes.Screenshot:
                return "print salvo";

            case MediaEventTypes.AudioClip:
                return e.GetDouble("duration_ms") is { } ms ? $"clipe de áudio de {FormatNumber(ms / 1000)} s" : "clipe de áudio";

            case MediaEventTypes.VideoClip:
                return e.GetDouble("duration_ms") is { } vms ? $"clipe de vídeo de {FormatNumber(vms / 1000)} s" : "clipe de vídeo";

            case MediaEventTypes.ReplaySaved:
                return e.GetString("label") is { Length: > 0 } label ? $"replay salvo ({label})" : "replay salvo";

            case MediaEventTypes.Error:
                return $"erro de mídia ({e.GetString("tool") ?? "?"}): {e.GetString("message") ?? ""}".TrimEnd(' ', ':');

            default:
                return Generic(e);
        }
    }

    /// <summary>
    /// <c>companion.action_finished</c> com <c>action = "mine"</c> (protocolo 1.4): quantos blocos, o que recolheu e,
    /// na falha, o motivo (com a ferramenta que falta).
    /// </summary>
    private string DescribeMine(GameEvent e, string src)
    {
        var mined = e.GetLong("mined") ?? 0;
        var items = MinedItems(e);
        var sb = new StringBuilder(Who(src));
        if (e.GetBool("success") == false)
        {
            sb.Append(" não conseguiu minerar");
            var reason = e.GetString("reason");
            if (!string.IsNullOrEmpty(reason))
            {
                sb.Append(" (").Append(reason);
                if (e.GetString("needed") is { Length: > 0 } needed)
                {
                    sb.Append(": precisa de ").Append(needed);
                }

                sb.Append(')');
            }

            if (mined > 0)
            {
                sb.Append("; minerou ").Append(mined.ToString(CultureInfo.InvariantCulture)).Append(" bloco(s) antes");
            }
        }
        else
        {
            sb.Append(" minerou ").Append(mined.ToString(CultureInfo.InvariantCulture)).Append(" bloco(s)");
        }

        if (items.Count > 0)
        {
            sb.Append(" e recolheu ").Append(string.Join(", ", items));
        }

        return sb.ToString();
    }

    /// <summary>
    /// O <c>items</c> do fim de <c>mine</c>: lista de textos <c>"id xN"</c> (o formato do contrato) ou, por tolerância,
    /// lista de mapas <c>{id|item, count}</c>.
    /// </summary>
    private static List<string> MinedItems(GameEvent e) => ItemTexts(e, "items");

    /// <summary>
    /// Protocolo 1.6: o fim de <c>craft</c>, <c>place</c>, <c>explore</c>, <c>obtain</c> e <c>staircase</c> em texto
    /// curto (o que fabricou/obteve/achou e, na falha, o motivo com o que falta); nulo para as outras ações.
    /// </summary>
    private string? DescribeTaskFinished(GameEvent e, string src, string action)
    {
        var who = Who(src, "o companheiro");
        var failed = e.GetBool("success") == false;
        var reason = e.GetString("reason") is { Length: > 0 } r ? r : null;
        var because = reason is null ? "" : $" ({reason})";
        switch (action)
        {
            case "craft":
            {
                if (!failed)
                {
                    var crafted = ItemTexts(e, "crafted");
                    return crafted.Count > 0 ? $"{who} fabricou {string.Join(", ", crafted)}" : $"{who} fabricou o item";
                }

                var missing = ItemTexts(e, "missing");
                return missing.Count > 0
                    ? $"{who} não conseguiu fabricar ({reason ?? "missing_materials"}: falta {string.Join(", ", missing)})"
                    : $"{who} não conseguiu fabricar{because}";
            }

            case "place":
                return failed ? $"{who} não conseguiu colocar o bloco{because}" : $"{who} colocou o bloco";

            case "explore":
            {
                if (failed)
                {
                    return $"{who} não achou nada{because}";
                }

                var sb = new StringBuilder(who).Append(" achou ");
                sb.Append(e.GetString("best_kind") is { Length: > 0 } kind ? KindText(kind) : "um lugar");
                if (e.GetLong("visible_targets") is { } visible && visible > 0)
                {
                    sb.Append(" com ").Append(visible.ToString(CultureInfo.InvariantCulture)).Append(" alvo(s) à vista");
                }

                return sb.ToString();
            }

            case "obtain":
            {
                var obtained = ItemTexts(e, "obtained");
                var extras = ItemTexts(e, "extras");
                var sb = new StringBuilder(who);
                if (failed)
                {
                    sb.Append(" não conseguiu obter").Append(because);
                    if (obtained.Count > 0)
                    {
                        sb.Append("; trouxe ").Append(string.Join(", ", obtained));
                    }
                }
                else
                {
                    sb.Append(" obteve ").Append(obtained.Count > 0 ? string.Join(", ", obtained) : "o que foi pedido");
                }

                if (extras.Count > 0)
                {
                    sb.Append(failed && obtained.Count == 0 ? "; trouxe " : " e também ").Append(string.Join(", ", extras));
                }

                return sb.ToString();
            }

            case "staircase":
            {
                var depth = e.GetLong("depth");
                var dug = e.GetLong("dug");
                var sb = new StringBuilder(who);
                sb.Append(failed ? " parou a escada" : " cavou uma escada");
                if (depth is { } d)
                {
                    sb.Append(" de ").Append(d.ToString(CultureInfo.InvariantCulture)).Append(" bloco(s) para baixo");
                }

                if (dug is { } n)
                {
                    sb.Append(" (").Append(n.ToString(CultureInfo.InvariantCulture)).Append(" quebrado(s))");
                }

                return sb.Append(failed ? because : "").ToString();
            }

            default:
                return null;
        }
    }

    /// <summary>A causa do <c>companion.control_released</c> em português.</summary>
    private static string ControlCauseText(string? cause) => cause switch
    {
        "dialogue" => "diálogo",
        "scene" => "cena",
        "load" => "carregamento",
        "downed" => "caída",
        _ => "o jogo",
    };

    /// <summary>A ação do <c>companion.task_progress</c> em português (obtain → obter...).</summary>
    private static string TaskActionText(string action) => action switch
    {
        "obtain" => "obter",
        "explore" => "procurar",
        "staircase" => "escada",
        "craft" => "fabricar",
        "place" => "colocar",
        "mine" => "minerar",
        "gather" => "minerar",
        "tunnel" => "túnel",
        "break" => "quebrar bloco",
        "come" => "vir até",
        "goto" => "ir até",
        "find" => "procurar",
        _ => action,
    };

    /// <summary>O <c>kind</c> de um lugar achado pelo <c>explore</c> em português.</summary>
    private static string KindText(string kind) => kind switch
    {
        "cave" => "uma caverna",
        "ravine" => "uma ravina",
        "mountain" => "um paredão",
        "staircase" => "um lugar para cavar",
        _ => kind,
    };

    /// <summary>
    /// Os itens de <c>data[key]</c>: lista de textos <c>"id xN"</c> (o formato do contrato), um texto só ou, por
    /// tolerância, lista de mapas <c>{id|item, count}</c>.
    /// </summary>
    private static List<string> ItemTexts(GameEvent e, string key)
    {
        var result = new List<string>();
        var raw = e.Get(key);
        if (raw is null)
        {
            return result;
        }

        List<Value> values = raw.KindCase == Value.KindOneofCase.ListValue ? raw.ListValue.Values.ToList() : [raw];
        foreach (var value in values)
        {
            if (value.KindCase == Value.KindOneofCase.MapValue)
            {
                var fields = value.MapValue.Fields;
                var id = (fields.TryGetValue("id", out var i) ? i.AsString() : null)
                         ?? (fields.TryGetValue("item", out var it) ? it.AsString() : null);
                if (string.IsNullOrEmpty(id))
                {
                    continue;
                }

                var count = fields.TryGetValue("count", out var c) ? c.AsLong() ?? 1 : 1;
                result.Add(count > 1 ? $"{id} x{count.ToString(CultureInfo.InvariantCulture)}" : id);
            }
            else if (value.AsString() is { Length: > 0 } text)
            {
                result.Add(text);
            }
        }

        return result;
    }

    /// <summary>Nome de um slot do companheiro (protocolo 1.4) para o texto.</summary>
    private static string SlotText(string slot) => slot switch
    {
        "main" => "mão principal",
        "off" => "mão secundária",
        "head" => "cabeça",
        "chest" => "peito",
        "legs" => "pernas",
        "feet" => "pés",
        "backpack" => "mochila",
        _ => slot,
    };

    private static void AppendCause(StringBuilder sb, GameEvent e)
    {
        if (e.GetString("cause") is { Length: > 0 } cause)
        {
            sb.Append(" (").Append(cause).Append(')');
        }
    }

    /// <summary><c>&lt;tipo&gt; &lt;origem&gt;→&lt;alvo&gt; {chave=valor}</c>.</summary>
    private string Generic(GameEvent e)
    {
        var sb = new StringBuilder(e.Type);
        var src = e.SourceId;
        var tgt = e.TargetId;
        if (!string.IsNullOrEmpty(src) || !string.IsNullOrEmpty(tgt))
        {
            sb.Append(' ');
            if (!string.IsNullOrEmpty(src))
            {
                sb.Append(Who(src));
            }

            if (!string.IsNullOrEmpty(tgt))
            {
                sb.Append('→').Append(Who(tgt));
            }
        }

        if (e.Data.Count > 0)
        {
            sb.Append(" {")
                .Append(string.Join(", ", e.Data.Select(kv => $"{kv.Key}={DescribeValue(kv.Value)}")))
                .Append('}');
        }

        return Clip(sb.ToString(), MaxTextLength);
    }

    private static string DescribeValue(Value? value)
    {
        if (value is null)
        {
            return "null";
        }

        if (value.KindCase == Value.KindOneofCase.DoubleValue)
        {
            return FormatNumber(value.DoubleValue);
        }

        return Clip(value.Describe(), 60);
    }
}
