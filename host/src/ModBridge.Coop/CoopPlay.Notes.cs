using ModBridge.Coop.Rules;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Coop;

// O que cada mensagem faz, e os eventos do jogo daqui.
public sealed partial class CoopPlay
{
    // Quanto o mesmo personagem pode ter andado de um jogo para o outro.
    private const double TwinM = 30;

    /// <summary>O inimigo da fase mais longe que isto ainda pode não ter carregado aqui: não se faz cópia dele.</summary>
    private const double CopyM = 60;
    private const int MaxChat = 300;

    /// <summary>Convidado: os inimigos que o host anunciou.</summary>
    private readonly Dictionary<uint, EnemyInfo> _enemyInfo = [];
    private readonly Dictionary<uint, int> _bindTries = [];

    // Os inimigos do host cujo original está vivo aqui e este jogo não deixa ligar, como o alvo de uma missão deste save: a cópia deles fica.
    private readonly HashSet<uint> _ownHere = [];
    private DateTimeOffset _weatherAt;
    private bool _rulesKnown;

    // Vai do convidado para todos, passando pelo host.
    private static bool Relayed(CoopNote note) => note is ProfileNote or EquipNote or ActionNote or DoorNote or ChatNote or WhereNote or ApartNote;

    /// <summary>Host: o que um convidado pode dizer, já limpo. Nulo = descartar.</summary>
    private CoopNote? Accept(CoopNote note)
    {
        var mine = (uint key) => CoopKeys.IsPerson(key) && CoopKeys.PeerOf(key) == note.From;
        return note switch
        {
            EquipNote n => mine(n.Key) && n.Worn is { Count: <= 32 } ? n : null,
            ActionNote n => mine(n.Key) ? n : null,
            HitNote n => mine(n.By) ? n : null,
            AllyOrderNote n => CoopKeys.IsAlly(n.Key) && n.Order is Near or Away or Up ? n : null,
            ProfileNote n => n with { Name = NameOf(note.From), Avatar = n.Avatar ?? "", Body = Fine(n.Body) },
            WhereNote n => double.IsFinite(n.X + n.Y + n.Z) && n.World is not null ? n : null,
            ChatNote n => Clean(n.Text) is { Length: > 0 } text ? n with { Text = text } : null,
            ApartNote n => Clean(n.Place) is { Length: > 0 } place ? n with { Place = place } : null,
            ProgressNote or ValueNote or ReadyNote or DoorNote or HelloNote or FellNote or HelpNote or OpenNote or TakeNote or GotNote or DropNote or VisitNote
                or DiedNote or RestedNote or ReturnedNote or StrayNote => note,
            _ => null, // só o host diz isto
        };
    }

    private static string Clean(string? text)
    {
        var clean = new string((text ?? "").Where(c => !char.IsControl(c)).Take(MaxChat).ToArray());
        return clean.Trim();
    }

