using System.Text.Json;

namespace ModBridge.Coop.Rules;

/// <summary>
/// Itens entregues a um jogador, esperando a confirmação dele. <paramref name="Single"/> = os que eram um só para todos.
/// </summary>
public sealed record LootGrant(string Id, string Player, LootRef Object, IReadOnlyList<LootItem> Items, IReadOnlyList<LootItem>? Single = null);

/// <summary>
/// O livro do loot, no host. Por corpo e por baú guarda o conteúdo e o que cada jogador já retirou, pela regra que valia na
/// primeira abertura (<see cref="LootShare"/> e <see cref="MoneyShare"/>): nada sai duas vezes para o mesmo jogador. Vale depois de reabrir, sair, voltar, reconectar e fechar a sala (fica no disco, por save do host).
/// Quem é quem: o código do computador, nunca o número na sala, que muda.
/// </summary>
/// <param name="random">O sorteio (nulo = o do sistema).</param>
public sealed class LootLedger(Random? random = null)
{
    /// <summary>Depois disto em tempo de jogo, o jogo já repôs o conteúdo: conta como um baú novo.</summary>
    public const double KeepGameDays = 30;

    private const int MaxObjects = 5_000;

    // Items = a cópia de cada um; Left = o que falta da cópia de quem já abriu. Pool = de quem pegar primeiro; Lots = ainda por
    // sortear; Won = sorteado e ainda não retirado.
    private sealed record Entry(
        string Name, List<LootItem> Items, double Day, bool Dynamic, Dictionary<string, List<LootItem>> Left,
        List<LootItem> Pool, List<LootItem> Lots, Dictionary<string, List<LootItem>> Won);

    // Os três últimos faltam nos livros antigos.
    private sealed record Saved(
        string Name, List<LootItem> Items, double Day, Dictionary<string, List<LootItem>> Left,
        List<LootItem>? Pool = null, List<LootItem>? Lots = null, Dictionary<string, List<LootItem>>? Won = null);

    private sealed record File(Dictionary<string, Saved> Objects, List<LootGrant> Grants);

    private readonly Random _random = random ?? Random.Shared;
    private readonly Dictionary<string, Entry> _objects = new(StringComparer.Ordinal);
    private readonly Dictionary<string, LootGrant> _grants = new(StringComparer.Ordinal);

    /// <summary>Já se sabe o conteúdo deste objeto?</summary>
    /// <param name="id">O id no jogo do host.</param>
    /// <param name="day">O dia de jogo agora.</param>
    public bool Knows(string id, double day) => _objects.TryGetValue(id, out var e) && Math.Abs(day - e.Day) < KeepGameDays;

    /// <summary>
    /// Anota o conteúdo, na primeira vez que alguém abre (ou na morte do inimigo). Itens de missão do host não entram na cópia
    /// dos outros: cada um só recebe os do próprio save.
    /// </summary>
    /// <param name="id">O id no jogo do host.</param>
    /// <param name="name">Para mostrar.</param>
    /// <param name="content">O que o jogo do host sorteou.</param>
    /// <param name="host">O código do host.</param>
    /// <param name="players">Quantos jogam agora (para dividir o dinheiro).</param>
    /// <param name="rules">As regras de agora: ficam valendo para este objeto.</param>
    /// <param name="dynamic">O id não vale na próxima partida: não vai para o disco.</param>
    /// <param name="day">O dia de jogo agora.</param>
    public void Record(string id, string name, IEnumerable<LootItem> content, string host, int players, CoopOptions rules, bool dynamic, double day)
    {
        if (Knows(id, day))
        {
            return;
        }

        if (_objects.Count >= MaxObjects)
        {
            _objects.Remove(_objects.MinBy(o => o.Value.Day).Key);
        }

        var all = content.Where(i => i.Count > 0 && i.Id.Length > 0).ToList();
        List<LootItem> copy = [], pool = [], lots = [];
        foreach (var item in all.Where(i => !i.Quest))
        {
            switch (item.Money, rules.Money, rules.Loot)
            {
                case (true, MoneyShare.Split, _):
                    copy.Add(item with { Count = (int)Math.Ceiling(item.Count / (double)Math.Max(1, players)) });
                    break;
                case (true, MoneyShare.First, _) or (false, _, LootShare.First):
                    Merge(pool, item);
                    break;
                case (false, _, LootShare.Raffle):
                    Merge(lots, item);
                    break;
                default:
                    copy.Add(item);
                    break;
            }
        }

        _objects[id] = new Entry(
            name, copy, day, dynamic, new(StringComparer.Ordinal) { [host] = [.. copy, .. all.Where(i => i.Quest)] }, pool, lots, new(StringComparer.Ordinal));
    }

    private static void Merge(List<LootItem> into, LootItem item)
    {
        var at = into.FindIndex(i => i.Id == item.Id);
        if (at < 0)
        {
            into.Add(item);
        }
        else
        {
            into[at] = item with { Count = (int)Math.Min(int.MaxValue, (long)into[at].Count + item.Count) };
        }
    }

