using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ModBridge.Coop.Rules;

/// <summary>
/// O registro de uma campanha neste computador (§26.8): o que a sala fez, para voltar no outro dia de onde parou. Não guarda o save, conta nem
/// endereço de ninguém. Apagar não mexe no jogo.
/// </summary>
/// <param name="Id">O número da campanha, dado por quem hospeda. Aleatório.</param>
/// <param name="At">A última vez.</param>
/// <param name="Order">Quantas mudanças houve.</param>
/// <param name="Marks">Cada coisa, quem fez, quando, e como estava antes.</param>
/// <param name="Since">Host: em que ponto cada pessoa entrou. O código dela vai embaralhado, para o arquivo não servir a ninguém.</param>
/// <param name="Source">De quem são as mudanças de valor feitas aqui.</param>
/// <param name="Flights">Quantas gravações de valor já se pediu.</param>
/// <param name="Values">Os valores somados.</param>
public sealed record Campaign(
    string Id, DateTimeOffset At, long Order, IReadOnlyList<ProgressBook.Kept> Marks, IReadOnlyDictionary<string, long> Since,
    string Source, long Flights, IReadOnlyList<ValueBook.Kept> Values)
{
    /// <summary>O embaralhado de um código.</summary>
    public static string Mask(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)))[..32];
}

/// <summary>As campanhas de um save, num arquivo só.</summary>
/// <param name="path">O arquivo; nulo = só na memória.</param>
public sealed class CampaignFile(string? path)
{
    /// <summary>O mesmo save pode ter jogado na sala de vários amigos: guarda as últimas.</summary>
    private const int MaxCampaigns = 8;

    private sealed record Content(int Format, string Hosted, List<Campaign> Campaigns);

    private static readonly JsonSerializerOptions s_json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private Content _content = Load(path);

    /// <summary>Onde fica: <c>pasta/jogo/save.json</c>; nulo = o jogo não diz que save é.</summary>
    public static string? PathOf(string folder, string game, string save)
    {
        var (g, s) = (Safe(game), Safe(save));
        return g.Length == 0 || s.Length == 0 ? null : Path.Combine(folder, g, $"{s}.json");
    }

    // Dois saves com nomes estranhos parecidos não podem cair no mesmo arquivo.
    private static string Safe(string text)
    {
        var clean = new string([.. text.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_').Take(60)]);
        return clean == text || text.Length == 0 ? clean : $"{clean}-{Campaign.Mask(text)[..8].ToLowerInvariant()}";
    }

    /// <summary>A que este save hospeda; nulo = a primeira vez.</summary>
    public Campaign? Hosted => _content.Hosted.Length > 0 ? Find(_content.Hosted) : null;

    /// <summary>A deste número.</summary>
    public Campaign? Find(string id) => _content.Campaigns.FirstOrDefault(c => c.Id == id);

    /// <summary>Guarda. Falha de disco é de quem chama.</summary>
    public void Save(Campaign campaign, bool hosted)
    {
        ArgumentNullException.ThrowIfNull(campaign);
        var others = _content.Campaigns.Where(c => c.Id != campaign.Id).OrderByDescending(c => c.Id == _content.Hosted).ThenByDescending(c => c.At).Take(MaxCampaigns - 1);
        _content = new Content(1, hosted ? campaign.Id : _content.Hosted, [campaign, .. others]);
        if (path is null)
        {
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var draft = path + ".novo";
        File.WriteAllBytes(draft, JsonSerializer.SerializeToUtf8Bytes(_content, s_json));
        File.Move(draft, path, overwrite: true); // nunca um arquivo pela metade
    }

    private static Content Load(string? path)
    {
        try
        {
            if (path is not null && File.Exists(path) && JsonSerializer.Deserialize<Content>(File.ReadAllBytes(path), s_json) is { Format: 1, Campaigns: { } all } content)
            {
                return content with
                {
                    Hosted = content.Hosted ?? "",
                    Campaigns = [.. all.Where(c => c is { Id.Length: > 0, Marks: not null, Since: not null, Values: not null })],
                };
            }
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            // Estragado: começa outro. O save do jogo é que manda, e nada se perde nele.
        }

        return new Content(1, "", []);
    }
}

/// <summary>A campanha daqui ao lado da do host, ao entrar.</summary>
/// <param name="HostAhead">Coisas da história que o host fez e aqui não.</param>
/// <param name="YouAhead">O contrário.</param>
/// <param name="HostWorld">O mesmo, do mundo: portas, atalhos.</param>
/// <param name="YouWorld">O contrário.</param>
/// <param name="Different">As escolhas em que os caminhos são outros, pelo nome.</param>
/// <param name="NotHere">O que o host tem e o jogo daqui não divide (outra versão, outro mod).</param>
public sealed record CampaignComparison(int HostAhead, int YouAhead, int HostWorld, int YouWorld, IReadOnlyList<string> Different, int NotHere)
{
    /// <summary>Uma frase.</summary>
    public string Text => (Different.Count, HostAhead, YouAhead) switch
    {
        ( > 0, _, _) => Different.Count == 1 ? "Vocês fizeram uma escolha diferente." : $"Vocês fizeram escolhas diferentes em {Different.Count}.",
        (_, 0, 0) => "Vocês estão no mesmo ponto da história.",
        (_, > 0, 0) => $"O host está adiante em {Things(HostAhead)}.",
        (_, 0, > 0) => $"Você está adiante em {Things(YouAhead)}.",
        _ => $"O host está adiante em {Things(HostAhead)}, e você, em {Things(YouAhead)}.",
    };

    private static string Things(int n) => n == 1 ? "1 coisa da história" : $"{n} coisas da história";
}
