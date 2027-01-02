using ModBridge.Coop.Rules;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Coop;

// O lado que decide. Nada aqui roda num convidado.
public sealed partial class CoopPlay
{
    private const int MaxEnemies = 40;

    /// <summary>Com o mapa inteiro na região. O quadro das poses leva até 128.</summary>
    private const int MaxEnemiesInMap = 110;

    /// <summary>Um inimigo a até esta distância de alguém vai no ritmo dos jogadores.</summary>
    private const double CloseM = 20;

    private static readonly TimeSpan EnemyPatience = TimeSpan.FromSeconds(3);

    /// <summary>O aviso do último golpe pode chegar depois da morte: a experiência espera por ele.</summary>
    private static readonly TimeSpan LastBlow = TimeSpan.FromSeconds(0.5);

    private const double MaxXp = 1_000_000;

    private sealed class Enemy
    {
        public required uint Key { get; init; }

        public required string Id { get; init; }

        public required EnemyInfo Info { get; set; }

        public bool Ally => CoopKeys.IsAlly(Key);

        public uint Every { get; set; }

        public DateTimeOffset Seen { get; set; }

        /// <summary>Quem o acertou (ou estava em combate quando ele caiu).</summary>
        public HashSet<uint> Fighters { get; } = [];

        /// <summary>De quem foi o último golpe; 0 = de nenhum jogador.</summary>
        public uint Last { get; private set; }

        /// <summary>Quanto o jogo do host diz que ele vale; 0 = o jogo não informa.</summary>
        public double Xp { get; set; }

        public void StruckBy(uint peer)
        {
            Fighters.Add(peer);
            Last = peer;
        }
    }

    private readonly List<(Enemy Enemy, DateTimeOffset At)> _defeated = [];

    private readonly Dictionary<string, Enemy> _enemies = new(StringComparer.Ordinal);
    private readonly Dictionary<uint, CoopAskView> _joinAsks = [];
    private readonly Dictionary<uint, DateTimeOffset> _joinUntil = [];
    private readonly Dictionary<uint, CoopAskView> _visitAsks = [];
    private readonly Dictionary<uint, string> _tokens = [];
    private readonly HitRules _hits = new();
    private readonly DownedRules _downs = new();
    private Dictionary<string, Vec3> _positions = [];
    private uint _lastEnemy;
    private double _day;

    private async Task HostCycleAsync(CancellationToken ct)
    {
        var support = _game.About.Support;
        if (support is { Bodies: true, Combat: true })
        {
            await ReadPlacesAsync(ct).ConfigureAwait(false);
            if (await TryAsync("inimigos", () => EnemiesAsync(ct)).ConfigureAwait(false))
            {
                await TryAsync("lugares", () => TellPlacesAsync(ct)).ConfigureAwait(false);
            }

            await RewardAsync(ct).ConfigureAwait(false);
        }

        if (support.Combat && Due("quedas", 0.25))
        {
            await TryAsync("quedas", () => DownsAsync(ct)).ConfigureAwait(false);
        }

        if (Due("céu", 1))
        {
            await TryAsync("hora e clima", async () =>
            {
                var w = await _game.WorldAsync(ct).ConfigureAwait(false);
                _day = w.DayLengthMs > 0 ? w.GameTimeMs / (double)w.DayLengthMs : 0;
                await ToAllAsync(new SkyNote(w.World, w.TimeOfDayMs, w.DayLengthMs, WeatherOf(w)), ct).ConfigureAwait(false);
            }).ConfigureAwait(false);
        }

        if (Due("entregas", 5))
        {
            foreach (var peer in Players.ToList())
            {
                await GrantAgainAsync(peer, ct).ConfigureAwait(false);
            }

            SaveLedger();
            foreach (var old in _joinUntil.Where(j => j.Value < Now).Select(j => j.Key).ToList())
            {
                _joinUntil.Remove(old);
                _joinAsks.Remove(old);
            }
        }
    }

    // ------------------------------------------------------------ inimigos: identidade, ritmo, vida

    /// <summary>Falso = ele saiu de perto depois da lista; os outros continuam.</summary>
    private async Task<bool> ShareEnemyAsync(uint key, string id, uint every, CancellationToken ct)
    {
        try
        {
            await DoAsync(new CoopRequest { Share = new CoopShare { Key = key, EntityId = id, Every = every } }, ct).ConfigureAwait(false);
            return true;
        }
        catch (ModBridgeNotFoundException)
        {
            return false;
        }
    }

