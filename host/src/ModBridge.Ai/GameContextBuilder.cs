using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModBridge.Sdk;
using EntityState = ModBridge.Protocol.V1.EntityState;
using PerceptionReport = ModBridge.Protocol.V1.PerceptionReport;
using Value = ModBridge.Protocol.V1.Value;
using Vec3 = ModBridge.Protocol.V1.Vec3;
using WorldState = ModBridge.Protocol.V1.WorldState;

namespace ModBridge.Ai;

/// <summary>
/// Monta o contexto do jogo para a IA: uma linha por seção em pt-BR (ou JSON), só com as seções cujas capacidades a
/// sessão tem. Falha numa seção = seção omitida (log debug). Com <see cref="GameContextOptions.MaxTokens"/>, corta:
/// primeiro encurta Percepção/Companheiros/Por perto/Eventos, depois remove seções; as Notas saem por último.
/// </summary>
/// <example>
/// <code>
/// Jogo: minecraft 26.4.1
/// Jogador: Alice #p1 em (12.3, 64.0, -5.1), vida 18/20, de pé
/// Mundo: 14:30, chuva
/// Por perto (24 m): zombie #z1 (hostil) a 6 m; villager "Bob" #v2 a 10 m
/// Últimos 30 s: [há 4 s] Alice no chat: "vamos minerar"; [há 12 s] zombie levou 4 de dano
/// Notas: O jogador pediu madeira.
/// </code>
/// </example>
public static class GameContextBuilder
{
    private static readonly JsonSerializerOptions JsonWriting = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly GameContext[] ShortenOrder =
        [GameContext.Perception, GameContext.Companions, GameContext.Nearby, GameContext.RecentEvents];

    private static readonly GameContext[] RemoveOrder =
    [
        GameContext.Perception, GameContext.Companions, GameContext.Nearby, GameContext.RecentEvents,
        GameContext.World, GameContext.Player, GameContext.Session, GameContext.Notes,
    ];

    /// <summary>Monta o contexto de <paramref name="parts"/> (texto pt-BR ou JSON, conforme <paramref name="options"/>).</summary>
    public static Task<string> BuildAsync(
        GameSession session,
        EventMemory memory,
        GameContext parts,
        GameContextOptions options,
        CancellationToken ct = default) =>
        BuildAsync(session, memory, parts, options, null, ct);

    /// <summary>Igual ao público, com o log para as seções omitidas.</summary>
    internal static async Task<string> BuildAsync(
        GameSession session,
        EventMemory memory,
        GameContext parts,
        GameContextOptions options,
        IAiLog? log,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(options);
        log ??= NullAiLog.Instance;
        if (parts == GameContext.None)
        {
            return "";
        }

        var sections = await CollectAsync(session, memory, parts, options, log, ct).ConfigureAwait(false);
        Cut(sections, options.MaxTokens, options.Json);
        return Render(sections, options.Json);
    }

    // ─── coleta ───────────────────────────────────────────────────────────────────────────────