    private async Task ReceiveAsync(CoopNote note, CancellationToken ct)
    {
        switch (note)
        {
            // ---- de cada um, para todos
            case ProfileNote n:
                var before = _profiles.GetValueOrDefault(n.From);
                _profiles[n.From] = n;
                if (n.From != Self && before is not null && before with { From = n.From, Hands = n.Hands, Body = n.Body } != n)
                {
                    // Pôr ou tirar o headset não troca o boneco: as mãos vêm (ou deixam de vir) nas poses.
                    await RemovePuppetAsync(CoopKeys.Player(n.From), ct).ConfigureAwait(false);
                    await RemovePuppetAsync(CoopKeys.Companion(n.From), ct).ConfigureAwait(false);
                }
                else if (n.From != Self && before?.Body != n.Body)
                {
                    await DressAsync(n.From, ct).ConfigureAwait(false);
                }

                break;
            case WhereNote n when n.From != Self:
                _where[n.From] = n;
                if (_puppets.Contains(CoopKeys.Player(n.From)))
                {
                    await DoAsync(new CoopRequest { Life = new CoopLife { Key = CoopKeys.Player(n.From), Health = Math.Clamp(n.Health, 0, 1) * 100, MaxHealth = 100 } }, ct).ConfigureAwait(false);
                }

                break;
            case EquipNote n:
                _equip[n.Key] = n;
                if (n.From != Self && _puppets.Contains(n.Key))
                {
                    await EquipAsync(n, ct).ConfigureAwait(false);
                }

                break;
            case ActionNote n when n.From != Self && _puppets.Contains(n.Key):
                await DoAsync(new CoopRequest { PuppetAction = new CoopPuppetAction { Key = n.Key, Action = n.Action, Hand = n.Hand ?? "" } }, ct).ConfigureAwait(false);
                break;
            case DoorNote n when n.From != Self && RegionRules.Sees(_where.GetValueOrDefault(Self), n.World):
                await DoAsync(new CoopRequest { Door = new CoopDoor { EntityId = n.Id, Open = n.Open } }, ct).ConfigureAwait(false);
                break;
            case ChatNote n:
                Line(NameOf(n.From), n.Text);
                if (n.From != Self)
                {
                    await TryAsync("conversa no jogo", () => _game.NoticeAsync($"{NameOf(n.From)}: {n.Text}", ct)).ConfigureAwait(false);
                }

                break;

            case ApartNote n when n.From != Self:
                await SayAsync($"O jogo de {NameOf(n.From)} não conseguiu abrir o {n.Place}. {NameOf(n.From)} continua em outro capítulo e se junta à sala no próximo.", ct).ConfigureAwait(false);
                break;

            // ---- do host, para cada um
            case LooksNote n when !IsHost:
                TakeLooks(n);
                break;
            case NoticeNote n:
                await SayAsync(n.Text, ct).ConfigureAwait(false);
                break;
            case RulesNote { Options: not null } n:
                var rules = n.Options.Clean();
                var changed = _rulesKnown && rules != _options;
                (_options, _rulesKnown) = (rules, true);
                if (changed && !IsHost)
                {
                    await SayAsync("O host mudou as regras da sala. Valem daqui para a frente.", ct).ConfigureAwait(false);
                }

                break;
            case DifficultyNote n when !IsHost:
                await TakeDifficultyAsync(n, ct).ConfigureAwait(false);
                break;
            case SkyNote n when !IsHost:
                await SkyAsync(n, ct).ConfigureAwait(false);
                break;
            case EnemiesNote n when !IsHost:
                foreach (var enemy in n.Enemies.Take(128))
                {
                    _enemyInfo[enemy.Key] = enemy;
                }

                await ConfirmAsync(ct).ConfigureAwait(false); // quem estava escondido volta antes de ser ligado
                foreach (var enemy in n.Enemies.Take(128))
                {
                    await LifeAsync(enemy, ct).ConfigureAwait(false);
                }

                await LinkEnemiesAsync(ct).ConfigureAwait(false);
                break;
            case LivesNote n when !IsHost:
                foreach (var life in n.Lives)
                {
                    if (_enemyInfo.TryGetValue(life.Key, out var enemy))
                    {
                        _enemyInfo[life.Key] = enemy = enemy with { Health = life.Health, MaxHealth = life.MaxHealth, Dead = life.Dead };
                        await LifeAsync(enemy, ct).ConfigureAwait(false);
                    }
                }

                break;
            case AlliesNote { Allies: not null } n when !IsHost:
                foreach (var ally in n.Allies.Take(16).Where(a => CoopKeys.IsAlly(a.Key)))
                {
                    _enemyInfo[ally.Key] = ally;
                    await LifeAsync(ally, ct).ConfigureAwait(false);
                }

                await LinkEnemiesAsync(ct).ConfigureAwait(false);
                break;
            case AllyNote { State: not null } n when CoopKeys.IsAlly(n.Key):
                await AllyAsync(n, ct).ConfigureAwait(false);
                break;
            case GoneNote n when !IsHost:
                await LeftAsync(n.Keys, ct).ConfigureAwait(false);
                break;
            case OnlyNote { Keys: not null } n when !IsHost:
                await LeftAsync([.. _enemyInfo.Keys.Except(n.Keys)], ct).ConfigureAwait(false);
                break;
            case PlacesNote or RefusedNote when !IsHost:
                await HostSaidAsync(note, ct).ConfigureAwait(false);
                break;
            case HurtNote n:
                await HurtAsync(n, ct).ConfigureAwait(false);
                break;
            case DeadNote n:
                await DeadAsync(n, ct).ConfigureAwait(false);
                break;
            case BackNote n:
                await BackAsync(n.Place, ct).ConfigureAwait(false);
                break;
            case DiedNote or RestedNote or ReturnedNote when IsHost:
                await HostRespawnAsync(note, ct).ConfigureAwait(false);
                break;
            case DownedNote n:
                await DownedAsync(n, ct).ConfigureAwait(false);
                break;
            case RiseNote n:
                await RiseAsync(n, ct).ConfigureAwait(false);
                break;
            case VisitAnswerNote n:
                await VisitAnsweredAsync(n, ct).ConfigureAwait(false);
                break;
            case XpNote n when double.IsFinite(n.Amount) && n.Amount > 0:
                await DoAsync(new CoopRequest { Experience = new CoopExperience { EntityId = _entities.GetValueOrDefault(n.Key) ?? "", Amount = n.Amount } }, ct).ConfigureAwait(false);
                break;
            case ProgressNote n when n.From != Self:
                await ProgressAsync(n, ct).ConfigureAwait(false);
                break;
            case ReadyNote n when IsHost:
                await ReadyAsync(n, ct).ConfigureAwait(false);
                break;
            case GatherNote n:
                await GatherAsync(n, ct).ConfigureAwait(false);
                break;
            case BeginNote n:
                await BeginAsync(n, ct).ConfigureAwait(false);
                break;
            case CampaignNote or StandNote or TotalNote when !IsHost:
            case ValueNote when IsHost:
                await CampaignAsync(note, ct).ConfigureAwait(false);
                break;
            case OfferNote or OwnNote or GrantNote or LootGoneNote or DroppedNote or DropsGoneNote:
                await LootNoteAsync(note, ct).ConfigureAwait(false);
                break;
            default:
                if (IsHost)
                {
                    await DecideAsync(note, ct).ConfigureAwait(false);
                }

                break;
        }
    }