    private async Task EnemiesAsync(CancellationToken ct)
    {
        var npcs = await _game.NpcsAsync(ct).ConfigureAwait(false);
        _positions = npcs.Where(n => n.Position is not null).ToDictionary(n => n.Id, n => n.Position, StringComparer.Ordinal);
        var people = Players.Select(p => _where.GetValueOrDefault(p)).OfType<WhereNote>().Where(w => w.Ready).ToList();
        double Nearest(EntityState n) => people.Where(w => RegionRules.Sees(w, n.World))
            .Select(w => n.DistanceTo(new Vec3(w.X, w.Y, w.Z))).DefaultIfEmpty(double.PositiveInfinity).Min();

        List<EnemyInfo> added = [];
        List<LifeInfo> lives = [];
        var now = Now;
        var cut = false;
        foreach (var (n, near) in npcs.Where(n => n.Position is not null && (_enemies.ContainsKey(n.Id) || (n.IsHostile && (n.Alive || IsOldDead(n)) && !n.IsCompanion && !_keys.ContainsKey(n.Id)) || IsNewAlly(n)))
                     .Select(n => (n, Nearest(n))).OrderBy(x => !x.n.Alive).ThenBy(x => x.Item2))
        {
            var ally = _enemies.TryGetValue(n.Id, out var known) ? known.Ally : IsNewAlly(n);
            var every = ally || near <= CloseM || Flag(n.Extra, "in_combat") == true ? 1 : FarEvery;
            if (!_enemies.TryGetValue(n.Id, out var enemy))
            {
                // À espera, ainda fora do mundo: os amigos têm o deles assim também. Conta quando sair, ou se cair ali mesmo.
                if (n.Alive && Flag(n.Extra, "waiting") == true)
                {
                    continue;
                }

                // Pode ser o corpo de um amigo, que acaba de surgir: quando a resposta chegar, já se sabe.
                if (!ally && _birth != 0 && Flag(n.Extra, "dynamic") == true)
                {
                    continue;
                }

                if (!ally && _enemies.Count >= (_game.About.Support.WholeMap ? MaxEnemiesInMap : MaxEnemies))
                {
                    cut = true;
                    continue;
                }

                // De quem já estava morto não há pose a mandar: só o aviso, para ele cair também no jogo de quem chega.
                var key = ally ? CoopKeys.Ally(_lastAlly++) : CoopKeys.Enemy(_lastEnemy++);
                if (n.Alive && !await ShareEnemyAsync(key, n.Id, every, ct).ConfigureAwait(false))
                {
                    continue;
                }

                Map(key, n.Id);
                enemy = new Enemy { Key = key, Id = n.Id, Info = InfoOf(key, n), Every = n.Alive ? every : 0 };
                _enemies[n.Id] = enemy;
                added.Add(enemy.Info);
            }

            enemy.Seen = now;
            if (enemy.Every != every && (!enemy.Info.Dead || (enemy.Every == 0 && n.Alive)))
            {
                if (!await ShareEnemyAsync(enemy.Key, n.Id, every, ct).ConfigureAwait(false))
                {
                    continue;
                }

                enemy.Every = every;
            }

            enemy.Xp = Number(n.Extra, "experience") is var xp && double.IsFinite(xp) && xp > 0 ? Math.Min(xp, MaxXp) : enemy.Xp;
            var info = InfoOf(enemy.Key, n);
            var died = info.Dead && !enemy.Info.Dead;
            if (died || Math.Abs(info.Health - enemy.Info.Health) > 0.5 || Math.Abs(info.MaxHealth - enemy.Info.MaxHealth) > 0.5)
            {
                lives.Add(new LifeInfo(info.Key, info.Health, info.MaxHealth, info.Dead));
            }

            // Visto enquanto a área carregava, ele ainda não tinha mapa. Sem este aviso, os amigos nunca o ligariam ao deles.
            if (info.World != enemy.Info.World && !added.Contains(enemy.Info))
            {
                added.Add(info);
            }

            enemy.Info = info;
            if (died && !enemy.Ally)
            {
                // Agora: daqui a pouco o combate acaba e ninguém mais está nele.
                enemy.Fighters.UnionWith(Players.Where(p => _where.GetValueOrDefault(p) is { InCombat: true } && WithHost(p)));
                _defeated.Add((enemy, now + LastBlow));
                await TryAsync("loot do inimigo", () => RecordAsync(n.Id, n.Name, info.Dynamic, ct)).ConfigureAwait(false);
            }
        }

        _enemiesCut = cut;
        if (added.Count > 0)
        {
            await SendEnemiesAsync(0, added, ct).ConfigureAwait(false);
        }

        if (lives.Count > 0)
        {
            await ToAllAsync(new LivesNote(lives), ct).ConfigureAwait(false);
        }

        var gone = _enemies.Values.Where(e => now - e.Seen > EnemyPatience).ToList();
        foreach (var e in gone)
        {
            _enemies.Remove(e.Id);
            _allyStates.Remove(e.Key);
            Unmap(e.Key);
            await TryAsync("inimigo longe", () => DoAsync(new CoopRequest { Unshare = new CoopUnshare { Key = e.Key } }, ct)).ConfigureAwait(false);
        }

        if (gone.Count > 0)
        {
            await ToAllAsync(new GoneNote([.. gone.Select(e => e.Key)]), ct).ConfigureAwait(false);
        }
    }

