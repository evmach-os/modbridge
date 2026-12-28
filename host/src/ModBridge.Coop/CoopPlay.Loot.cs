using ModBridge.Coop.Rules;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Coop;

// Loot: uma cópia para cada jogador, uma retirada só. Item largado: um só, de quem pegar primeiro.
public sealed partial class CoopPlay
{
    /// <summary>De quão longe alguém abre algo (o último aviso de posição pode ter 1 s).</summary>
    private const double ReachM = 12;
    private const int MaxDrops = 64;

    private readonly LootLedger _ledger;
    private readonly HashSet<string> _locked = new(StringComparer.Ordinal);
    private readonly HashSet<string> _own = new(StringComparer.Ordinal);      // o host disse: este é de cada um
    private readonly HashSet<string> _emptied = new(StringComparer.Ordinal);  // o sorteio daqui já foi trocado pela cópia do host
    private readonly HashSet<string> _granted = new(StringComparer.Ordinal);
    private readonly Dictionary<LootRef, OfferNote> _offers = [];
    private readonly Dictionary<uint, DroppedNote> _dropped = [];
    private Dictionary<string, WorldObject> _objects = [];
    private uint _lastDrop;
    private bool _ledgerDirty;

    /// <summary>
    /// Este baú (ou corpo) entra na divisão? Só com a certeza de que não é de guardar coisas nem tem dono: na dúvida, cada um
    /// usa o do próprio save, que nunca duplica nada.
    /// </summary>
    internal static bool Shared(WorldObject o) =>
        o.Kind == ObjectKinds.Corpse
            ? Flag(o.Extra, "owned") != true
            : o.Kind == ObjectKinds.Container && Flag(o.Extra, "storage") == false && Flag(o.Extra, "owned") == false;

    // Um baú de missão é só do host: nele não se mexe, e nos convidados fica travado.
    private static bool OfQuest(WorldObject o) => Flag(o.Extra, "quest") == true;

    private async Task LockLootAsync(CancellationToken ct)
    {
        if (!_near)
        {
            return;
        }

        var all = await _game.LootablesAsync(ct).ConfigureAwait(false);
        _objects = all.Where(o => o.Id.Length > 0).DistinctBy(o => o.Id).ToDictionary(o => o.Id, StringComparer.Ordinal);
        foreach (var o in _objects.Values.Where(o => Shared(o) && !(IsHost && OfQuest(o)) && !_own.Contains(o.Id) && !_locked.Contains(o.Id)).ToList())
        {
            await LockAsync(o.Id, true, ct).ConfigureAwait(false);
            _locked.Add(o.Id);
        }
    }

    private async Task UnlockLootAsync(CancellationToken ct)
    {
        foreach (var id in _locked.ToList())
        {
            await TryAsync("soltar o baú", () => LockAsync(id, false, ct)).ConfigureAwait(false);
        }

        _locked.Clear();
        _offers.Clear();
    }

    // ------------------------------------------------------------ este jogador

    /// <summary>O jogador ativou algo que a sala controla.</summary>
    private async Task ActivatedAsync(string entity, CancellationToken ct)
    {
        var key = _keys.GetValueOrDefault(entity);
        if (CoopKeys.IsPerson(key))
        {
            await ToHostAsync(new HelpNote(CoopKeys.PeerOf(key)), ct).ConfigureAwait(false);
            return;
        }

        if (_dropped.ContainsKey(key))
        {
            await ToHostAsync(new TakeNote(new LootRef(key, ""), null), ct).ConfigureAwait(false);
            return;
        }

        IReadOnlyList<LootItem> quest = [];
        if (!IsHost && _game.About.Support.GuestQuestItems && !(_enemyInfo.TryGetValue(key, out var enemy) && enemy.Id != entity))
        {
            // Só este save sabe quais itens de missão são dele.
            await TryAsync("itens de missão", async () => quest = [.. (await ReadAsync(entity, ct).ConfigureAwait(false)).Where(i => i.Quest)]).ConfigureAwait(false);
        }

        await ToHostAsync(new OpenNote(new LootRef(key, key == 0 ? entity : ""), quest, _me.TakeAll), ct).ConfigureAwait(false);
    }

    private string? EntityOf(LootRef r) => r.Key == 0 ? r.Id : _entities.GetValueOrDefault(r.Key);

