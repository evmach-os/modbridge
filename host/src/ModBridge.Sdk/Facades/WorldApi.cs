using ModBridge.Protocol.V1;

namespace ModBridge.Sdk;

/// <summary>Ambiente (serviço <c>World</c>). <c>world</c> nulo = mundo ativo.</summary>
public sealed class WorldApi : SessionApi
{
    internal WorldApi(GameSession session)
        : base(session)
    {
    }

    /// <summary>Estado do mundo (<c>world.query</c>).</summary>
    public Task<WorldState> GetAsync(string? world = null, CancellationToken ct = default)
    {
        var request = new GetWorldRequest { Session = SessionId, World = world ?? string.Empty };
        return CallAsync(o => Raw.World.GetWorldAsync(request, o), CapabilityNames.WorldQuery, ct);
    }

    /// <summary>Define a hora do dia, de 0 a <c>day_length_ms</c> (<c>world.time</c>).</summary>
    public Task<CommandReply> SetTimeAsync(long timeOfDayMs, string? world = null, CancellationToken ct = default)
    {
        var request = new SetTimeRequest
        {
            Session = SessionId,
            TimeOfDayMs = Math.Max(0, timeOfDayMs),
            World = world ?? string.Empty,
        };
        return CommandAsync(o => Raw.World.SetTimeAsync(request, o), CapabilityNames.WorldTime, ct);
    }

    /// <summary>
    /// Define o clima (<see cref="WeatherKinds"/>: <c>clear</c>, <c>rain</c>, <c>thunder</c>) (<c>world.weather</c>).
    /// <paramref name="duration"/> zero = padrão do jogo.
    /// </summary>
    public Task<CommandReply> SetWeatherAsync(
        string weather,
        TimeSpan duration = default,
        string? world = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(weather);
        var request = new SetWeatherRequest
        {
            Session = SessionId,
            Weather = weather,
            DurationMs = ToMs(duration),
            World = world ?? string.Empty,
        };
        return CommandAsync(o => Raw.World.SetWeatherAsync(request, o), CapabilityNames.WorldWeather, ct);
    }

    /// <summary>Coloca um bloco/objeto de cenário (ID no formato do jogo) (<c>world.block</c>).</summary>
    public Task<CommandReply> SetBlockAsync(
        Vec3 position,
        string block,
        string? world = null,
        IReadOnlyDictionary<string, object?>? extra = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(position);
        ArgumentException.ThrowIfNullOrEmpty(block);
        var request = new SetBlockRequest
        {
            Session = SessionId,
            Position = position,
            Block = block,
            World = world ?? string.Empty,
        };
        CopyExtra(request.Extra, extra);
        return CommandAsync(o => Raw.World.SetBlockAsync(request, o), CapabilityNames.WorldBlock, ct);
    }

