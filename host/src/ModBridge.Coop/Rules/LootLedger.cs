using System.Text.Json;

namespace ModBridge.Coop.Rules;

/// <summary>Itens entregues a um jogador, esperando a confirmação dele.</summary>
public sealed record LootGrant(string Id, string Player, LootRef Object, IReadOnlyList<LootItem> Items);

/// <summary>
/// O livro do loot, no host. Por corpo e por baú guarda o conteúdo sorteado e o que cada jogador já retirou: cada um recebe a
/// sua cópia, uma vez só. Vale depois de reabrir, sair, voltar, reconectar e fechar a sala (fica no disco, por save do host).
/// Quem é quem: o código do computador, nunca o número na sala, que muda.
/// </summary>
public sealed class LootLedger
{
    /// <summary>Depois disto em tempo de jogo, o jogo já repôs o conteúdo: conta como um baú novo.</summary>
    public const double KeepGameDays = 30;

    private const int MaxObjects = 5_000;

    private sealed record Entry(string Name, List<LootItem> Items, double Day, bool Dynamic, Dictionary<string, List<LootItem>> Left);

    private sealed record Saved(string Name, List<LootItem> Items, double Day, Dictionary<string, List<LootItem>> Left);

    private sealed record File(Dictionary<string, Saved> Objects, List<LootGrant> Grants);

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
    /// <param name="splitMoney">Dividir o dinheiro.</param>
    /// <param name="dynamic">O id não vale na próxima partida: não vai para o disco.</param>
    /// <param name="day">O dia de jogo agora.</param>
    public void Record(string id, string name, IEnumerable<LootItem> content, string host, int players, bool splitMoney, bool dynamic, double day)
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
        var shared = all.Where(i => !i.Quest)
            .Select(i => splitMoney && i.Money ? i with { Count = (int)Math.Ceiling(i.Count / (double)Math.Max(1, players)) } : i).ToList();
        _objects[id] = new Entry(name, shared, day, dynamic, new(StringComparer.Ordinal) { [host] = [.. shared, .. all.Where(i => i.Quest)] });
    }

    /// <summary>O que falta da cópia deste jogador. Na primeira vez, entra o que é de missão no save dele.</summary>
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

        return left;
    }

    /// <summary>O nome do objeto.</summary>
    public string NameOf(string id) => _objects.TryGetValue(id, out var e) ? e.Name : "";

    /// <summary>
    /// Tira da cópia do jogador e entrega. Nulo = não há nada disso para ele. <paramref name="wanted"/> nulo = tudo.
    /// </summary>
    public LootGrant? Take(string id, string player, LootRef reference, IEnumerable<LootItem>? wanted = null)
    {
        if (!_objects.TryGetValue(id, out var e) || !e.Left.TryGetValue(player, out var left))
        {
            return null;
        }

        List<LootItem> given = [];
        foreach (var want in wanted?.ToList() ?? left.ToList())
        {
            var at = left.FindIndex(i => i.Id == want.Id && i.Quest == want.Quest);
            if (at < 0 || want.Count <= 0)
            {
                continue;
            }

            var have = left[at];
            var count = Math.Min(want.Count, have.Count);
            given.Add(have with { Count = count });
            if (count == have.Count)
            {
                left.RemoveAt(at);
            }
            else
            {
                left[at] = have with { Count = have.Count - count };
            }
        }

        return given.Count == 0 ? null : Give(player, reference, given);
    }

    /// <summary>Entrega itens que não são cópia (o item largado no chão).</summary>
    public LootGrant Give(string player, LootRef reference, IReadOnlyList<LootItem> items)
    {
        var grant = new LootGrant(Guid.NewGuid().ToString("N"), player, reference, items);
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
        _objects.Where(o => !o.Value.Dynamic).ToDictionary(o => o.Key, o => new Saved(o.Value.Name, o.Value.Items, o.Value.Day, o.Value.Left)),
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
                    ledger._objects[id] = new Entry(o.Name, o.Items, o.Day, false, o.Left);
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