    private async Task LootNoteAsync(CoopNote note, CancellationToken ct)
    {
        switch (note)
        {
            case OfferNote n:
                _offers[n.Object] = n;
                await SayAsync($"{(n.Name.Length > 0 ? n.Name : "Loot")}: escolha em \"Jogar com amigos\".", ct).ConfigureAwait(false);
                break;
            case OwnNote n when EntityOf(n.Object) is { } own:
                _own.Add(own);
                _locked.Remove(own);
                await LockAsync(own, false, ct).ConfigureAwait(false);
                await SayAsync("Este é só seu: abra de novo.", ct).ConfigureAwait(false);
                break;
            case GrantNote n:
                await GrantedAsync(n, ct).ConfigureAwait(false);
                break;
            case LootGoneNote n when n.By != Self && n.Items is not null:
                await GoneAsync(n, ct).ConfigureAwait(false);
                break;
            case DroppedNote n:
                _dropped[n.Key] = n;
                if (n.Owner == Self)
                {
                    Map(n.Key, n.Tag);
                    await LockAsync(n.Tag, true, ct).ConfigureAwait(false);
                }
                else
                {
                    await PuppetsAsync(ct).ConfigureAwait(false);
                }

                break;
            case DropsGoneNote n:
                foreach (var key in n.Keys)
                {
                    if (!_dropped.Remove(key, out var drop))
                    {
                        continue;
                    }

                    if (drop.Owner == Self)
                    {
                        Unmap(key);
                        await TryAsync("item no chão", () => n.Taken ? _game.DespawnAsync(drop.Tag, ct) : LockAsync(drop.Tag, false, ct)).ConfigureAwait(false);
                    }
                    else
                    {
                        await RemovePuppetAsync(key, ct).ConfigureAwait(false);
                    }
                }

                break;
        }
    }

    // Outro levou o que era um só: some do corpo daqui, para não sobrar uma segunda via quando a sala fechar.
    private async Task GoneAsync(LootGoneNote n, CancellationToken ct)
    {
        Shrink(n.Object, n.Items);
        if (_near && EntityOf(n.Object) is { Length: > 0 } body)
        {
            var remove = new CoopLootRemove { EntityId = body };
            remove.Items.AddRange(n.Items.Select(ItemOf));
            await TryAsync("tirar o que outro pegou", () => DoAsync(new CoopRequest { LootRemove = remove }, ct)).ConfigureAwait(false);
        }
    }

    private static CoopItem ItemOf(LootItem i) => new() { Id = i.Id, Name = i.Name, Count = i.Count, Quest = i.Quest, Money = i.Money };

    // Tira da oferta na tela o que já foi.
    private void Shrink(LootRef from, IReadOnlyList<LootItem> gone)
    {
        if (!_offers.TryGetValue(from, out var offer))
        {
            return;
        }

        var left = offer.Items.Select(i => i with { Count = i.Count - (gone.FirstOrDefault(g => g.Id == i.Id && g.Quest == i.Quest)?.Count ?? 0) }).Where(i => i.Count > 0).ToList();
        if (left.Count == 0)
        {
            _offers.Remove(from);
        }
        else
        {
            _offers[from] = offer with { Items = left };
        }
    }

    private async Task GrantedAsync(GrantNote n, CancellationToken ct)
    {
        if (n.Grant is not { Length: > 0 })
        {
            return;
        }

        if (_granted.Add(n.Grant))
        {
            // Um item largado não tem corpo nem baú: só entra na mochila.
            var body = _dropped.ContainsKey(n.Object.Key) || (n.Object.Key & 0x800000) != 0 ? null : EntityOf(n.Object);
            var take = new CoopLootTake { EntityId = body ?? "" };
            take.Items.AddRange(n.Items.Select(ItemOf));
            if (body is not null)
            {
                // No host, o corpo é o verdadeiro: sai o que ele levou. No convidado, o sorteio local dá lugar à cópia.
                take.Effect = IsHost ? CoopLootEffect.Remove : _emptied.Add(body) ? CoopLootEffect.Empty : CoopLootEffect.Remove;
            }

            try
            {
                await DoAsync(new CoopRequest { LootTake = take }, ct).ConfigureAwait(false);
            }
            catch (ModBridgeTimeoutException)
            {
                // O jogo pode ter dado os itens e só a resposta se perdeu: repetir duplicaria.
                Log?.Invoke("loot: o jogo não confirmou a entrega a tempo");
            }
            catch
            {
                _granted.Remove(n.Grant);
                _emptied.Remove(body ?? "");
                throw; // sem a confirmação, o host manda de novo
            }

            Line("", $"Você pegou {string.Join(", ", n.Items.Select(i => i.Count > 1 ? $"{i.Count} {i.Name}" : i.Name))}.");
        }

        Shrink(n.Object, n.Items);
        await ToHostAsync(new GotNote(n.Grant), ct).ConfigureAwait(false);
    }