    // ------------------------------------------------------------ o jogo daqui avisou

    private async Task GameEventAsync(GameEvent e, CancellationToken ct)
    {
        switch (e.Type)
        {
            case EventTypes.CoopHit:
                await HitAsync(e, ct).ConfigureAwait(false);
                break;
            case EventTypes.CoopLootRequested when e.SourceId == _playerId || e.SourceId.Length == 0:
                await ActivatedAsync(e.TargetId, ct).ConfigureAwait(false);
                break;
            case EventTypes.CoopStray when !IsHost && _near && _hostPlaces is not null:
                var fell = Flag(e.Data, "fell") == true;
                if (fell)
                {
                    _fellHere[e.SourceId] = Now;
                }

                await ToHostAsync(new StrayNote(e.SourceId, e.Data.TryGetValue("birth", out var birth) ? BirthOf(birth) : null, fell), ct).ConfigureAwait(false);
                break;
            case EventTypes.CoopItemDropped:
                await ItemDroppedAsync(e, ct).ConfigureAwait(false);
                break;
            case EventTypes.CoopEquipment when _keys.TryGetValue(e.SourceId, out var key) && Mine(key):
                var worn = e.Data.TryGetValue("worn", out var list) ? list.AsStringList() : [];
                await ToAllAsync(new EquipNote(key, [.. worn.Take(32)], Text(e.Data, "main_hand"), Text(e.Data, "off_hand")), ct).ConfigureAwait(false);
                break;
            case EventTypes.CoopBody when e.SourceId == _playerId:
                _body = Fine(Text(e.Data, "body")); // vai no próximo perfil
                break;
            case EventTypes.CoopAction when _keys.TryGetValue(e.SourceId, out var allyKey) && CoopKeys.IsAlly(allyKey):
                await AllyHappenedAsync(allyKey, Text(e.Data, "action"), Text(e.Data, "hand"), ct).ConfigureAwait(false);
                break;
            case EventTypes.CoopAction when _keys.TryGetValue(e.SourceId, out var key) && Mine(key):
                await ToAllAsync(new ActionNote(key, Text(e.Data, "action"), Text(e.Data, "hand")), ct).ConfigureAwait(false);
                break;
            case EventTypes.CoopDoor when _where.TryGetValue(Self, out var at) && (_near || IsHost):
                await ToAllAsync(new DoorNote(at.World, e.SourceId, Flag(e.Data, "open") == true), ct).ConfigureAwait(false);
                break;
            case EventTypes.EntityDamaged or EventTypes.EntityDied when IsHost:
                if (_enemies.TryGetValue(e.SourceId, out var struck) && _keys.TryGetValue(e.TargetId, out var by) && CoopKeys.IsPerson(by) && Mine(by))
                {
                    struck.StruckBy(Self);
                }

                break;
            case EventTypes.CoopProgress when Flag(e.Data, "ready") is { } ready:
                await HoldAsync(Text(e.Data, "key"), ready, ct).ConfigureAwait(false);
                break;
            case EventTypes.CoopProgress:
                await ProgressHappenedAsync(e, ct).ConfigureAwait(false);
                break;
            case EventTypes.CoopDifficulty:
                await OwnDifficultyAsync(Text(e.Data, "difficulty"), ct).ConfigureAwait(false);
                break;
            case EventTypes.CoopApart when Clean(Text(e.Data, "place")) is { Length: > 0 } apart:
                await ToAllAsync(new ApartNote(apart), ct).ConfigureAwait(false);
                break;
            case EventTypes.CoopDowned:
                await ToHostAsync(new FellNote(), ct).ConfigureAwait(false);
                break;
            case EventTypes.CoopFell:
                await DiedAsync(Text(e.Data, "place"), ct).ConfigureAwait(false);
                break;
            case EventTypes.CoopReturned:
                await ReturnedAsync(ct).ConfigureAwait(false);
                break;
            case EventTypes.CoopRested:
                await ToHostAsync(new RestedNote(Text(e.Data, "place")), ct).ConfigureAwait(false);
                break;
            case EventTypes.CoopGotoRequested:
                await AskVisitAsync(ct).ConfigureAwait(false);
                break;
            case EventTypes.PlayerChat when e.SourceId == _playerId:
                var text = Text(e.Data, "message").Trim();
                if (text.StartsWith("!sala ", StringComparison.OrdinalIgnoreCase))
                {
                    await SendChatAsync(text["!sala ".Length..], ct).ConfigureAwait(false);
                }
                else if (text.Equals("!host", StringComparison.OrdinalIgnoreCase))
                {
                    await AskVisitAsync(ct).ConfigureAwait(false);
                }

                break;
        }
    }