    private bool WithHost(uint peer) => peer == Self || RegionRules.Inside(_where.GetValueOrDefault(Self), _where.GetValueOrDefault(peer), true, _game.About.Support.WholeMap);

    private async Task RewardAsync(CancellationToken ct)
    {
        foreach (var (enemy, _) in _defeated.Where(d => d.At <= Now).ToList())
        {
            _defeated.RemoveAll(d => d.Enemy == enemy);
            if (enemy.Xp <= 0)
            {
                continue; // cada jogo cuida da própria experiência
            }

            foreach (var peer in Players.Where(p => _options.Xp == XpShare.Killer ? p == enemy.Last : enemy.Fighters.Contains(p)).ToList())
            {
                await TryAsync("experiência", () => ToPeerAsync(peer, new XpNote(enemy.Key, enemy.Xp), ct)).ConfigureAwait(false);
            }
        }
    }

    // Em alguns jogos o tipo é só a classe; aí a forma que cria outro igual vem em `record`.
    // Morto antes de a sala o conhecer. Só os do mapa: quem nasceu na partida e morreu não existe no jogo dos outros.
    private static bool IsOldDead(EntityState n) => !n.Alive && n.MaxHealth > 0 && Flag(n.Extra, "dynamic") != true;

    private static EnemyInfo InfoOf(uint key, EntityState n) => new(
        key, n.Id, Text(n.Extra, "record") is { Length: > 0 } record ? record : n.Type, n.Name, Flag(n.Extra, "dynamic") == true, n.World, n.Position.X, n.Position.Y, n.Position.Z, n.Health, n.MaxHealth, !n.Alive,
        n.Extra.TryGetValue("birth", out var birth) ? BirthOf(birth) : null);

    // Em pedaços: cada mensagem tem um limite de tamanho.
    private async Task SendEnemiesAsync(uint peer, IReadOnlyList<EnemyInfo> list, CancellationToken ct)
    {
        foreach (var part in list.GroupBy(e => CoopKeys.IsAlly(e.Key)).SelectMany(g => g.Chunk(20)))
        {
            CoopNote note = CoopKeys.IsAlly(part[0].Key) ? new AlliesNote(part) : new EnemiesNote(part);
            await (peer == 0 ? ToAllAsync(note, ct) : ToPeerAsync(peer, note, ct)).ConfigureAwait(false);
        }
    }

    // ------------------------------------------------------------ os pedidos

    /// <summary>Decide um pedido (de um convidado ou do próprio host).</summary>
    private Task DecideAsync(CoopNote note, CancellationToken ct) => note switch
    {
        HelloNote n => HelloAsync(n, ct),
        HitNote n => JudgeAsync(n, ct),
        FellNote n => FellAsync(n.From, ct),
        HelpNote n => HelpAsync(n, ct),
        VisitNote n => VisitAsync(n.From, ct),
        OpenNote n => OpenAsync(n, ct),
        TakeNote n => TakeAsync(n, ct),
        DropNote n => DropAsync(n, ct),
        GotNote n => Confirm(n),
        AllyOrderNote n => OrderAllyAsync(n, ct),
        StrayNote n => StrayAsync(n, ct),
        _ => Task.CompletedTask,
    };

    private Task Confirm(GotNote n)
    {
        _ledger.Confirm(TokenOf(n.From), n.Grant ?? "");
        _ledgerDirty = true;
        return Task.CompletedTask;
    }

    private string TokenOf(uint peer) => peer == Self ? _me.Token : _tokens.GetValueOrDefault(peer) ?? $"sem-codigo-{peer}";