    /// <summary>
    /// Protocolo 1.8: lê os blocos da região [<paramref name="min"/>, <paramref name="max"/>], inclusiva, em coordenadas
    /// de bloco (cada eixo arredondado para baixo; os cantos podem vir trocados) (<c>world.blocks</c>). É o "olho" do
    /// host: com isso ele procura, planeja caminho e decide o que quebrar ou colocar. Região grande é dividida em
    /// pedidos de até <see cref="BlockRegion.MaxCellsPerRequest"/> células e juntada numa só resposta. Com
    /// <paramref name="includeInfo"/>, cada tipo vem com as propriedades do jogo (<see cref="BlockRegion.InfoOf"/>:
    /// sólido, atravessável, líquido, perigoso, cai, dureza, ferramenta, nível, drop e tags).
    /// <code>
    /// var here = Cell.Of(pos);  // ModBridge.Voxels
    /// var region = await ctx.Session.World.GetBlocksAsync(new Vec3(x - 8, y - 4, z - 8), new Vec3(x + 8, y + 4, z + 8), includeInfo: true, ct: ct);
    /// var id = region.IdAt(x, y - 1, z); // "minecraft:stone"
    /// </code>
    /// </summary>
    /// <param name="min">Um canto da região.</param>
    /// <param name="max">O canto oposto.</param>
    /// <param name="includeInfo">Trazer as propriedades de cada tipo.</param>
    /// <param name="world">Mundo (nulo = o do jogador principal).</param>
    /// <param name="ct">Cancelamento.</param>
    /// <exception cref="ArgumentException">Canto nulo ou não finito, ou região com mais de <see cref="BlockRegion.MaxCells"/> células.</exception>
    public async Task<BlockRegion> GetBlocksAsync(
        Vec3 min,
        Vec3 max,
        bool includeInfo = false,
        string? world = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(min);
        ArgumentNullException.ThrowIfNull(max);
        if (!IsFinite(min) || !IsFinite(max))
        {
            throw new ArgumentException("canto não finito", nameof(min));
        }

        var x0 = (int)Math.Floor(Math.Min(min.X, max.X));
        var y0 = (int)Math.Floor(Math.Min(min.Y, max.Y));
        var z0 = (int)Math.Floor(Math.Min(min.Z, max.Z));
        var x1 = (int)Math.Floor(Math.Max(min.X, max.X));
        var y1 = (int)Math.Floor(Math.Max(min.Y, max.Y));
        var z1 = (int)Math.Floor(Math.Max(min.Z, max.Z));
        var sx = x1 - x0 + 1;
        var sy = y1 - y0 + 1;
        var sz = z1 - z0 + 1;
        if ((long)sx * sy * sz > BlockRegion.MaxCells)
        {
            throw new ArgumentException(
                $"região grande demais ({sx}x{sy}x{sz}; máximo {BlockRegion.MaxCells} células)",
                nameof(max));
        }

        var builder = new BlockRegion.Builder(x0, y0, z0, sx, sy, sz);
        foreach (var (bx, by, bz, bsx, bsy, bsz) in BlockRegion.Split(x0, y0, z0, sx, sy, sz))
        {
            var request = new GetBlocksRequest
            {
                Session = SessionId,
                World = world ?? string.Empty,
                Min = new Vec3(bx, by, bz),
                Max = new Vec3(bx + bsx - 1, by + bsy - 1, bz + bsz - 1),
                IncludeInfo = includeInfo,
            };
            var part = await CallAsync(o => Raw.World.GetBlocksAsync(request, o), CapabilityNames.WorldBlocks, ct)
                .ConfigureAwait(false);
            builder.Add(part);
        }

        return builder.Build();
    }