    private async Task ItemDroppedAsync(GameEvent e, CancellationToken ct)
    {
        var item = new LootItem(Text(e.Data, "id"), Text(e.Data, "name"), (int)Math.Clamp(Number(e.Data, "count"), 0, 1_000_000), false, Flag(e.Data, "money") == true);
        if (e.TargetId.Length == 0 || item.Id.Length == 0 || item.Count == 0 || !_where.TryGetValue(Self, out var at))
        {
            return;
        }

        // Fora da região do host não há com quem disputar: o item é do jogo.
        if (!_near || _room.Peers.Count < 2)
        {
            await LockAsync(e.TargetId, false, ct).ConfigureAwait(false);
            return;
        }

        var x = e.Data.TryGetValue("position", out var p) ? p.AsVec3() : null;
        await ToHostAsync(new DropNote(e.TargetId, item, at.World, x?.X ?? at.X, x?.Y ?? at.Y, x?.Z ?? at.Z), ct).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<LootItem>> ReadAsync(string entity, CancellationToken ct)
    {
        var reply = await DoAsync(new CoopRequest { LootRead = new CoopLootRead { EntityId = entity } }, ct).ConfigureAwait(false);
        return reply.Data.TryGetValue("items", out var list) && list.KindCase == Value.KindOneofCase.ListValue
            ? [.. list.ListValue.Values.Where(v => v.KindCase == Value.KindOneofCase.MapValue).Select(v => v.MapValue.Fields)
                .Select(f => new LootItem(Text(f, "id"), Text(f, "name"), (int)Math.Clamp(Number(f, "count"), 0, 1_000_000), Flag(f, "quest") == true, Flag(f, "money") == true))
                .Where(i => i.Id.Length > 0 && i.Count > 0).Take(200)]
            : [];
    }

    // ------------------------------------------------------------ o host decide

    /// <summary>Guarda o conteúdo antes que alguém mexa.</summary>
    private async Task RecordAsync(string id, string name, bool dynamic, CancellationToken ct)
    {
        if (_ledger.Knows(id, _day))
        {
            return;
        }

        var items = await ReadAsync(id, ct).ConfigureAwait(false);
        _ledger.Record(id, name, items, _me.Token, Players.Count(), _options, dynamic, _day);
        _ledgerDirty = true;
        await LockAsync(id, true, ct).ConfigureAwait(false);
        _locked.Add(id);
    }

    // O objeto no jogo do host: (id, nome, onde, dinâmico). Nulo = não é dividido.
    private (string Id, string Name, Vec3? At, bool Dynamic)? Find(LootRef? r)
    {
        if (r is null)
        {
            return null;
        }

        if (r.Key != 0)
        {
            return _entities.TryGetValue(r.Key, out var id) && _enemies.TryGetValue(id, out var enemy) && enemy.Info.Dead
                ? (id, enemy.Info.Name, new Vec3(enemy.Info.X, enemy.Info.Y, enemy.Info.Z), enemy.Info.Dynamic)
                : null;
        }

        return r.Id is { Length: > 0 } && _objects.TryGetValue(r.Id, out var o) && Shared(o) && !OfQuest(o) ? (o.Id, o.Name, o.Position, Flag(o.Extra, "dynamic") != false) : null;
    }

    private bool Reaches(uint peer, Vec3? at) => at is not null && PlaceOf(CoopKeys.Player(peer)) is { } from && from.DistanceTo(at) <= ReachM && !_downs.IsDown(peer);

    private async Task OpenAsync(OpenNote n, CancellationToken ct)
    {
        // O convidado pode ver um baú antes da próxima leitura daqui: sem reler, ele sairia da divisão.
        if (n.Object is { Key: 0, Id: { Length: > 0 } asked } && !_objects.ContainsKey(asked))
        {
            await TryAsync("baús", () => LockLootAsync(ct)).ConfigureAwait(false);
        }

        if (n.From != Self && n.Object is { Key: 0, Id: { } id } && _objects.TryGetValue(id, out var quest) && OfQuest(quest))
        {
            await ToPeerAsync(n.From, new NoticeNote("Isto é de uma missão: fica com o host."), ct).ConfigureAwait(false);
            return;
        }

        if (Find(n.Object) is not { } o)
        {
            await ToPeerAsync(n.From, new OwnNote(n.Object), ct).ConfigureAwait(false);
            return;
        }

        if (!Reaches(n.From, o.At))
        {
            await ToPeerAsync(n.From, new NoticeNote("Longe demais do host para dividir este loot."), ct).ConfigureAwait(false);
            return;
        }

        await RecordAsync(o.Id, o.Name, o.Dynamic, ct).ConfigureAwait(false);
        await DrawAsync(o.Id, o.Name, n.Object, ct).ConfigureAwait(false);
        var player = TokenOf(n.From);
        var left = _ledger.Left(o.Id, player, n.From == Self || !_game.About.Support.GuestQuestItems ? null : n.Quest);
        if (left.Count == 0)
        {
            await ToPeerAsync(n.From, new NoticeNote("Nada para você aqui."), ct).ConfigureAwait(false);
        }
        else if (n.TakeAll)
        {
            await GiveAsync(n.From, _ledger.Take(o.Id, player, n.Object), ct).ConfigureAwait(false);
        }
        else
        {
            await ToPeerAsync(n.From, new OfferNote(n.Object, o.Name, [.. left]), ct).ConfigureAwait(false);
        }
    }

    private async Task TakeAsync(TakeNote n, CancellationToken ct)
    {
        if (n.Object is { Key: not 0 } && _dropped.TryGetValue(n.Object.Key, out var drop))
        {
            if (!Reaches(n.From, new Vec3(drop.X, drop.Y, drop.Z)))
            {
                return;
            }

            // O primeiro pedido que chega ao host leva; o item some para todos.
            await ToAllAsync(new DropsGoneNote([drop.Key], true), ct).ConfigureAwait(false);
            await GiveAsync(n.From, _ledger.Give(TokenOf(n.From), n.Object, [drop.Item]), ct).ConfigureAwait(false);
            return;
        }

        if (Find(n.Object) is { } o && Reaches(n.From, o.At))
        {
            var grant = _ledger.Take(o.Id, TokenOf(n.From), n.Object, n.Items);
            await GiveAsync(n.From, grant, ct).ConfigureAwait(false);
            if (grant is null)
            {
                await ToPeerAsync(n.From, new NoticeNote("Isto já foi pego."), ct).ConfigureAwait(false);
            }
        }
        else
        {
            await ToPeerAsync(n.From, new NoticeNote("Chegue perto do corpo ou baú para pegar."), ct).ConfigureAwait(false);
        }
    }

    private async Task GiveAsync(uint peer, LootGrant? grant, CancellationToken ct)
    {
        if (grant is not null)
        {
            _ledgerDirty = true;
            await ToPeerAsync(peer, new GrantNote(grant.Id, grant.Object, grant.Items), ct).ConfigureAwait(false);
            if (grant.Single is { Count: > 0 } single)
            {
                await ToAllAsync(new LootGoneNote(grant.Object, peer, single), ct).ConfigureAwait(false);
            }
        }
    }

    // O sorteio acontece quando alguém abre. O de quem não está mais na sala vai para outro.
    private async Task DrawAsync(string id, string name, LootRef from, CancellationToken ct)
    {
        var here = _room.Peers.Select(p => p.Id).ToDictionary(TokenOf);
        var took = _enemies.TryGetValue(id, out var enemy) && enemy.Fighters.Count > 0
            ? enemy.Fighters
            : here.Values.Where(WithHost).ToHashSet(); // um baú: quem está ali
        var drawn = _ledger.Draw(id, [.. here.Where(p => took.Contains(p.Value)).Select(p => p.Key)], here.Keys);
        if (drawn.Count > 0)
        {
            _ledgerDirty = true;
            var who = drawn.GroupBy(d => d.Player).Select(g => $"{NameOf(here[g.Key])}: {string.Join(", ", g.Select(d => d.Item.Count > 1 ? $"{d.Item.Count} {d.Item.Name}" : d.Item.Name))}");
            await ToAllAsync(new NoticeNote($"Sorteio{(name.Length > 0 ? $" em {name}" : "")}. {string.Join("; ", who)}."), ct).ConfigureAwait(false);
        }
    }

    private async Task GrantAgainAsync(uint peer, CancellationToken ct)
    {
        foreach (var g in _ledger.Pending(TokenOf(peer)))
        {
            await TryAsync("entregar o loot", () => ToPeerAsync(peer, new GrantNote(g.Id, g.Object, g.Items), ct)).ConfigureAwait(false);
        }
    }

    private async Task DropAsync(DropNote n, CancellationToken ct)
    {
        if (_dropped.Count >= MaxDrops || n.Item is not { Count: > 0, Id.Length: > 0 } || !Reaches(n.From, new Vec3(n.X, n.Y, n.Z)))
        {
            return;
        }

        await ToAllAsync(new DroppedNote(CoopKeys.Drop(_lastDrop++), n.From, n.Tag, n.Item with { Quest = false }, n.World, n.X, n.Y, n.Z), ct).ConfigureAwait(false);
    }

    private void SaveLedger()
    {
        if (!IsHost || _ledgerPath is null || !_ledgerDirty)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_ledgerPath)!);
            var temp = _ledgerPath + ".novo";
            File.WriteAllText(temp, _ledger.Save());
            File.Move(temp, _ledgerPath, overwrite: true);
            _ledgerDirty = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log?.Invoke($"livro do loot: {ex.Message}");
        }
    }
}
