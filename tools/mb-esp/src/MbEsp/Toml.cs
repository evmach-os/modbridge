using System.Globalization;
using System.Text;

namespace ModBridge.Esp;

/// <summary>
/// Leitor de um subconjunto de TOML, o bastante para a descrição do <c>.esp</c> e o arquivo de travas: comentários,
/// <c>chave = valor</c>, tabelas <c>[a.b]</c>, arrays de tabelas <c>[[a]]</c> (e <c>[[a.b]]</c> dentro do último
/// elemento), textos básicos e literais, inteiros (decimal/hex, <c>_</c>), floats, bools, arrays (multilinha, aninhados)
/// e tabelas inline. Sem datas e sem textos multilinha. Tabelas viram <see cref="TomlTable"/> (ordem preservada),
/// arrays viram <c>List&lt;object&gt;</c>, inteiros <c>long</c>, floats <c>double</c>.
/// </summary>
public static class Toml
{
    public static TomlTable Parse(string text)
    {
        var p = new Parser(text);
        return p.ParseDocument();
    }

    private sealed class Parser(string text)
    {
        private int _pos;
        private int _line = 1;

        public TomlTable ParseDocument()
        {
            var root = new TomlTable();
            var current = root;
            while (true)
            {
                SkipWhitespaceAndNewlines();
                if (_pos >= text.Length)
                {
                    return root;
                }

                if (Peek() == '[')
                {
                    var isArray = _pos + 1 < text.Length && text[_pos + 1] == '[';
                    _pos += isArray ? 2 : 1;
                    SkipSpaces();
                    var path = ParseKeyPath();
                    SkipSpaces();
                    Expect(']');
                    if (isArray)
                    {
                        Expect(']');
                    }

                    current = isArray ? AppendArrayTable(root, path) : OpenTable(root, path);
                    EndOfLine();
                    continue;
                }

                var keys = ParseKeyPath();
                SkipSpaces();
                Expect('=');
                SkipSpaces();
                var value = ParseValue();
                var target = current;
                for (var i = 0; i < keys.Count - 1; i++)
                {
                    target = Descend(target, keys[i], create: true);
                }

                if (target.ContainsKey(keys[^1]))
                {
                    throw Error($"chave repetida '{keys[^1]}'");
                }

                target[keys[^1]] = value;
                EndOfLine();
            }
        }

        private TomlTable OpenTable(TomlTable root, List<string> path)
        {
            var t = root;
            foreach (var key in path)
            {
                t = Descend(t, key, create: true);
            }

            return t;
        }

        private TomlTable AppendArrayTable(TomlTable root, List<string> path)
        {
            var t = root;
            for (var i = 0; i < path.Count - 1; i++)
            {
                t = Descend(t, path[i], create: true);
            }

            if (!t.TryGetValue(path[^1], out var existing))
            {
                existing = new List<object>();
                t[path[^1]] = existing;
            }

            if (existing is not List<object> list)
            {
                throw Error($"'{path[^1]}' não é um array de tabelas");
            }

            var table = new TomlTable();
            list.Add(table);
            return table;
        }

        /// <summary>Entra numa tabela; num array de tabelas, entra no último elemento.</summary>
        private TomlTable Descend(TomlTable t, string key, bool create)
        {
            if (!t.TryGetValue(key, out var value))
            {
                if (!create)
                {
                    throw Error($"tabela '{key}' não existe");
                }

                var table = new TomlTable();
                t[key] = table;
                return table;
            }

            return value switch
            {
                TomlTable table => table,
                List<object> { Count: > 0 } list when list[^1] is TomlTable last => last,
                _ => throw Error($"'{key}' não é uma tabela"),
            };
        }

        private List<string> ParseKeyPath()
        {
            var keys = new List<string> { ParseKey() };
            while (true)
            {
                SkipSpaces();
                if (Peek() != '.')
                {
                    return keys;
                }

                _pos++;
                SkipSpaces();
                keys.Add(ParseKey());
            }
        }

        private string ParseKey()
        {
            var c = Peek();
            if (c == '"')
            {
                return ParseBasicString();
            }

            if (c == '\'')
            {
                return ParseLiteralString();
            }

            var start = _pos;
            while (_pos < text.Length && (char.IsAsciiLetterOrDigit(text[_pos]) || text[_pos] is '_' or '-'))
            {
                _pos++;
            }

            if (start == _pos)
            {
                throw Error("chave esperada");
            }

            return text[start.._pos];
        }

        private object ParseValue()
        {
            var c = Peek();
            switch (c)
            {
                case '"':
                    return ParseBasicString();
                case '\'':
                    return ParseLiteralString();
                case '[':
                    return ParseArray();
                case '{':
                    return ParseInlineTable();
            }

            var start = _pos;
            while (_pos < text.Length && !(text[_pos] is ',' or ']' or '}' or '#' or '\n' or '\r' or ' ' or '\t'))
            {
                _pos++;
            }

            var token = text[start.._pos];
            switch (token)
            {
                case "true":
                    return true;
                case "false":
                    return false;
            }