    // É daqui (jogador, companheira ou, no host, um inimigo dele)?
    private bool Mine(uint key) => CoopKeys.PeerOf(key) == Self && !_puppets.Contains(key);

    private async Task SendChatAsync(string text, CancellationToken ct)
    {
        text = Clean(text);
        if (text.Length == 0)
        {
            return;
        }

        if (!IsHost)
        {
            Line(NameOf(Self), text); // o host repassa aos outros, não de volta
        }

        if (IsHost && _room.Peers.Count == 1)
        {
            await SendAsync(0, new ChatNote(text) { From = Self }, ct).ConfigureAwait(false); // na sala pode haver quem ainda não está na partida
        }

        await ToAllAsync(new ChatNote(text), ct).ConfigureAwait(false);
        Refresh();
    }

    /// <summary>Um golpe em alguém que é de outro computador. Aqui não tirou vida: quem decide é o host.</summary>
    private async Task HitAsync(GameEvent e, CancellationToken ct)
    {
        if (!_keys.TryGetValue(e.SourceId, out var victim))
        {
            return;
        }

        var amount = Number(e.Data, "amount");
        var cause = Text(e.Data, "cause");
        var attacker = _keys.GetValueOrDefault(e.TargetId);
        if (attacker != 0 && CoopKeys.IsPerson(attacker) && Mine(attacker))
        {
            await ToHostAsync(new HitNote(victim, attacker, amount, cause), ct).ConfigureAwait(false);
        }
        else if (IsHost && CoopKeys.IsPerson(victim) && !CoopKeys.IsPerson(attacker) && amount > 0 && !_downs.IsDown(CoopKeys.PeerOf(victim)))
        {
            // Um inimigo do host acertou o boneco de um amigo: o dano é dele, no jogo dele.
            await ToPeerAsync(CoopKeys.PeerOf(victim), new HurtNote(victim, Math.Min(amount, HitRules.MaxAmount) * _options.EnemyDamage, cause), ct).ConfigureAwait(false);
        }
    }