    private async Task HelloAsync(HelloNote n, CancellationToken ct)
    {
        // Dois com o mesmo código (a pasta de dados copiada para o outro computador) dividiriam a mesma cópia: um deles vira outro.
        var token = n.Token is { Length: >= 16 and <= 64 } t ? t : Guid.NewGuid().ToString("N");
        if (token == _me.Token || _tokens.Any(k => k.Key != n.From && k.Value == token))
        {
            token = $"{token}-{NameOf(n.From)}";
        }

        _tokens[n.From] = token;
        await SyncAsync(n.From, ct).ConfigureAwait(false);
        await InformAsync($"{NameOf(n.From)} está na partida.", ct).ConfigureAwait(false);
    }

    /// <summary>Tudo que um convidado precisa saber agora.</summary>
    private async Task SyncAsync(uint peer, CancellationToken ct)
    {
        await ToPeerAsync(peer, new RulesNote(_options) { From = Self }, ct).ConfigureAwait(false);
        foreach (var note in _profiles.Values.Cast<CoopNote>().Concat(_where.Select(w => w.Value with { From = w.Key })).Concat(_equip.Values).Where(n => n.From != peer).ToList())
        {
            await ToPeerAsync(peer, note, ct).ConfigureAwait(false);
        }

        if (_difficulty.Length > 0)
        {
            await ToPeerAsync(peer, new DifficultyNote(_difficulty) { From = Self }, ct).ConfigureAwait(false);
        }

        if (_looks.Count > 0)
        {
            await ToPeerAsync(peer, new LooksNote(_looks) { From = Self }, ct).ConfigureAwait(false);
        }

        // Antes da lista: o mesmo inimigo pode ter saído e voltado com outra chave, e duas chaves mandariam nele ao mesmo tempo.
        await ToPeerAsync(peer, new OnlyNote([.. _enemies.Values.Select(e => e.Key)]), ct).ConfigureAwait(false);
        await SendEnemiesAsync(peer, [.. _enemies.Values.Select(e => e.Info)], ct).ConfigureAwait(false);
        if (_places is not null)
        {
            await ToPeerAsync(peer, _places, ct).ConfigureAwait(false);
        }

        foreach (var state in _allyStates.Values.ToList())
        {
            await ToPeerAsync(peer, state, ct).ConfigureAwait(false);
        }

        await ToPeerAsync(peer, new DownedNote(_downs.Seconds(Now)), ct).ConfigureAwait(false);
        await ToPeerAsync(peer, new DeadNote([.. _respawn.Fallen]), ct).ConfigureAwait(false);
        foreach (var drop in _dropped.Values.ToList())
        {
            await ToPeerAsync(peer, drop, ct).ConfigureAwait(false);
        }

        await GrantAgainAsync(peer, ct).ConfigureAwait(false);
        await SyncProgressAsync(peer, ct).ConfigureAwait(false);
    }

    private async Task HostForgetAsync(uint peer, CancellationToken ct)
    {
        _downs.Forget(peer);
        _respawn.Forget(peer);
        await TellDeadAsync(ct).ConfigureAwait(false);
        _tokens.Remove(peer);
        _visitAsks.Remove(peer);
        var left = _dropped.Values.Where(d => d.Owner == peer).Select(d => d.Key).ToList();
        if (left.Count > 0)
        {
            await ToAllAsync(new DropsGoneNote(left, false), ct).ConfigureAwait(false); // o item ficou no save de quem largou
        }

        await TellDownsAsync(ct).ConfigureAwait(false);
    }

    // Onde está um participante: o boneco dele no jogo do host é mais recente que o último aviso.
    private Vec3? PlaceOf(uint key)
    {
        if (_entities.TryGetValue(key, out var id) && _positions.TryGetValue(id, out var at))
        {
            return at;
        }

        return _where.TryGetValue(CoopKeys.PeerOf(key), out var w) && w.Ready && RegionRules.Sees(_where.GetValueOrDefault(Self), w.World) ? new Vec3(w.X, w.Y, w.Z) : null;
    }

