using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ModBridge.Installers;

/// <summary>Uma versão publicada de um conector.</summary>
/// <param name="Version"><c>1.4.0</c>, ou <c>1.4.0-beta.1</c> no canal de teste.</param>
/// <param name="At">Quando saiu.</param>
/// <param name="Size">Tamanho do pacote, em bytes.</param>
/// <param name="Sha256">Soma do pacote.</param>
/// <param name="Needs">O que ela pede do ModBridge.</param>
/// <param name="Notes">O que mudou. Vem de fora: a tela o mostra só como texto.</param>
/// <param name="Manifest">O manifesto dela, em JSON: deixa mostrar o jogo antes de baixar. Vazio = não veio.</param>
public sealed record CatalogVersion(string Version, DateTimeOffset At, long Size, string Sha256, ConnectorNeeds Needs, string Notes, string Manifest = "") : IComparable<CatalogVersion>
{
    /// <summary>Do canal de teste.</summary>
    public bool IsBeta => Version.Contains('-');

    /// <inheritdoc />
    public int CompareTo(CatalogVersion? other) => other is null ? 1 : ConnectorCatalog.Compare(Version, other.Version);
}

/// <summary>O que um conector pede do ModBridge.</summary>
/// <param name="Format">Formato do manifesto.</param>
/// <param name="Protocol">Protocolo do bridge.</param>
/// <param name="ModBridge">Versão mínima; <c>0.0.0</c> = qualquer uma.</param>
/// <param name="Kind">Jeito de instalar.</param>
public sealed record ConnectorNeeds(int Format, int Protocol, string ModBridge, string Kind)
{
    private const string TooNew = "Atualize o ModBridge para jogar com este mod";

    /// <summary>Por que não serve a este ModBridge; nulo = serve.</summary>
    /// <param name="running">Versão deste ModBridge; <c>0.0.0</c> = de desenvolvimento, que aceita qualquer mínimo.</param>
    public string? WhyNot(string running) =>
        Format > ConnectorReader.Format || Protocol > ConnectorReader.Protocol ? TooNew + "."
        : running != "0.0.0" && VersionText.Compare(ModBridge, running) > 0 ? $"{TooNew}: ele precisa da versão {ModBridge}, e esta é a {running}."
        : !ConnectorReader.Kinds.Contains(Kind, StringComparer.Ordinal) ? $"{TooNew}: esta versão ainda não instala do jeito \"{Kind}\"."
        : null;
}

/// <summary>Um jogo do catálogo.</summary>
/// <param name="Id">Nome completo, tudo junto.</param>
/// <param name="Game">Nome curto, já em uso nas sessões e nas pastas de dados.</param>
/// <param name="Name">Nome para mostrar.</param>
/// <param name="Versions">As versões publicadas.</param>
public sealed record CatalogGame(string Id, string Game, string Name, IReadOnlyList<CatalogVersion> Versions)
{
    /// <summary>A versão mais nova que serve, ou por que nenhuma serve.</summary>
    /// <param name="running">Versão deste ModBridge; <c>0.0.0</c> = de desenvolvimento.</param>
    /// <param name="betas">Contar as versões de teste.</param>
    public (CatalogVersion? Version, string? WhyNot) Newest(string running, bool betas)
    {
        var seen = Versions.Where(v => betas || !v.IsBeta).OrderDescending().ToList();
        return seen.Find(v => v.Needs.WhyNot(running) is null) is { } fits ? (fits, null)
            : (null, seen.Count > 0 ? seen[0].Needs.WhyNot(running) : "Ainda não há uma versão deste mod.");
    }
}

/// <summary>
/// O <c>catalogo.json</c> do repositório dos conectores: que jogos existem e as versões de cada um. A ficha de uma release
/// (<c>&lt;id&gt;-&lt;versão&gt;.json</c>) é igual, com um jogo e uma versão. Só dados, e sem nenhum endereço: quem baixa monta o dele.
/// </summary>
/// <param name="Number">Só cresce: um catálogo mais antigo que o já visto é recusado.</param>
/// <param name="Games">Os jogos que se entendeu.</param>
/// <param name="Refused">Os que não, e por quê.</param>
public sealed partial record ConnectorCatalog(long Number, IReadOnlyList<CatalogGame> Games, IReadOnlyList<RefusedConnector> Refused)
{
    /// <summary>O formato que este ModBridge lê.</summary>
    public const int Format = 1;

    /// <summary>O nome do arquivo.</summary>
    public const string FileName = "catalogo.json";

    /// <summary>Nenhum jogo.</summary>
    public static ConnectorCatalog Empty { get; } = new(0, [], []);