    private static async Task<List<Section>> CollectAsync(
        GameSession session,
        EventMemory memory,
        GameContext parts,
        GameContextOptions options,
        IAiLog log,
        CancellationToken ct)
    {
        var caps = session.Capabilities;
        var ids = options.IncludeIds;
        var radius = options.NearbyRadius > 0 ? options.NearbyRadius : 24;
        var maxEntities = Math.Max(1, options.MaxEntities);
        var observerWanted = string.IsNullOrWhiteSpace(options.ObserverId) ? null : options.ObserverId.Trim();

        // 1ª rodada (em paralelo): jogadores, mundo, companheiros
        var needPlayers = caps.Has(CapabilityNames.PlayerQuery)
                          && (parts & (GameContext.Player | GameContext.Nearby | GameContext.Perception | GameContext.Companions)) != 0;
        var needCompanions = caps.Has(CapabilityNames.CompanionSpawn)
                             && (Has(parts, GameContext.Companions)
                                 || (observerWanted is not null && (parts & (GameContext.Nearby | GameContext.Perception)) != 0));
        var playersTask = needPlayers
            ? SafeAsync(() => session.Player.GetPlayersAsync(ct), "jogadores", log, ct)
            : Task.FromResult<IReadOnlyList<EntityState>?>(null);
        var worldTask = Has(parts, GameContext.World) && caps.Has(CapabilityNames.WorldQuery)
            ? SafeAsync(() => session.World.GetAsync(null, ct), "mundo", log, ct)
            : Task.FromResult<WorldState?>(null);
        var companionsTask = needCompanions
            ? SafeAsync(() => session.Companions.ListAsync(ct), "companheiros", log, ct)
            : Task.FromResult<IReadOnlyList<EntityState>?>(null);
        await Task.WhenAll(playersTask, worldTask, companionsTask).ConfigureAwait(false);
        var players = await playersTask.ConfigureAwait(false);
        var world = await worldTask.ConfigureAwait(false);
        var companions = await companionsTask.ConfigureAwait(false);

        var local = players?.FirstOrDefault(p => p.IsLocal) ?? players?.FirstOrDefault();
        var observer = local;
        if (observerWanted is { } oid)
        {
            observer = players?.FirstOrDefault(p => p.Id == oid)
                       ?? companions?.FirstOrDefault(c => c.Id == oid);
            if (observer is null && caps.Has(CapabilityNames.NpcQuery)
                && (parts & (GameContext.Nearby | GameContext.Perception | GameContext.Companions)) != 0)
            {
                observer = await SafeAsync(() => session.Npcs.TryGetAsync(oid, ct), "observador", log, ct)
                    .ConfigureAwait(false);
            }
        }

        var origin = observer?.Position;
        var observerId = observerWanted ?? local?.Id;

        // 2ª rodada (em paralelo): NPCs perto do observador e percepção
        var npcsTask = Has(parts, GameContext.Nearby) && caps.Has(CapabilityNames.NpcQuery)
            ? SafeAsync(
                () => session.Npcs.ListAsync(
                    near: origin,
                    radius: origin is null ? 0 : radius,
                    limit: Math.Max(maxEntities * 4, 32),
                    ct: ct),
                "por perto",
                log,
                ct)
            : Task.FromResult<IReadOnlyList<EntityState>?>(null);
        var perceptionTask = Has(parts, GameContext.Perception)
                             && caps.HasAny(CapabilityNames.PerceptionVision, CapabilityNames.PerceptionHearing)
                             && !string.IsNullOrEmpty(observerId)
            ? SafeAsync(() => session.Perception.GetAsync(observerId!, ct), "percepção", log, ct)
            : Task.FromResult<PerceptionReport?>(null);
        await Task.WhenAll(npcsTask, perceptionTask).ConfigureAwait(false);
        var npcs = await npcsTask.ConfigureAwait(false);
        var perception = await perceptionTask.ConfigureAwait(false);

        memory.Learn(players);
        memory.Learn(npcs);
        memory.Learn(companions);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var e in (players ?? []).Concat(npcs ?? []).Concat(companions ?? []))
        {
            if (!string.IsNullOrEmpty(e.Id))
            {
                names[e.Id] = EventMemory.DisplayName(e);
            }
        }