            var clean = token.Replace("_", string.Empty);
            if (clean.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                return long.Parse(clean[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            }

            if (clean.StartsWith("-0x", StringComparison.OrdinalIgnoreCase))
            {
                return -long.Parse(clean[3..], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            }

            if (long.TryParse(clean, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l))
            {
                return l;
            }

            if (double.TryParse(clean, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
            {
                return d;
            }

            throw Error($"valor inválido '{token}'");
        }

        private List<object> ParseArray()
        {
            Expect('[');
            var list = new List<object>();
            while (true)
            {
                SkipWhitespaceAndNewlines();
                if (Peek() == ']')
                {
                    _pos++;
                    return list;
                }

                list.Add(ParseValue());
                SkipWhitespaceAndNewlines();
                if (Peek() == ',')
                {
                    _pos++;
                    continue;
                }

                SkipWhitespaceAndNewlines();
                Expect(']');
                return list;
            }
        }

        private TomlTable ParseInlineTable()
        {
            Expect('{');
            var table = new TomlTable();
            SkipSpaces();
            if (Peek() == '}')
            {
                _pos++;
                return table;
            }

            while (true)
            {
                SkipSpaces();
                var keys = ParseKeyPath();
                SkipSpaces();
                Expect('=');
                SkipSpaces();
                var target = table;
                for (var i = 0; i < keys.Count - 1; i++)
                {
                    target = Descend(target, keys[i], create: true);
                }

                target[keys[^1]] = ParseValue();
                SkipSpaces();
                if (Peek() == ',')
                {
                    _pos++;
                    continue;
                }

                Expect('}');
                return table;
            }
        }

        private string ParseBasicString()
        {
            Expect('"');
            var sb = new StringBuilder();
            while (true)
            {
                if (_pos >= text.Length || text[_pos] is '\n' or '\r')
                {
                    throw Error("texto sem fechar");
                }

                var c = text[_pos++];
                if (c == '"')
                {
                    return sb.ToString();
                }

                if (c != '\\')
                {
                    sb.Append(c);
                    continue;
                }

                var e = text[_pos++];
                switch (e)
                {
                    case 'n': sb.Append('\n'); break;
                    case 't': sb.Append('\t'); break;
                    case 'r': sb.Append('\r'); break;
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case 'u':
                        sb.Append((char)int.Parse(text.AsSpan(_pos, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        _pos += 4;
                        break;
                    default:
                        throw Error($"escape inválido '\\{e}'");
                }
            }
        }

        private string ParseLiteralString()
        {
            Expect('\'');
            var start = _pos;
            while (_pos < text.Length && text[_pos] != '\'' && text[_pos] != '\n')
            {
                _pos++;
            }

            Expect('\'');
            return text[start..(_pos - 1)];
        }

        private void EndOfLine()
        {
            SkipSpaces();
            if (_pos < text.Length && text[_pos] == '#')
            {
                SkipComment();
            }

            if (_pos >= text.Length)
            {
                return;
            }

            if (text[_pos] == '\r')
            {
                _pos++;
            }

            if (_pos < text.Length && text[_pos] != '\n')
            {
                throw Error("fim de linha esperado");
            }
        }

        private void SkipSpaces()
        {
            while (_pos < text.Length && text[_pos] is ' ' or '\t')
            {
                _pos++;
            }
        }

        private void SkipComment()
        {
            while (_pos < text.Length && text[_pos] != '\n')
            {
                _pos++;
            }
        }

        private void SkipWhitespaceAndNewlines()
        {
            while (_pos < text.Length)
            {
                var c = text[_pos];
                if (c == '#')
                {
                    SkipComment();
                }
                else if (c == '\n')
                {
                    _line++;
                    _pos++;
                }
                else if (c is ' ' or '\t' or '\r' or '\uFEFF')
                {
                    _pos++;
                }
                else
                {
                    return;
                }
            }
        }

        private char Peek() => _pos < text.Length ? text[_pos] : '\0';

        private void Expect(char c)
        {
            if (Peek() != c)
            {
                throw Error($"esperado '{c}'");
            }

            _pos++;
        }

        private FormatException Error(string message) => new($"TOML linha {_line}: {message}");
    }
}

/// <summary>Tabela TOML com acesso tipado (erros em português, com o caminho da chave).</summary>
public sealed class TomlTable : Dictionary<string, object>
{
    public string? Path { get; set; }

    public string Str(string key) => OptStr(key) ?? throw Missing(key);

    public string? OptStr(string key) => TryGetValue(key, out var v) ? v as string ?? throw Wrong(key, "texto") : null;

    public long Int(string key) => OptInt(key) ?? throw Missing(key);

    public long? OptInt(string key) => TryGetValue(key, out var v) ? v is long l ? l : throw Wrong(key, "inteiro") : null;

    public double Float(string key) => OptFloat(key) ?? throw Missing(key);

    public double? OptFloat(string key) => TryGetValue(key, out var v)
        ? v switch
        {
            double d => d,
            long l => l,
            _ => throw Wrong(key, "número"),
        }
        : null;

    public bool Bool(string key, bool fallback) =>
        TryGetValue(key, out var v) ? v is bool b ? b : throw Wrong(key, "bool") : fallback;

    public List<object> List(string key) =>
        TryGetValue(key, out var v) ? v as List<object> ?? throw Wrong(key, "array") : [];

    public IEnumerable<TomlTable> Tables(string key) => List(key).Select(o => o as TomlTable ?? throw Wrong(key, "array de tabelas"));

    public TomlTable? OptTable(string key) => TryGetValue(key, out var v) ? v as TomlTable ?? throw Wrong(key, "tabela") : null;

    private InvalidDataException Missing(string key) => new($"falta a chave '{key}'{Where()}");

    private InvalidDataException Wrong(string key, string type) => new($"a chave '{key}' deveria ser {type}{Where()}");

    private string Where() => Path is null ? string.Empty : $" em {Path}";
}