    /// <summary>Lê um arquivo; nulo = não há, ou não vale.</summary>
    public static ConnectorCatalog? Load(string file)
    {
        try
        {
            return File.Exists(file) ? Parse(File.ReadAllBytes(file)) : null;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>O catálogo em JSON, no mesmo formato que chega: há um leitor só.</summary>
    public string Write() => new JsonObject
    {
        ["format"] = Format,
        ["number"] = Number,
        ["games"] = new JsonArray([.. Games.Select(g => new JsonObject
        {
            ["id"] = g.Id,
            ["game"] = g.Game,
            ["name"] = g.Name,
            ["versions"] = new JsonArray([.. g.Versions.Select(v => Write(g.Id, v))]),
        })]),
    }.ToJsonString();

    private static JsonObject Write(string id, CatalogVersion v)
    {
        var json = new JsonObject
        {
            ["version"] = v.Version,
            ["at"] = v.At,
            ["file"] = Package(id, v.Version),
            ["size"] = v.Size,
            ["sha256"] = v.Sha256,
            ["needs"] = new JsonObject { ["format"] = v.Needs.Format, ["protocol"] = v.Needs.Protocol, ["modbridge"] = v.Needs.ModBridge, ["kind"] = v.Needs.Kind },
            ["notes"] = v.Notes,
        };
        if (v.Manifest.Length > 0)
        {
            json["manifest"] = JsonNode.Parse(v.Manifest);
        }

        return json;
    }

    /// <summary>A tag de uma versão.</summary>
    public static string Tag(string id, string version) => $"{id}-v{version}";

    /// <summary>O pacote de uma versão.</summary>
    public static string Package(string id, string version) => $"modbridge-{id}-{version}.zip";

    /// <summary>A ficha de uma versão.</summary>
    public static string Card(string id, string version) => $"{id}-{version}.json";

    /// <summary>Separa o jogo e a versão de uma tag; nulo se ela não é de um conector.</summary>
    public static (string Id, string Version)? ParseTag(string? tag) =>
        tag is { Length: < 120 } && TagShape().Match(tag) is { Success: true } m ? (m.Groups[1].Value, m.Groups[2].Value) : null;

    /// <summary>Lê o catálogo. Um jogo que não se entende fica de fora, e os outros valem.</summary>
    /// <exception cref="InvalidDataException">O arquivo inteiro não vale.</exception>
    public static ConnectorCatalog Parse(ReadOnlyMemory<byte> json)
    {
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("O catálogo precisa ser um objeto.");
            }

            var root = new Field(document.RootElement, string.Empty);
            if (root.Number("format", 1, int.MaxValue) > Format)
            {
                throw new InvalidDataException("O catálogo é de um ModBridge mais novo. Atualize o ModBridge.");
            }

            var number = root.Number("number", 0, int.MaxValue, 0);
            var refused = new List<RefusedConnector>();
            var games = new List<CatalogGame>();
            foreach (var (game, name, why) in root.List("games", 500, (list, at) => Try(list, at)))
            {
                var reason = why ?? (games.Any(g => g.Id == game!.Id || g.Game == game.Game) ? "O jogo está repetido." : null);
                if (reason is null)
                {
                    games.Add(game!);
                }
                else
                {
                    refused.Add(new RefusedConnector(name, reason));
                }
            }

            return new ConnectorCatalog(number, games, refused);
        }
        catch (RefusedException ex)
        {
            throw new InvalidDataException("O catálogo não vale. " + ex.Message, ex);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new InvalidDataException("O catálogo não é um JSON válido.", ex);
        }
    }

    /// <summary>Ordem entre versões de conector: a de teste vem antes da final dela.</summary>
    public static int Compare(string a, string b)
    {
        var (x, y) = (Numbers(a), Numbers(b));
        return x.AsSpan().SequenceCompareTo(y);
    }

    // 1.4.0 = 1, 4, 0, o maior; 1.4.0-beta.2 = 1, 4, 0, 2.
    private static int[] Numbers(string version) => [.. version.Replace("-beta", string.Empty).Split('.').Select(n => int.Parse(n, CultureInfo.InvariantCulture)).Append(int.MaxValue).Take(4)];

    private static (CatalogGame? Game, string Name, string? Why) Try(Field list, string at)
    {
        var name = at;
        try
        {
            var game = list.Child(at);
            name = game.Text("id", 64, ConnectorReader.IdShape());
            return (Read(game, name), name, null);
        }
        catch (RefusedException ex)
        {
            return (null, name, ex.Message);
        }
    }

    private static CatalogGame Read(Field game, string id) => new(
        ConnectorReader.NotReserved(game, "id", id),
        ConnectorReader.NotReserved(game, "game", game.Text("game", 32, ConnectorReader.GameShape(), id)),
        game.Text("name", 80),
        game.List("versions", 50, (versions, at) =>
        {
            var v = versions.Child(at);
            var version = v.Text("version", 40, ConnectorReader.ConnectorShape());
            if (v.Text("file", 160) != Package(id, version))
            {
                throw v.Wrong("file", "não é o nome do pacote desta versão");
            }

            var when = v.Text("at", 40);
            return new CatalogVersion(
                version,
                DateTimeOffset.TryParse(when, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date : throw v.Wrong("at", "não é uma data"),
                v.Number("size", 1, int.MaxValue),
                v.Text("sha256", 64, HashShape()).ToLowerInvariant(),
                ConnectorReader.Needs(v.Child("needs")),
                v.Lines("notes", 20_000),
                v.Has("manifest") ? v.Child("manifest").Json : string.Empty);
        }));

    [GeneratedRegex(@"\A([a-z0-9]{1,64})-v(\d{1,6}\.\d{1,6}\.\d{1,6}(?:-beta\.\d{1,6})?)\z")]
    private static partial Regex TagShape();

    [GeneratedRegex(@"\A[0-9a-fA-F]{64}\z")]
    private static partial Regex HashShape();
}