    private async Task HurtAsync(HurtNote n, CancellationToken ct)
    {
        var entity = n.Key == CoopKeys.Player(Self) ? "" : n.Key == CoopKeys.Companion(Self) ? _companionId : null;
        if (entity is null || (entity.Length == 0 && _down.ContainsKey(Self)) || !(n.Amount > 0))
        {
            return;
        }

        await DoAsync(new CoopRequest { Life = new CoopLife { EntityId = entity, Damage = n.Amount, DamageKind = n.Cause ?? "" } }, ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------ quedas

    private async Task DownedAsync(DownedNote n, CancellationToken ct)
    {
        var before = _down;
        _down = n.Seconds;
        foreach (var peer in before.Keys.Union(_down.Keys).Where(p => p != Self && before.ContainsKey(p) != _down.ContainsKey(p)))
        {
            var down = _down.ContainsKey(peer);
            await (down
                ? SayAsync($"{NameOf(peer)} caiu: chegue perto e ative para levantar.", ct)
                : InformAsync($"{NameOf(peer)} não está mais caído.", ct)).ConfigureAwait(false);
            if (_entities.TryGetValue(CoopKeys.Player(peer), out var entity))
            {
                await LockAsync(entity, down, ct).ConfigureAwait(false); // ativar um caído = ajudar
            }
        }
    }

    private async Task RiseAsync(RiseNote n, CancellationToken ct)
    {
        var life = new CoopLife { EntityId = _playerId, Dead = !n.Up };
        if (n.Up)
        {
            var max = (await _game.PlayerAsync(ct).ConfigureAwait(false)).MaxHealth;
            (life.Health, life.MaxHealth) = (Math.Max(1, max * Math.Clamp(n.Health, 0.05, 1)), 0);
        }

        await DoAsync(new CoopRequest { Life = life }, ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------ hora e clima do host

    private async Task SkyAsync(SkyNote n, CancellationToken ct)
    {
        var here = await _game.WorldAsync(ct).ConfigureAwait(false);
        if (n.DayLengthMs > 0 && here.DayLengthMs == n.DayLengthMs)
        {
            var off = Math.Abs(here.TimeOfDayMs - n.TimeOfDayMs) % n.DayLengthMs;
            if (Math.Min(off, n.DayLengthMs - off) > 60_000) // 1 minuto do jogo
            {
                await _game.SetTimeAsync(n.TimeOfDayMs, ct).ConfigureAwait(false);
            }
        }

        // O clima é da região: longe do host cada um vê o seu. Trocar leva uns segundos no jogo, então não insiste.
        if (_near && Flag(here.Extra, "interior") != true && n.World == here.World && WeatherOf(here) != n.Weather && Now - _weatherAt > TimeSpan.FromSeconds(15))
        {
            _weatherAt = Now;
            await _game.SetWeatherAsync(n.Weather, ct).ConfigureAwait(false);
        }
    }

    private static string WeatherOf(WorldState w) => Text(w.Extra, "weather_form") is { Length: > 0 } form ? form : w.Weather;

    // ------------------------------------------------------------ convidado: os inimigos do host

    private Task LifeAsync(EnemyInfo e, CancellationToken ct) =>
        _puppets.Contains(e.Key)
            ? TryAsync("vida do inimigo", async () =>
            {
                await DoAsync(new CoopRequest { Life = new CoopLife { Key = e.Key, Health = e.Health, MaxHealth = e.MaxHealth, Dead = e.Dead } }, ct).ConfigureAwait(false);
                if (e.Dead && !CoopKeys.IsAlly(e.Key) && _entities.TryGetValue(e.Key, out var body))
                {
                    await LockAsync(body, true, ct).ConfigureAwait(false);
                }
            })
            : Task.CompletedTask;

    // Na região do host, cada inimigo dele é ligado ao mesmo inimigo daqui; se ele não existe (nasceu na partida, ou aqui já
    // morreu), vira um boneco. Fora da região, os daqui voltam a ser do jogo.
    private async Task LinkEnemiesAsync(CancellationToken ct)
    {
        await TraceLinksAsync(ct).ConfigureAwait(false);
        if (!_near)
        {
            foreach (var key in _enemyInfo.Keys.Where(_puppets.Contains).ToList())
            {
                await UnlinkEnemyAsync(key, ct).ConfigureAwait(false);
            }

            return;
        }

        await UnlinkRisenAsync(ct).ConfigureAwait(false);
        await UnlinkFallenAsync(ct).ConfigureAwait(false);
        await UnlinkCopiesAsync(ct).ConfigureAwait(false);
        var me = _where.GetValueOrDefault(Self);
        double Far(EnemyInfo e) => me is null ? 0 : new Vec3(me.X, me.Y, me.Z).DistanceTo(new Vec3(e.X, e.Y, e.Z));

        // Quem falhou há mais tempo vai antes, e quem nunca falhou, antes de todos: o que este jogo não sabe criar não segura a fila.
        // Um corpo leva cerca de um segundo para nascer, e nasce um por vez: entre os que nunca falharam, primeiro o mais perto.
        var missing = _enemyInfo.Values.Where(e => !_puppets.Contains(e.Key) && !JustFellHere(e) && (RegionRules.Sees(me, e.World) || DiedWaiting(e)))
            .OrderBy(e => _stillborn.GetValueOrDefault(e.Key)).ThenBy(Far).ToList();
        if (missing.Count == 0)
        {
            return;
        }

        var here = (await _game.NpcsAsync(ct).ConfigureAwait(false)).ToDictionary(n => n.Id, StringComparer.Ordinal);
        foreach (var e in missing)
        {
            if (CoopKeys.IsAlly(e.Key))
            {
                await LinkAllyAsync(e, here, ct).ConfigureAwait(false);
                continue;
            }

            var linked = here.TryGetValue(e.Id, out var local) && local.Alive && (!e.Dynamic || Same(local, e)) && await TryAsync($"ligar {e.Name}", async () =>
            {
                await DoAsync(new CoopRequest { PuppetBind = new CoopPuppetBind { Key = e.Key, EntityId = e.Id } }, ct).ConfigureAwait(false);
                _puppets.Add(e.Key);
                Map(e.Key, e.Id);
            }).ConfigureAwait(false);

            if (!linked && IsUnloaded(e, here))
            {
                // De longe ele não ganha cópia, mas o jogo que faz nascer pelo mapa é avisado: é ele quem sabe se a área já está pronta.
                await CallAsync(e, ct).ConfigureAwait(false);
                continue;
            }

            if (!linked && !here.ContainsKey(e.Id))
            {
                await CallAsync(e, ct).ConfigureAwait(false);
            }

            // O que devia existir aqui ganha alguns segundos para o jogo carregar. O morto no mundo do host não ganha corpo novo.
            if (!linked && !e.Dead && (e.Dynamic || (here.TryGetValue(e.Id, out var body) && !body.Alive) || (_bindTries[e.Key] = _bindTries.GetValueOrDefault(e.Key) + 1) > 8))
            {
                if (local is { Alive: true })
                {
                    _ownHere.Add(e.Key);
                }

                Spawn(
                    $"criar {e.Name}", new CoopPuppetSpawn { Key = e.Key, Name = e.Name, Base = e.Base, Position = new Vec3(e.X, e.Y, e.Z) },
                    c => LinkedAsync(e.Key, c));
            }

            if (linked)
            {
                await LinkedAsync(e.Key, ct).ConfigureAwait(false);
            }
        }
    }

    // Há jogo que só cria os inimigos quando a área carrega: longe, o que falta aqui ainda vai nascer.
    private bool IsUnloaded(EnemyInfo e, Dictionary<string, EntityState> here) =>
        _game.About.Support.WholeMap && !e.Dynamic && !here.ContainsKey(e.Id)
        && _where.GetValueOrDefault(Self) is { } me && new Vec3(me.X, me.Y, me.Z).DistanceTo(new Vec3(e.X, e.Y, e.Z)) > CopyM;

    // A cópia nasceu antes de o jogo daqui carregar o original. Com os dois, cada pessoa lutaria com os seus: fica o original, se puder ser ligado.
    private async Task UnlinkCopiesAsync(CancellationToken ct)
    {
        var copies = _enemyInfo.Values.Where(e => !e.Dynamic && !CoopKeys.IsAlly(e.Key) && _puppets.Contains(e.Key) && !_ownHere.Contains(e.Key)
            && _entities.TryGetValue(e.Key, out var id) && id != e.Id).ToList();
        if (copies.Count == 0 || !Due("cópias", 0.5))
        {
            return;
        }

        var alive = (await _game.NpcsAsync(ct).ConfigureAwait(false)).Where(n => n.Alive).Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var e in copies.Where(e => alive.Contains(e.Id)))
        {
            await UnlinkEnemyAsync(e.Key, ct).ConfigureAwait(false);
        }
    }

    // Quem descansa aqui traz os inimigos de volta só neste jogo. O que segue morto no do host é ligado de novo, e cai.
    private async Task UnlinkRisenAsync(CancellationToken ct)
    {
        await KillAgainAsync(ct).ConfigureAwait(false);
        // Com alguém esperando, o descanso traz todos de volta e o mundo do host recomeça: logo os inimigos dele também vivem.
        if (_dead.Count > 0)
        {
            _risen.Clear();
            _worldsMeet = Now + WorldsMeetTime;
        }

        if (Now < _worldsMeet || !Due("renascidos", 2))
        {
            return;
        }

        var dead = _enemyInfo.Values.Where(e => e.Dead && _puppets.Contains(e.Key)).ToList();
        if (dead.Count == 0)
        {
            _risen.Clear();
            return;
        }

        var alive = (await _game.NpcsAsync(ct).ConfigureAwait(false)).Where(n => n.Alive).Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        var up = dead.Where(e => _entities.TryGetValue(e.Key, out var id) && alive.Contains(id)).Select(e => e.Key).ToHashSet();
        // Visto duas vezes: um que acabou de morrer lá ainda pode estar caindo aqui.
        foreach (var key in up.Where(_risen.Contains).ToList())
        {
            up.Remove(key);
            await UnlinkEnemyAsync(key, ct).ConfigureAwait(false);
        }

        _risen = up;
    }

    // Morto no host e nunca visto morto aqui: a ordem se perdeu, e vai de novo. Quem já caiu aqui e está de pé voltou num descanso: não é com ela.
    private async Task KillAgainAsync(CancellationToken ct)
    {
        _fellToo.RemoveWhere(k => !_enemyInfo.TryGetValue(k, out var e) || !e.Dead);
        var dead = _enemyInfo.Values.Where(e => e.Dead && !CoopKeys.IsAlly(e.Key) && _puppets.Contains(e.Key) && !_fellToo.Contains(e.Key)).ToList();
        if (dead.Count == 0 || !Due("mortes", 1))
        {
            return;
        }

        var alive = (await _game.NpcsAsync(ct).ConfigureAwait(false)).ToDictionary(n => n.Id, n => n.Alive, StringComparer.Ordinal);
        foreach (var e in dead.Where(e => _entities.TryGetValue(e.Key, out var id) && alive.ContainsKey(id)))
        {
            if (alive[_entities[e.Key]])
            {
                await LifeAsync(e, ct).ConfigureAwait(false);
            }
            else
            {
                _fellToo.Add(e.Key);
            }
        }
    }

    // O contrário: caiu aqui e segue de pé no do host, porque a morte se perdeu numa queda da ligação. O corpo daqui não se levanta: sem a
    // ligação com ele, o do host ganha um corpo novo.
    private async Task UnlinkFallenAsync(CancellationToken ct)
    {
        if (Now < _worldsMeet || !Due("caídos", 2))
        {
            return;
        }

        var up = _enemyInfo.Values.Where(e => !e.Dead && !CoopKeys.IsAlly(e.Key) && _puppets.Contains(e.Key)).ToList();
        var fallen = up.Count == 0 ? [] : (await _game.NpcsAsync(ct).ConfigureAwait(false)).Where(n => !n.Alive).Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        var apart = up.Where(e => _entities.TryGetValue(e.Key, out var id) && fallen.Contains(id)).Select(e => e.Key).ToHashSet();
        foreach (var key in _fallenHere.Keys.Where(k => !apart.Contains(k)).ToList())
        {
            _fallenHere.Remove(key);
        }

        // O golpe que o matou pode ainda estar a caminho do host.
        foreach (var key in apart.Where(k => !_fallenHere.TryAdd(k, Now) && Now - _fallenHere[k] >= FellPatience).ToList())
        {
            _fallenHere.Remove(key);
            await UnlinkEnemyAsync(key, ct).ConfigureAwait(false);
        }
    }

    private async Task LinkedAsync(uint key, CancellationToken ct)
    {
        _bindTries.Remove(key);
        await TryAsync("dano do host", () => DoAsync(new CoopRequest { Guard = new CoopGuard { EntityId = _entities[key], Enabled = true } }, ct)).ConfigureAwait(false);
        if (_enemyInfo.TryGetValue(key, out var e))
        {
            await LifeAsync(e, ct).ConfigureAwait(false);
        }

        if (_allyStates.TryGetValue(key, out var state))
        {
            await TellAllyAsync(state, ct).ConfigureAwait(false);
        }
    }

    // Há jogo que chama de criado na partida até quem vem do mapa, com o mesmo id em todo computador. Id igual, registro igual e
    // por perto = a mesma pessoa.
    private static bool Same(EntityState local, EnemyInfo e) =>
        Text(local.Extra, "record") is { Length: > 0 } record && record == e.Base && local.Position.DistanceTo(new Vec3(e.X, e.Y, e.Z)) < TwinM;

    // Saíram do mundo do host.
    private async Task LeftAsync(IReadOnlyList<uint> keys, CancellationToken ct)
    {
        foreach (var key in keys)
        {
            _allyStates.Remove(key);
            _called.Remove(key);
            _enemyInfo.Remove(key);
            await UnlinkEnemyAsync(key, ct).ConfigureAwait(false);
        }
    }

    private async Task UnlinkEnemyAsync(uint key, CancellationToken ct)
    {
        _bindTries.Remove(key);
        _ownHere.Remove(key);
        Forgo(key);
        if (_entities.TryGetValue(key, out var entity) && _puppets.Contains(key))
        {
            await TryAsync("dano local", () => DoAsync(new CoopRequest { Guard = new CoopGuard { EntityId = entity, Enabled = false } }, ct)).ConfigureAwait(false);
            await RemovePuppetAsync(key, ct).ConfigureAwait(false);
        }
    }

    // ------------------------------------------------------------ ir até o host

    private async Task AskVisitAsync(CancellationToken ct)
    {
        var refusal = IsHost ? "Você é o host." : VisitRules.Refusal(_where.GetValueOrDefault(CoopKeys.Host), _where.GetValueOrDefault(Self));
        if (refusal is not null)
        {
            await SayAsync(refusal, ct).ConfigureAwait(false);
            Refresh();
            return;
        }

        await ToHostAsync(new VisitNote(), ct).ConfigureAwait(false);
    }

    private async Task VisitAnsweredAsync(VisitAnswerNote n, CancellationToken ct)
    {
        // Confere de novo: entre o pedido e a resposta pode ter começado uma briga.
        await WhereAmIAsync(ct).ConfigureAwait(false);
        var refusal = n.Refused ?? VisitRules.Refusal(new WhereNote(n.Place, n.Place, 0, 0, 0, 0, false, false, true, 1), _where.GetValueOrDefault(Self));
        if (refusal is not null)
        {
            await SayAsync(refusal, ct).ConfigureAwait(false);
            return;
        }

        var companion = _companionId;
        await _game.TeleportAsync(null, new Vec3(n.X, n.Y, n.Z), n.Yaw, n.Place, ct).ConfigureAwait(false);
        if (companion is not null)
        {
            _ = Task.Run(() => BringCompanionAsync(companion, n), CancellationToken.None); // espera a área carregar, fora da fila
        }
    }

    private async Task BringCompanionAsync(string companion, VisitAnswerNote n)
    {
        for (var i = 0; i < 10 && !_stop.IsCancellationRequested; i++)
        {
            await Task.Delay(1500, CancellationToken.None).ConfigureAwait(false);
            if (await TryAsync("levar a companheira", () => _game.TeleportAsync(companion, new Vec3(n.X, n.Y, n.Z), n.Yaw, n.Place, _stop.Token)).ConfigureAwait(false))
            {
                return;
            }
        }
    }
}