        var sections = new List<Section>();
        Try(sections, log, "sessão", () => SessionSection(session, parts));
        Try(sections, log, "jogador", () => PlayerSection(parts, local, ids));
        Try(sections, log, "mundo", () => WorldSection(parts, world, DayStartHour(session)));
        Try(sections, log, "por perto", () => NearbySection(parts, caps, npcs, players, local, observer, observerWanted, origin, radius, maxEntities, ids));
        Try(sections, log, "companheiros", () => CompanionsSection(parts, companions, observerWanted, origin, maxEntities, ids));
        Try(sections, log, "percepção", () => PerceptionSection(parts, perception, observerWanted, observer, names, maxEntities, ids));
        Try(sections, log, "eventos", () => EventsSection(parts, memory, options));
        Try(sections, log, "notas", () => NotesSection(parts, memory));
        return sections;
    }

    private static Section? SessionSection(GameSession session, GameContext parts)
    {
        if (!Has(parts, GameContext.Session))
        {
            return null;
        }

        var game = $"{session.Game} {session.GameVersion}".Trim();
        return game.Length == 0 ? null : new Section(GameContext.Session, "Jogo", "jogo") { Text = game, Json = JsonValue.Create(game) };
    }

    private static Section? PlayerSection(GameContext parts, EntityState? local, bool ids)
    {
        if (!Has(parts, GameContext.Player) || local is null)
        {
            return null;
        }

        var name = string.IsNullOrWhiteSpace(local.Name) ? "jogador" : local.Name.Trim();
        var sb = new StringBuilder(name);
        var json = new JsonObject { ["nome"] = name };
        if (ids && !string.IsNullOrEmpty(local.Id))
        {
            sb.Append(" #").Append(local.Id);
            json["id"] = local.Id;
        }

        if (local.Position is { } p)
        {
            sb.Append(" em ").Append(p.Format(1));
            json["posicao"] = Position(p);
        }

        if (Health(local) is { } health)
        {
            sb.Append(", ").Append(health);
            json["vida"] = Math.Round(local.Health, 1);
            json["vidaMax"] = Math.Round(local.MaxHealth, 1);
        }

        if (Pose(local.Pose) is { } pose)
        {
            sb.Append(", ").Append(pose);
            json["pose"] = pose;
        }

        if (!string.IsNullOrWhiteSpace(local.World))
        {
            sb.Append(", mundo ").Append(local.World);
            json["mundo"] = local.World;
        }

        return new Section(GameContext.Player, "Jogador", "jogador") { Text = sb.ToString(), Json = json };
    }

    /// <summary>
    /// Hora do relógio em que o dia do jogo começa (<c>time_of_day_ms = 0</c>), do parâmetro <c>day_start_hour</c> da
    /// capacidade <c>world.query</c> (ex.: Minecraft = 6, o nascer do sol). Sem o parâmetro: 0 (meia-noite).
    /// </summary>
    internal static double DayStartHour(GameSession session)
    {
        var value = session.Capabilities.GetParam(CapabilityNames.WorldQuery, "day_start_hour");
        return value?.KindCase switch
        {
            Value.KindOneofCase.IntValue => value.IntValue,
            Value.KindOneofCase.DoubleValue => value.DoubleValue,
            Value.KindOneofCase.StringValue when double.TryParse(value.StringValue, NumberStyles.Float, CultureInfo.InvariantCulture, out var h) => h,
            _ => 0,
        };
    }

    private static Section? WorldSection(GameContext parts, WorldState? world, double dayStartHour)
    {
        if (!Has(parts, GameContext.World) || world is null)
        {
            return null;
        }

        var json = new JsonObject();
        var bits = new List<string>();
        if (world.DayLengthMs > 0)
        {
            var clock = Clock(world.TimeOfDayMs, world.DayLengthMs, dayStartHour);
            bits.Add(clock);
            json["hora"] = clock;
        }

        if (Weather(world.Weather) is { } weather)
        {
            bits.Add(weather);
            json["clima"] = weather;
        }

        return bits.Count == 0 ? null : new Section(GameContext.World, "Mundo", "mundo") { Text = string.Join(", ", bits), Json = json };
    }

    private static Section? NearbySection(
        GameContext parts,
        CapabilitySet caps,
        IReadOnlyList<EntityState>? npcs,
        IReadOnlyList<EntityState>? players,
        EntityState? local,
        EntityState? observer,
        string? observerWanted,
        Vec3? origin,
        double radius,
        int maxEntities,
        bool ids)
    {
        if (!Has(parts, GameContext.Nearby)
            || !caps.HasAny(CapabilityNames.NpcQuery, CapabilityNames.PlayerQuery)
            || (npcs is null && players is null))
        {
            return null;
        }

        var skip = observerWanted ?? observer?.Id ?? local?.Id;
        var found = new List<(EntityState Entity, double Distance)>();
        foreach (var e in (npcs ?? []).Concat((players ?? []).Where(p => p.Id != local?.Id || observerWanted is not null)))
        {
            if (string.IsNullOrEmpty(e.Id) || e.Id == skip || found.Any(f => f.Entity.Id == e.Id))
            {
                continue;
            }

            var d = origin is null ? double.NaN : e.DistanceTo(origin);
            if (origin is not null && !(d <= radius))
            {
                continue;
            }

            found.Add((e, d));
        }

        var items = found
            .OrderBy(f => double.IsNaN(f.Distance) ? double.MaxValue : f.Distance)
            .Take(maxEntities)
            .Select(f => EntityItem(f.Entity, f.Distance, ids, health: false))
            .ToList();
        var label = origin is null ? "Por perto" : $"Por perto ({EventMemory.FormatNumber(radius)} m)";
        return new Section(GameContext.Nearby, label, "porPerto") { Items = items, Empty = "ninguém" };
    }

    private static Section? CompanionsSection(
        GameContext parts,
        IReadOnlyList<EntityState>? companions,
        string? observerWanted,
        Vec3? origin,
        int maxEntities,
        bool ids)
    {
        if (!Has(parts, GameContext.Companions) || companions is null)
        {
            return null;
        }

        var items = companions
            .Where(c => c.Id != observerWanted)
            .Select(c => (Entity: c, Distance: origin is null ? double.NaN : c.DistanceTo(origin)))
            .OrderBy(f => double.IsNaN(f.Distance) ? double.MaxValue : f.Distance)
            .Take(maxEntities)
            .Select(f => EntityItem(f.Entity, f.Distance, ids, health: true))
            .ToList();
        return new Section(GameContext.Companions, "Companheiros", "companheiros") { Items = items, Empty = "nenhum" };
    }

    private static Section? PerceptionSection(
        GameContext parts,
        PerceptionReport? report,
        string? observerWanted,
        EntityState? observer,
        IReadOnlyDictionary<string, string> names,
        int maxEntities,
        bool ids)
    {
        if (!Has(parts, GameContext.Perception) || report is null)
        {
            return null;
        }

        var items = new List<Item>();
        foreach (var seen in report.Seen.OrderBy(s => s.Distance).Take(maxEntities))
        {
            var id = seen.Entity?.Id ?? "";
            var what = names.TryGetValue(id, out var n) ? n : EventMemory.ShortType(seen.Type);
            var sb = new StringBuilder("vê ").Append(what);
            var json = new JsonObject { ["tipo"] = "visto", ["nome"] = what };
            if (ids && id.Length > 0)
            {
                sb.Append(" #").Append(id);
                json["id"] = id;
            }

            sb.Append(" a ").Append(EventMemory.FormatNumber(seen.Distance)).Append(" m");
            json["distancia"] = Math.Round(seen.Distance, 1);
            if (!seen.LineOfSight)
            {
                sb.Append(" (sem visada)");
                json["visada"] = false;
            }

            items.Add(new Item(sb.ToString(), json));
        }

        foreach (var heard in report.Heard.OrderBy(h => h.Distance).Take(maxEntities))
        {
            var sound = string.IsNullOrWhiteSpace(heard.Sound) ? "um som" : heard.Sound;
            var sb = new StringBuilder("ouve ").Append(sound);
            var json = new JsonObject { ["tipo"] = "ouvido", ["som"] = sound };
            if (heard.Distance > 0)
            {
                sb.Append(" a ").Append(EventMemory.FormatNumber(heard.Distance)).Append(" m");
                json["distancia"] = Math.Round(heard.Distance, 1);
            }

            if (!string.IsNullOrWhiteSpace(heard.Category))
            {
                sb.Append(" (").Append(heard.Category).Append(')');
                json["categoria"] = heard.Category;
            }

            items.Add(new Item(sb.ToString(), json));
        }

        var label = observerWanted is not null && observer is not null
            ? $"Percepção de {EventMemory.DisplayName(observer)}"
            : "Percepção";
        return new Section(GameContext.Perception, label, "percepcao") { Items = items, Empty = "nada" };
    }

    private static Section? EventsSection(GameContext parts, EventMemory memory, GameContextOptions options)
    {
        if (!Has(parts, GameContext.RecentEvents))
        {
            return null;
        }

        var window = options.RecentWindow > TimeSpan.Zero ? options.RecentWindow : TimeSpan.FromSeconds(30);
        var entries = memory.DescribeEntries(window, Math.Max(1, options.MaxEvents), options.EventTypes?.ToList());
        var items = entries.Select(t => new Item(t, JsonValue.Create(t)!)).ToList();
        return new Section(GameContext.RecentEvents, "Últimos " + EventMemory.Ago(window), "eventos") { Items = items, Empty = "nada" };
    }

    private static Section? NotesSection(GameContext parts, EventMemory memory)
    {
        if (!Has(parts, GameContext.Notes))
        {
            return null;
        }

        var notes = memory.Notes;
        if (notes.Count == 0)
        {
            return null;
        }

        var items = notes
            .Select(n => n.Length > 0 && ".!?…".Contains(n[^1]) ? n : n + ".")
            .Select(n => new Item(n, JsonValue.Create(n)!))
            .ToList();
        return new Section(GameContext.Notes, "Notas", "notas") { Items = items, Separator = " " };
    }

    // ─── corte e texto ────────────────────────────────────────────────────────────────────────

    /// <summary>Encurta e remove seções até caber em <paramref name="maxTokens"/> (≈ 4 caracteres por token).</summary>
    private static void Cut(List<Section> sections, int maxTokens, bool json)
    {
        if (maxTokens <= 0)
        {
            return;
        }

        var maxChars = (long)maxTokens * 4;
        for (var guard = 0; guard < 2000 && Render(sections, json).Length > maxChars; guard++)
        {
            var shorten = ShortenOrder
                .Select(p => sections.FirstOrDefault(s => s.Part == p && s.Items is { Count: > 1 }))
                .FirstOrDefault(s => s is not null);
            if (shorten is not null)
            {
                shorten.Items!.RemoveAt(shorten.Items.Count - 1);
                shorten.Dropped++;
                continue;
            }

            var remove = RemoveOrder
                .Select(p => sections.FirstOrDefault(s => s.Part == p))
                .FirstOrDefault(s => s is not null);
            if (remove is null)
            {
                break;
            }

            sections.Remove(remove);
        }
    }

    private static string Render(List<Section> sections, bool json)
    {
        if (json)
        {
            var root = new JsonObject();
            foreach (var s in sections)
            {
                root[s.Key] = s.Items is null
                    ? s.Json?.DeepClone()
                    : new JsonArray(s.Items.Select(i => i.Json.DeepClone()).ToArray());
            }

            return sections.Count == 0 ? "" : root.ToJsonString(JsonWriting);
        }

        var sb = new StringBuilder();
        foreach (var s in sections)
        {
            if (sb.Length > 0)
            {
                sb.Append('\n');
            }

            sb.Append(s.Label).Append(": ");
            if (s.Items is null)
            {
                sb.Append(s.Text);
            }
            else if (s.Items.Count == 0)
            {
                sb.Append(s.Empty);
            }
            else
            {
                sb.Append(string.Join(s.Separator, s.Items.Select(i => i.Text)));
                if (s.Dropped > 0)
                {
                    sb.Append(s.Separator).Append('+').Append(s.Dropped.ToString(CultureInfo.InvariantCulture));
                }
            }
        }

        return sb.ToString();
    }

    // ─── ajudantes ────────────────────────────────────────────────────────────────────────────

    private static bool Has(GameContext parts, GameContext part) => (parts & part) == part;

    private static void Try(List<Section> sections, IAiLog log, string what, Func<Section?> build)
    {
        try
        {
            if (build() is { } section)
            {
                sections.Add(section);
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            log.Debug($"Contexto do jogo: seção \"{what}\" omitida ({e.Message}).");
        }
    }

    private static async Task<T?> SafeAsync<T>(Func<Task<T>> fetch, string what, IAiLog log, CancellationToken ct)
    {
        try
        {
            return await fetch().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            log.Debug($"Contexto do jogo: seção \"{what}\" omitida ({e.Message}).");
            return default;
        }
    }

    private static Item EntityItem(EntityState e, double distance, bool ids, bool health)
    {
        var shortType = e.IsPlayer ? "jogador" : EventMemory.ShortType(e.Type);
        var name = string.IsNullOrWhiteSpace(e.Name) ? null : e.Name.Trim();
        var sb = new StringBuilder();
        var json = new JsonObject();
        if (e.IsCompanion && name is not null)
        {
            sb.Append('"').Append(name).Append('"');
        }
        else
        {
            sb.Append(shortType);
            if (name is not null && !string.Equals(name, shortType, StringComparison.OrdinalIgnoreCase))
            {
                sb.Append(" \"").Append(name).Append('"');
            }
        }

        json["tipo"] = shortType;
        if (name is not null)
        {
            json["nome"] = name;
        }

        if (ids && !string.IsNullOrEmpty(e.Id))
        {
            sb.Append(" #").Append(e.Id);
            json["id"] = e.Id;
        }

        if (e.IsHostile)
        {
            sb.Append(" (hostil)");
            json["hostil"] = true;
        }

        if (double.IsFinite(distance))
        {
            sb.Append(" a ").Append(EventMemory.FormatNumber(distance)).Append(" m");
            json["distancia"] = Math.Round(distance, 1);
        }

        if (health && Health(e) is { } h)
        {
            sb.Append(", ").Append(h);
            json["vida"] = Math.Round(e.Health, 1);
            json["vidaMax"] = Math.Round(e.MaxHealth, 1);
        }

        return new Item(sb.ToString(), json);
    }

    private static string? Health(EntityState e)
    {
        if (!e.Alive && e.MaxHealth > 0 && e.Health <= 0)
        {
            return "morto";
        }

        return e.MaxHealth > 0
            ? $"vida {EventMemory.FormatNumber(e.Health)}/{EventMemory.FormatNumber(e.MaxHealth)}"
            : null;
    }

    private static JsonArray Position(Vec3 p) =>
        new(JsonValue.Create(Math.Round(p.X, 1)), JsonValue.Create(Math.Round(p.Y, 1)), JsonValue.Create(Math.Round(p.Z, 1)));

    /// <summary>
    /// Hora <c>hh:mm</c> de um dia de <paramref name="dayLengthMs"/>; <paramref name="dayStartHour"/> é a hora do relógio
    /// em que o dia do jogo começa (0 = meia-noite; Minecraft = 6).
    /// </summary>
    internal static string Clock(long timeOfDayMs, long dayLengthMs, double dayStartHour = 0)
    {
        var t = ((timeOfDayMs % dayLengthMs) + dayLengthMs) % dayLengthMs;
        var minutes = (int)Math.Floor((double)t / dayLengthMs * 1440 + dayStartHour * 60);
        minutes = ((minutes % 1440) + 1440) % 1440;
        return string.Create(CultureInfo.InvariantCulture, $"{minutes / 60:00}:{minutes % 60:00}");
    }

    private static string? Weather(string? weather) => weather?.Trim().ToLowerInvariant() switch
    {
        null or "" => null,
        WeatherKinds.Clear => "céu limpo",
        WeatherKinds.Rain => "chuva",
        WeatherKinds.Thunder => "tempestade",
        _ => weather!.Trim(),
    };

    private static string? Pose(string? pose) => pose?.Trim().ToLowerInvariant() switch
    {
        null or "" => null,
        "standing" => "de pé",
        "crouching" or "sneaking" => "agachado",
        "swimming" => "nadando",
        "sleeping" => "dormindo",
        "flying" or "fall_flying" => "voando",
        "dying" => "morrendo",
        _ => pose!.Trim(),
    };

    private sealed class Section(GameContext part, string label, string key)
    {
        public GameContext Part { get; } = part;

        public string Label { get; } = label;

        public string Key { get; } = key;

        public string? Text { get; init; }

        public JsonNode? Json { get; init; }

        public List<Item>? Items { get; init; }

        public string Empty { get; init; } = "nenhum";

        public string Separator { get; init; } = "; ";

        public int Dropped { get; set; }
    }

    private sealed record Item(string Text, JsonNode Json);
}
