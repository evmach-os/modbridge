using System.Text.Json;
using System.Text.RegularExpressions;

namespace ModBridge.Installers;

/// <summary>Um arquivo de dados que o ModBridge não aceita. A mensagem é para a pessoa.</summary>
internal sealed class RefusedException(string reason) : Exception(reason);

/// <summary>Um objeto ou uma lista do manifesto, com o caminho dele para a mensagem de erro.</summary>
internal readonly partial struct Field(JsonElement json, string at)
{
    private readonly JsonElement _json = json;
    private readonly string _at = at;

    public RefusedException Wrong(string name, string why) => new($"O campo `{Name(name)}` {why}.");

    private string Name(string name) => _at.Length == 0 ? name : name.StartsWith('[') ? _at + name : $"{_at}.{name}";

    private bool Find(string name, out JsonElement value)
    {
        value = default;
        var found = _json.ValueKind switch
        {
            JsonValueKind.Object => _json.TryGetProperty(name, out value),
            JsonValueKind.Array => (value = _json[int.Parse(name.AsSpan(1, name.Length - 2), System.Globalization.CultureInfo.InvariantCulture)]).ValueKind != JsonValueKind.Undefined,
            _ => false,
        };
        return found && value.ValueKind != JsonValueKind.Null;
    }

    /// <summary>O pedaço, como veio.</summary>
    public string Json => _json.GetRawText();

    public bool Has(string name) => Find(name, out _);

    public bool IsText(string name) => Find(name, out var v) && v.ValueKind == JsonValueKind.String;

    /// <summary>Um objeto dentro deste. Sem ele, os campos obrigatórios dele é que faltam.</summary>
    public Field Child(string name)
    {
        if (Find(name, out var value) && value.ValueKind != JsonValueKind.Object)
        {
            throw Wrong(name, "precisa ser um objeto");
        }

        return new Field(value, Name(name));
    }

    public string Text(string name, int max, Regex? shape = null, string? missing = null)
    {
        if (!Find(name, out var value))
        {
            return missing ?? throw Wrong(name, "falta");
        }

        if (value.ValueKind != JsonValueKind.String || value.GetString() is not { } text)
        {
            throw Wrong(name, "precisa ser um texto");
        }

        return text.Length > max ? throw Wrong(name, $"passa de {max} letras")
            : string.IsNullOrWhiteSpace(text) || text.Any(char.IsControl) || shape?.IsMatch(text) == false ? throw Wrong(name, "tem um valor que não vale aqui")
            : text;
    }

    /// <summary>Um texto de várias linhas, que pode faltar.</summary>
    public string Lines(string name, int max)
    {
        if (!Find(name, out var value))
        {
            return string.Empty;
        }

        var text = value.ValueKind == JsonValueKind.String ? value.GetString()! : throw Wrong(name, "precisa ser um texto");
        return text.Length > max ? text[..max] : text;
    }

    public string? Optional(string name, int max) => Has(name) ? Text(name, max) : null;

    public bool Flag(string name) => Find(name, out var value) && value.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => throw Wrong(name, "precisa ser true ou false"),
    };

    public int Number(string name, int min, int max, int? missing = null) =>
        !Find(name, out var value) ? missing ?? throw Wrong(name, "falta")
        : value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var n) || n < min || n > max ? throw Wrong(name, "precisa ser um número que valha aqui")
        : n;

    public List<T> List<T>(string name, int max, Func<Field, string, T> read)
    {
        if (!Find(name, out var value))
        {
            throw Wrong(name, "falta");
        }

        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() is 0 || value.GetArrayLength() > max)
        {
            throw Wrong(name, $"precisa ser uma lista de 1 a {max} itens");
        }

        var list = new Field(value, Name(name));
        return [.. Enumerable.Range(0, value.GetArrayLength()).Select(i => read(list, $"[{i}]"))];
    }

    /// <summary>Um nome de arquivo, sem pasta, com uma das extensões.</summary>
    public string FileName(string name, params string[] extensions)
    {
        var file = Path(name, oneName: true);
        return extensions.Any(e => file.Length > e.Length && file.EndsWith(e, StringComparison.OrdinalIgnoreCase)) ? file
            : throw Wrong(name, $"precisa terminar em {string.Join(" ou ", extensions)}");
    }

    /// <summary>Um caminho dentro da pasta do jogo. Com vários nomes, pode ser vazio: a própria pasta.</summary>
    public string Path(string name, bool oneName)
    {
        if (!oneName && Find(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is "")
        {
            return string.Empty;
        }

        var path = Text(name, 200, missing: oneName ? null : string.Empty);
        if (path.Length == 0)
        {
            return path;
        }

        var parts = path.Split('/', '\\');
        if ((oneName && parts.Length != 1) || parts.Any(p => !PartShape().IsMatch(p) || p.EndsWith('.') || p.EndsWith(' ') || p.StartsWith(' ') || ReservedShape().IsMatch(p)))
        {
            throw Wrong(name, oneName ? "precisa ser só um nome, sem pasta" : "aponta para fora da pasta do jogo");
        }

        return System.IO.Path.Combine(parts);
    }

    /// <summary>Um caminho dentro da pasta do jogo, com <c>*</c> valendo por parte de um nome.</summary>
    public string Pattern(string name)
    {
        var path = Text(name, 200);
        var parts = path.Split('/', '\\');
        return parts.Any(p => !PartShape().IsMatch(p.Replace('*', 'x')) || p.EndsWith('.') || p.EndsWith(' ') || p.StartsWith(' '))
            ? throw Wrong(name, "aponta para fora da pasta do jogo")
            : System.IO.Path.Combine(parts);
    }

    /// <summary>Uma pasta ou um arquivo: sem unidade, curinga, aspas nem os nomes "." e "..".</summary>
    [GeneratedRegex("""\A(?!\.+\z)[^\x00-\x1f<>:"/\\|?*]+\z""")]
    private static partial Regex PartShape();

    [GeneratedRegex(@"\A(con|prn|aux|nul|conin\$|conout\$|com[0-9¹²³]|lpt[0-9¹²³])\s*(\..*)?\z", RegexOptions.IgnoreCase)]
    internal static partial Regex ReservedShape();
}