    /// <summary>
    /// Sorteia o que ainda não tem dono e o que era de quem saiu da sala. Devolve só o que mudou de mão agora.
    /// </summary>
    /// <param name="id">O id no jogo do host.</param>
    /// <param name="among">Os códigos de quem participou. Se nenhum deles está na sala, concorrem todos os que estão.</param>
    /// <param name="here">Os códigos de quem está na sala.</param>
    public IReadOnlyList<(string Player, LootItem Item)> Draw(string id, IReadOnlyCollection<string> among, IReadOnlyCollection<string> here)
    {
        if (!_objects.TryGetValue(id, out var e))
        {
            return [];
        }

        var players = among.Intersect(here, StringComparer.Ordinal).ToList();
        players = players.Count > 0 ? players : [.. here];
        if (players.Count == 0)
        {
            return [];
        }

        foreach (var gone in e.Won.Keys.Where(p => !here.Contains(p)).ToList())
        {
            e.Won.Remove(gone, out var items);
            e.Lots.AddRange(items!);
        }

        var drawn = e.Lots.Select(item => (players[_random.Next(players.Count)], item)).ToList();
        e.Lots.Clear();
        foreach (var (player, item) in drawn)
        {
            if (!e.Won.TryGetValue(player, out var won))
            {
                e.Won[player] = won = [];
            }

            Merge(won, item);
        }

        return drawn;
    }

    /// <summary>O que este jogador pode pegar aqui. Na primeira vez, entra o que é de missão no save dele.</summary>
    public IReadOnlyList<LootItem> Left(string id, string player, IEnumerable<LootItem>? quest = null)
    {
        if (!_objects.TryGetValue(id, out var e))
        {
            return [];
        }

        if (!e.Left.TryGetValue(player, out var left))
        {
            e.Left[player] = left = [.. e.Items, .. (quest ?? []).Where(i => i.Quest && i.Count > 0).Take(16)];
        }

        return [.. left, .. e.Won.GetValueOrDefault(player) ?? [], .. e.Pool];
    }

    /// <summary>O nome do objeto.</summary>
    public string NameOf(string id) => _objects.TryGetValue(id, out var e) ? e.Name : "";

    /// <summary>
    /// Tira do que é do jogador e entrega. Nulo = não há nada disso para ele. <paramref name="wanted"/> nulo = tudo.
    /// </summary>
    public LootGrant? Take(string id, string player, LootRef reference, IEnumerable<LootItem>? wanted = null)
    {
        if (!_objects.TryGetValue(id, out var e) || !e.Left.TryGetValue(player, out var left))
        {
            return null;
        }

        var asked = wanted?.ToList();
        var single = new[] { e.Won.GetValueOrDefault(player) ?? [], e.Pool }.SelectMany(from => TakeFrom(from, asked)).ToList();
        List<LootItem> given = [.. TakeFrom(left, asked), .. single];
        return given.Count == 0 ? null : Give(player, reference, given, single);
    }

    private static List<LootItem> TakeFrom(List<LootItem> have, List<LootItem>? wanted)
    {
        List<LootItem> given = [];
        foreach (var want in wanted ?? [.. have])
        {
            var at = have.FindIndex(i => i.Id == want.Id && i.Quest == want.Quest);
            if (at < 0 || want.Count <= 0)
            {
                continue;
            }

            var item = have[at];
            var count = Math.Min(want.Count, item.Count);
            given.Add(item with { Count = count });
            if (count == item.Count)
            {
                have.RemoveAt(at);
            }
            else
            {
                have[at] = item with { Count = item.Count - count };
            }
        }

        return given;
    }

    /// <summary>Entrega itens que não são cópia (o item largado no chão).</summary>
    public LootGrant Give(string player, LootRef reference, IReadOnlyList<LootItem> items, IReadOnlyList<LootItem>? single = null)
    {
        var grant = new LootGrant(Guid.NewGuid().ToString("N"), player, reference, items, single);
        _grants[grant.Id] = grant;
        return grant;
    }

    /// <summary>O jogador recebeu.</summary>
    public void Confirm(string player, string grant)
    {
        if (_grants.TryGetValue(grant, out var g) && g.Player == player)
        {
            _grants.Remove(grant);
        }
    }

    /// <summary>Entregas sem confirmação: vão de novo quando ele volta.</summary>
    public IReadOnlyList<LootGrant> Pending(string player) => _grants.Values.Where(g => g.Player == player).ToList();

    /// <summary>Escreve o que vale para a próxima partida.</summary>
    public string Save() => JsonSerializer.Serialize(new File(
        _objects.Where(o => !o.Value.Dynamic).ToDictionary(o => o.Key, o => new Saved(
            o.Value.Name, o.Value.Items, o.Value.Day, o.Value.Left, o.Value.Pool, o.Value.Lots, o.Value.Won)),
        [.. _grants.Values]));

    /// <summary>Lê o que <see cref="Save"/> escreveu; estragado = livro novo.</summary>
    public static LootLedger Load(string? json)
    {
        var ledger = new LootLedger();
        try
        {
            if (!string.IsNullOrWhiteSpace(json) && JsonSerializer.Deserialize<File>(json) is { Objects: not null, Grants: not null } file)
            {
                foreach (var (id, o) in file.Objects)
                {
                    ledger._objects[id] = new Entry(
                        o.Name, o.Items, o.Day, false, o.Left, o.Pool ?? [], o.Lots ?? [], o.Won ?? new(StringComparer.Ordinal));
                }

                foreach (var grant in file.Grants)
                {
                    ledger._grants[grant.Id] = grant;
                }
            }
        }
        catch (JsonException)
        {
            return new LootLedger();
        }

        return ledger;
    }
}
