using System.Globalization;
using System.Text;

namespace ModBridge.Esp;

/// <summary>Forma vanilla travada: plugin de origem, id local (24 bits) e tipo do registro.</summary>
public sealed record LockedForm(string Plugin, uint LocalId, string Type)
{
    public override string ToString() => $"{Plugin}|0x{LocalId:X6}|{Type}";

    public static LockedForm Parse(string text)
    {
        var parts = text.Split('|');
        if (parts.Length != 3 || !parts[1].StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"forma travada inválida: \"{text}\" (esperado \"Plugin.esm|0xLLLLLL|TIPO\")");
        }

        return new LockedForm(parts[0], uint.Parse(parts[1][2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture), parts[2]);
    }
}

/// <summary>
/// Trava das formas vanilla (<c>vanilla.lock.toml</c>): EditorID → forma. Gerada pelo <c>mb-esp resolve</c> a partir
/// dos masters instalados; o <c>build</c>/<c>verify</c> só usam a trava, então rodam sem o jogo (CI).
/// </summary>
public sealed class FormLock
{
    public SortedDictionary<string, LockedForm> Forms { get; } = new(StringComparer.Ordinal);

    public static FormLock Load(string path)
    {
        var fl = new FormLock();
        if (!File.Exists(path))
        {
            return fl;
        }

        var doc = Toml.Parse(File.ReadAllText(path));
        foreach (var (key, value) in doc.OptTable("forms") ?? [])
        {
            fl.Forms[key] = LockedForm.Parse(value as string ?? throw new InvalidDataException($"trava: '{key}' deveria ser texto"));
        }

        return fl;
    }

    public string Serialize()
    {
        var sb = new StringBuilder();
        sb.Append("# Formas vanilla usadas pelo ModBridge.esp (EditorID → \"Plugin|0xIDLOCAL|TIPO\").\n");
        sb.Append("# Gerado por `mb-esp resolve` a partir do Skyrim.esm/Update.esm instalados. Não edite à mão:\n");
        sb.Append("# o `mb-esp build`/`verify` usa só este arquivo (o CI não tem o jogo).\n\n");
        sb.Append("[forms]\n");
        foreach (var (key, form) in Forms)
        {
            sb.Append(key).Append(" = \"").Append(form).Append("\"\n");
        }

        return sb.ToString();
    }

    /// <summary>
    /// Resolve EditorIDs lendo os masters (na ordem; o último que define o EditorID vence). Pula células, mundo,
    /// diálogo e navmesh, que não têm o que o ModBridge referencia por EditorID.
    /// </summary>
    public static FormLock Resolve(IEnumerable<string> editorIds, IEnumerable<string> masterPaths)
    {
        var wanted = new HashSet<string>(editorIds, StringComparer.OrdinalIgnoreCase);
        var found = new Dictionary<string, (string Edid, LockedForm Form)>(StringComparer.OrdinalIgnoreCase);
        string[] skip = ["CELL", "WRLD", "DIAL", "NAVI", "LAND"];
        foreach (var path in masterPaths)
        {
            var name = System.IO.Path.GetFileName(path);
            var plugin = EspReader.Read(path, skipGroups: skip);
            var masters = plugin.Masters;
            foreach (var record in plugin.AllRecords())
            {
                var edid = record.EditorId;
                if (edid is null || !wanted.Contains(edid))
                {
                    continue;
                }

                var index = (int)(record.FormId >> 24);
                var origin = index < masters.Count ? masters[index] : name;
                found[edid] = (edid, new LockedForm(origin, record.FormId & 0xFF_FFFF, record.Type));
            }
        }

        var missing = wanted.Where(w => !found.ContainsKey(w)).Order(StringComparer.Ordinal).ToList();
        if (missing.Count > 0)
        {
            throw new InvalidDataException($"EditorIDs não encontrados nos masters: {string.Join(", ", missing)}");
        }

        var fl = new FormLock();
        foreach (var (edid, form) in found.Values)
        {
            fl.Forms[edid] = form;
        }

        return fl;
    }
}

/// <summary>
/// Resolve referências da descrição em form ids do arquivo gerado. Uma referência é: o EditorID de um registro da
/// própria descrição; um EditorID vanilla (procurado na trava); ou um literal <c>"Plugin.esm|0xLLLLLL"</c>.
/// No modo de coleta (<see cref="Collecting"/>), EditorIDs vanilla desconhecidos viram 0 e ficam anotados.
/// </summary>
public sealed class FormResolver(IReadOnlyList<string> masters, IReadOnlyDictionary<string, uint> own, FormLock locked)
{
    public bool Collecting { get; init; }

    public SortedSet<string> Referenced { get; } = new(StringComparer.Ordinal);

    public uint OwnIndex => (uint)masters.Count;

    public uint Resolve(string reference, string? expectedType = null)
    {
        if (reference.Contains('|'))
        {
            var parts = reference.Split('|');
            var local = uint.Parse(parts[1].Replace("0x", string.Empty, StringComparison.OrdinalIgnoreCase),
                NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return Combine(parts[0], local);
        }

        if (own.TryGetValue(reference, out var ownId))
        {
            return OwnIndex << 24 | ownId;
        }

        Referenced.Add(reference);
        if (locked.Forms.TryGetValue(reference, out var form))
        {
            if (expectedType is not null && form.Type != expectedType)
            {
                throw new InvalidDataException($"'{reference}' é {form.Type}, esperado {expectedType}");
            }

            return Combine(form.Plugin, form.LocalId);
        }

        if (Collecting)
        {
            return 0;
        }

        throw new InvalidDataException(
            $"EditorID '{reference}' não está na trava vanilla (rode `mb-esp resolve` com o jogo instalado)");
    }

    private uint Combine(string plugin, uint local)
    {
        var index = masters.ToList().FindIndex(m => string.Equals(m, plugin, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            throw new InvalidDataException($"'{plugin}' não está nos masters do plugin");
        }

        return (uint)index << 24 | local & 0xFF_FFFF;
    }
}