    /// <summary>
    /// Protocolo 1.9 (complemento): os objetos por perto (<c>world.objects</c>) — portas, baús, veios de minério,
    /// estações de fabricação, corpos, luzes, alavancas, camas e itens no chão, em vocabulário neutro
    /// (<see cref="ObjectKinds"/>; estação em <c>extra["station"]</c>, ver <see cref="CraftStations"/>). Do mais perto
    /// para o mais longe; <c>Truncated</c> = havia mais que <paramref name="limit"/>. O <c>Id</c> de cada um vale no
    /// <c>Companions.InteractAsync</c> e no <c>Player.ActivateAsync</c> (Minecraft: <c>"block:x,y,z"</c>; Skyrim: o
    /// RefID). Só lista: quem decide o que usar é o host.
    /// <code>
    /// var baus = await ctx.Session.World.GetObjectsAsync(radiusM: 24, kinds: [ObjectKinds.Container], ct: ct);
    /// var forja = (await ctx.Session.World.GetObjectsAsync(kinds: [ObjectKinds.Station], ct: ct))
    ///     .Objects.FirstOrDefault(o => o.Station() == CraftStations.Forge);
    /// </code>
    /// </summary>
    /// <param name="center">Centro da busca (nulo = o jogador principal).</param>
    /// <param name="radiusM">Raio em metros (0 = padrão do jogo, 16; máximo <see cref="ObjectKinds.MaxRadiusM"/>).</param>
    /// <param name="kinds">Só estes kinds (nulo/vazio = todos).</param>
    /// <param name="limit">Máximo de objetos (0 = 64; máximo <see cref="ObjectKinds.MaxLimit"/>).</param>
    /// <param name="world">Mundo (nulo = o do jogador principal).</param>
    /// <param name="ct">Cancelamento.</param>
    /// <exception cref="ArgumentException">Centro não finito, raio fora de 0..64 ou limite fora de 0..256.</exception>
    public Task<ObjectsResponse> GetObjectsAsync(
        Vec3? center = null,
        double radiusM = 0,
        IEnumerable<string>? kinds = null,
        int limit = 0,
        string? world = null,
        CancellationToken ct = default)
    {
        if (center is not null && !IsFinite(center))
        {
            throw new ArgumentException("centro não finito", nameof(center));
        }

        if (!double.IsFinite(radiusM) || radiusM < 0 || radiusM > ObjectKinds.MaxRadiusM)
        {
            throw new ArgumentOutOfRangeException(nameof(radiusM), radiusM, $"o raio vale de 0 a {ObjectKinds.MaxRadiusM}");
        }

        if (limit < 0 || limit > ObjectKinds.MaxLimit)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), limit, $"o limite vale de 0 a {ObjectKinds.MaxLimit}");
        }

        var request = new GetObjectsRequest
        {
            Session = SessionId,
            RadiusM = radiusM,
            Limit = limit,
            World = world ?? string.Empty,
        };
        if (center is not null)
        {
            request.Center = center;
        }

        if (kinds is not null)
        {
            request.Kinds.AddRange(kinds.Where(k => !string.IsNullOrWhiteSpace(k)).Select(k => k.Trim()));
        }

        return CallAsync(o => Raw.World.GetObjectsAsync(request, o), CapabilityNames.WorldObjects, ct);
    }

    private static bool IsFinite(Vec3 v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    /// <summary>Cria uma entidade (tipo no formato do jogo) (<c>world.spawn</c>).</summary>
    public Task<EntityState> SpawnEntityAsync(
        string type,
        Vec3 position,
        string? name = null,
        Rotation? rotation = null,
        string? world = null,
        IReadOnlyDictionary<string, object?>? extra = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(type);
        ArgumentNullException.ThrowIfNull(position);
        var request = new SpawnEntityRequest
        {
            Session = SessionId,
            Type = type,
            Position = position,
            Name = name ?? string.Empty,
            World = world ?? string.Empty,
        };
        if (rotation is not null)
        {
            request.Rotation = rotation;
        }

        CopyExtra(request.Extra, extra);
        return Session.Spawned is { } spawned
            ? spawned.AddAsync(Session, () => SpawnAsync(request, CancellationToken.None), ct)
            : SpawnAsync(request, ct);
    }

    private Task<EntityState> SpawnAsync(SpawnEntityRequest request, CancellationToken ct) =>
        CallAsync(o => Raw.World.SpawnEntityAsync(request, o), CapabilityNames.WorldSpawn, ct);

    /// <summary>Remove uma entidade (<c>world.despawn</c>).</summary>
    public async Task<CommandReply> DespawnAsync(string entityId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(entityId);
        var request = new DespawnRequest { Session = SessionId, EntityId = entityId };
        var reply = await CommandAsync(o => Raw.World.DespawnAsync(request, o), CapabilityNames.WorldDespawn, ct).ConfigureAwait(false);
        Session.Spawned?.Forget(entityId);
        return reply;
    }

    /// <summary>
    /// Protocolo 1.2: ajusta parâmetros da entidade (<c>EntityState.parameters</c>) (<c>entity.parameters</c>). Só os
    /// nomes enviados mudam; a mudança gera o evento <c>entity.parameters_changed</c>.
    /// <paramref name="entityId"/> nulo/vazio = jogador principal. Valores aceitos: <c>bool</c>, inteiros
    /// (<c>int</c>, <c>long</c>...), reais (<c>float</c>, <c>double</c>), <c>string</c>, <see cref="Vec3"/> ou um
    /// <see cref="Value"/> pronto.
    /// <code>
    /// await ctx.Session.World.SetEntityParametersAsync(null, new Dictionary&lt;string, object?&gt; { ["VRCEmote"] = 1, ["Wave"] = true });
    /// </code>
    /// </summary>
    /// <exception cref="ArgumentException">Nenhum parâmetro, nome vazio ou valor nulo.</exception>
    public Task<CommandReply> SetEntityParametersAsync(
        string? entityId,
        IReadOnlyDictionary<string, object?> parameters,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        if (parameters.Count == 0)
        {
            throw new ArgumentException("Informe pelo menos um parâmetro.", nameof(parameters));
        }

        var request = new SetEntityParametersRequest
        {
            Session = SessionId,
            EntityId = entityId ?? string.Empty,
        };
        foreach (var kv in parameters)
        {
            request.Parameters[ValidateParameterName(kv.Key)] = ToParameterValue(kv.Key, kv.Value);
        }

        return CommandAsync(o => Raw.World.SetEntityParametersAsync(request, o), CapabilityNames.EntityParameters, ct);
    }

    /// <summary>
    /// Ajusta um parâmetro da entidade (<c>entity.parameters</c>). <paramref name="entityId"/> nulo/vazio = jogador
    /// principal. Ex.: <c>SetEntityParametersAsync(null, "VRCEmote", 1)</c>.
    /// </summary>
    /// <exception cref="ArgumentException">Nome vazio ou valor nulo.</exception>
    public Task<CommandReply> SetEntityParametersAsync(
        string? entityId,
        string name,
        object? value,
        CancellationToken ct = default) =>
        SetEntityParametersAsync(
            entityId,
            new Dictionary<string, object?>(StringComparer.Ordinal) { [ValidateParameterName(name)] = value },
            ct);

    /// <summary>Ajusta um parâmetro booleano (<c>entity.parameters</c>). <paramref name="entityId"/> nulo = jogador principal.</summary>
    public Task<CommandReply> SetEntityParameterAsync(
        string name,
        bool value,
        string? entityId = null,
        CancellationToken ct = default) =>
        SetEntityParametersAsync(entityId, name, (object)value, ct);

    /// <summary>Ajusta um parâmetro inteiro (<c>entity.parameters</c>). <paramref name="entityId"/> nulo = jogador principal.</summary>
    public Task<CommandReply> SetEntityParameterAsync(
        string name,
        int value,
        string? entityId = null,
        CancellationToken ct = default) =>
        SetEntityParametersAsync(entityId, name, (object)(long)value, ct);

    /// <summary>Ajusta um parâmetro inteiro (<c>entity.parameters</c>). <paramref name="entityId"/> nulo = jogador principal.</summary>
    public Task<CommandReply> SetEntityParameterAsync(
        string name,
        long value,
        string? entityId = null,
        CancellationToken ct = default) =>
        SetEntityParametersAsync(entityId, name, (object)value, ct);

    /// <summary>Ajusta um parâmetro real (<c>entity.parameters</c>). <paramref name="entityId"/> nulo = jogador principal.</summary>
    public Task<CommandReply> SetEntityParameterAsync(
        string name,
        float value,
        string? entityId = null,
        CancellationToken ct = default) =>
        SetEntityParametersAsync(entityId, name, (object)(double)value, ct);

    /// <summary>Ajusta um parâmetro real (<c>entity.parameters</c>). <paramref name="entityId"/> nulo = jogador principal.</summary>
    public Task<CommandReply> SetEntityParameterAsync(
        string name,
        double value,
        string? entityId = null,
        CancellationToken ct = default) =>
        SetEntityParametersAsync(entityId, name, (object)value, ct);

    /// <summary>Ajusta um parâmetro de texto (<c>entity.parameters</c>). <paramref name="entityId"/> nulo = jogador principal.</summary>
    public Task<CommandReply> SetEntityParameterAsync(
        string name,
        string value,
        string? entityId = null,
        CancellationToken ct = default) =>
        SetEntityParametersAsync(entityId, name, (object)value, ct);

    /// <summary>Ajusta um parâmetro vetorial (<c>entity.parameters</c>). <paramref name="entityId"/> nulo = jogador principal.</summary>
    public Task<CommandReply> SetEntityParameterAsync(
        string name,
        Vec3 value,
        string? entityId = null,
        CancellationToken ct = default) =>
        SetEntityParametersAsync(entityId, name, (object)value, ct);

    private static string ValidateParameterName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Nome de parâmetro vazio.", nameof(name));
        }

        return name;
    }

    private static Value ToParameterValue(string name, object? value)
    {
        if (value is null)
        {
            throw new ArgumentException($"O parâmetro '{name}' está sem valor.", nameof(value));
        }

        var converted = Value.From(value);
        if (converted.KindCase == Value.KindOneofCase.None)
        {
            throw new ArgumentException($"O parâmetro '{name}' está sem valor.", nameof(value));
        }

        return converted;
    }
}