    private async Task JudgeAsync(HitNote n, CancellationToken ct)
    {
        if (_downs.IsDown(CoopKeys.PeerOf(n.By)))
        {
            return;
        }

        if (CoopKeys.IsPerson(n.Key))
        {
            if (!HitRules.Allowed(n.By, n.Key, _options) || _downs.IsDown(CoopKeys.PeerOf(n.Key)))
            {
                return;
            }

            var hurt = _hits.Judge(n.By, n.Amount, n.Cause ?? "", PlaceOf(n.By), PlaceOf(n.Key), 1, Now, key: n.Key);
            if (hurt > 0)
            {
                await ToPeerAsync(CoopKeys.PeerOf(n.Key), new HurtNote(n.Key, hurt, n.Cause ?? ""), ct).ConfigureAwait(false);
            }

            return;
        }

        if (!_entities.TryGetValue(n.Key, out var id) || !_enemies.TryGetValue(id, out var enemy) || enemy.Info.Dead)
        {
            return;
        }

        // Longe do host, quem move o inimigo é o jogo de quem luta com ele: o lugar daqui não serve para conferir o alcance.
        var there = _positions.GetValueOrDefault(id);
        var far = _game.About.Support.WholeMap && there is not null && PlaceOf(CoopKeys.Player(Self)) is { } me && me.DistanceTo(there) > RegionRules.EnterM - 10;
        // Num aliado, quem o feriu foi um inimigo, no jogo do convidado que o enfrenta: o dano é o de lá.
        var scale = enemy.Ally ? 1 : _options.PlayerDamage;
        var amount = _hits.Judge(n.By, n.Amount, n.Cause ?? "", PlaceOf(n.By), far ? PlaceOf(n.By) : there, scale, Now, enemy.Info.MaxHealth, n.Key);
        if (amount > 0)
        {
            enemy.StruckBy(CoopKeys.PeerOf(n.By));
            // Tira da vida de agora; a vida nova vai a todos no próximo ciclo, junto com o que o host bateu.
            await DoAsync(new CoopRequest { Life = new CoopLife { EntityId = id, Damage = amount, DamageKind = n.Cause ?? "" } }, ct).ConfigureAwait(false);
        }
    }

    // ------------------------------------------------------------ quedas

    private async Task FellAsync(uint peer, CancellationToken ct)
    {
        if (_downs.Fell(peer, _options, Now))
        {
            await TellDownsAsync(ct).ConfigureAwait(false);
        }
    }

    private Task TellDownsAsync(CancellationToken ct) => ToAllAsync(new DownedNote(_downs.Seconds(Now)), ct);

    private double Between(uint a, uint b) => RegionRules.Distance(_where.GetValueOrDefault(a), _where.GetValueOrDefault(b));

    private async Task HelpAsync(HelpNote n, CancellationToken ct)
    {
        var refused = _downs.Help(n.From, n.Peer, Between(n.From, n.Peer), Now);
        await ToPeerAsync(n.From, new NoticeNote(refused ?? $"Levantando {NameOf(n.Peer)}: fique ao lado por {DownedRules.HelpTime.TotalSeconds:0} segundos."), ct).ConfigureAwait(false);
        if (refused is null)
        {
            await ToPeerAsync(n.Peer, new NoticeNote($"{NameOf(n.From)} está levantando você."), ct).ConfigureAwait(false);
        }
    }

    private async Task DownsAsync(CancellationToken ct)
    {
        var ended = _downs.Tick(Between, Players.ToList(), Now);
        foreach (var (peer, end, _) in ended)
        {
            await ToPeerAsync(peer, new RiseNote(end == DownedEnd.Raised, DownedRules.HealthAfter), ct).ConfigureAwait(false);
        }

        if (ended.Count > 0)
        {
            await TellDownsAsync(ct).ConfigureAwait(false);
        }
    }

    // ------------------------------------------------------------ visitas

    private async Task VisitAsync(uint peer, CancellationToken ct)
    {
        var refusal = VisitRules.Refusal(_where.GetValueOrDefault(Self), _where.GetValueOrDefault(peer));
        if (refusal is null && _options.AskBeforeVisit)
        {
            _visitAsks[peer] = new CoopAskView(peer, NameOf(peer), "");
            await ToPeerAsync(peer, new NoticeNote("Pedido enviado: esperando o host."), ct).ConfigureAwait(false);
            await SayAsync($"{NameOf(peer)} quer vir até você: responda em \"Jogar com amigos\".", ct).ConfigureAwait(false);
            return;
        }

        await AnswerAsync(peer, refusal, ct).ConfigureAwait(false);
    }

    private async Task AnswerVisitAsync(uint peer, bool accept, CancellationToken ct)
    {
        if (IsHost && _visitAsks.Remove(peer))
        {
            await AnswerAsync(peer, accept ? VisitRules.Refusal(_where.GetValueOrDefault(Self), _where.GetValueOrDefault(peer)) : "O host não aceitou agora.", ct).ConfigureAwait(false);
            Refresh();
        }
    }

    private Task AnswerAsync(uint peer, string? refusal, CancellationToken ct)
    {
        var at = _where.GetValueOrDefault(Self);
        return ToPeerAsync(peer, refusal is not null || at is null
            ? new VisitAnswerNote(refusal ?? "O host está carregando uma área. Tente daqui a pouco.", "", 0, 0, 0, 0)
            : new VisitAnswerNote(null, at.Place, at.X, at.Y, at.Z, at.Yaw), ct);
    }
}
