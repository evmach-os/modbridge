using System.Collections;
using ModBridge.Protocol.V1;

namespace ModBridge.Sdk;

/// <summary>
/// Conjunto de capacidades de uma sessão (shim + bridge). Use <see cref="Has"/> para decidir o que fazer
/// e <see cref="Require"/> para falhar cedo com <see cref="CapabilityMissingException"/>.
/// </summary>
public sealed class CapabilitySet : IReadOnlyCollection<Capability>
{
    private readonly Dictionary<string, Capability> _byName;

    /// <summary>Cria o conjunto (nomes repetidos: vale a maior versão).</summary>
    public CapabilitySet(IEnumerable<Capability> capabilities)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        _byName = new Dictionary<string, Capability>(StringComparer.Ordinal);
        foreach (var cap in capabilities)
        {
            if (string.IsNullOrEmpty(cap.Name))
            {
                continue;
            }

            if (!_byName.TryGetValue(cap.Name, out var existing) || existing.Version < cap.Version)
            {
                _byName[cap.Name] = cap;
            }
        }
    }

    /// <summary>Conjunto vazio.</summary>
    public static CapabilitySet Empty { get; } = new([]);

    /// <summary>Nomes das capacidades, em ordem alfabética.</summary>
    public IReadOnlyList<string> Names => _byName.Keys.OrderBy(n => n, StringComparer.Ordinal).ToList();

    /// <inheritdoc />
    public int Count => _byName.Count;

    /// <summary>A sessão declarou <paramref name="name"/>?</summary>
    public bool Has(string name) => _byName.ContainsKey(name);

    /// <summary>A sessão declarou todas as capacidades?</summary>
    public bool HasAll(params string[] names) => names.All(Has);

    /// <summary>A sessão declarou pelo menos uma das capacidades?</summary>
    public bool HasAny(params string[] names) => names.Any(Has);

    /// <summary>Lança <see cref="CapabilityMissingException"/> se a capacidade não existir.</summary>
    public void Require(string name)
    {
        if (!Has(name))
        {
            throw new CapabilityMissingException(name);
        }
    }

    /// <summary>Lança <see cref="CapabilityMissingException"/> para a primeira capacidade ausente.</summary>
    public void RequireAll(params string[] names)
    {
        foreach (var name in names)
        {
            Require(name);
        }
    }

    /// <summary>Capacidade pelo nome, ou nulo.</summary>
    public Capability? Get(string name) => _byName.GetValueOrDefault(name);

    /// <summary>Versão declarada (0 se ausente).</summary>
    public uint VersionOf(string name) => _byName.TryGetValue(name, out var c) ? c.Version : 0;

    /// <summary>Parâmetro da capacidade (ex.: <c>player.look</c> → <c>convention</c>), ou nulo.</summary>
    public Value? GetParam(string capability, string param) =>
        _byName.TryGetValue(capability, out var c) && c.Params.TryGetValue(param, out var v) ? v : null;

    /// <summary>Mesmo conteúdo que <paramref name="other"/> (nomes, versões e parâmetros), em qualquer ordem?</summary>
    public bool ContentEquals(CapabilitySet? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return Count == other.Count
               && _byName.All(kv => other._byName.TryGetValue(kv.Key, out var o) && kv.Value.Equals(o));
    }

    /// <summary>
    /// Nomes adicionados e removidos em relação a <paramref name="previous"/> (cada lista em ordem alfabética).
    /// </summary>
    public (IReadOnlyList<string> Added, IReadOnlyList<string> Removed) DiffFrom(CapabilitySet previous)
    {
        ArgumentNullException.ThrowIfNull(previous);
        IReadOnlyList<string> added = Names.Where(n => !previous.Has(n)).ToList();
        IReadOnlyList<string> removed = previous.Names.Where(n => !Has(n)).ToList();
        return (added, removed);
    }

    /// <inheritdoc />
    public IEnumerator<Capability> GetEnumerator() =>
        _byName.Values.OrderBy(c => c.Name, StringComparer.Ordinal).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <inheritdoc />
    public override string ToString() => string.Join(", ", Names);
}
