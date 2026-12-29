using System.Text.RegularExpressions;

namespace ModBridge.Coop.Meeting;

/// <summary>
/// O convite em forma de link: <c>https://…/jogo#c.{código}.{chave}.v{versão}.j{jogo}.k{versão do jogo}</c>, que a pessoa manda, e
/// <c>modbridge://convite/{código}/{chave}/v{versão}/j{jogo}/k{versão do jogo}</c>, que a página abre. Qualquer site pode chamar o segundo: aqui só passa esse formato,
/// inteiro. As versões e o jogo só servem para avisar: quem confere é a entrada na sala.
/// </summary>
/// <param name="Code">O código da sala no serviço.</param>
/// <param name="Key">A chave da sala, que o serviço não recebe; vazia = quem hospeda a manda depois.</param>
/// <param name="Version">A versão do ModBridge de quem abriu a sala; vazia = o link não diz.</param>
/// <param name="Game">O jogo, no ModBridge; vazio = o link não diz.</param>
/// <param name="GameVersion">A versão dele; vazia = o link não diz.</param>
public sealed partial record InviteLink(string Code, string Key, string Version = "", string Game = "", string GameVersion = "")
{
    /// <summary>O esquema registrado no Windows.</summary>
    public const string Scheme = "modbridge";

    private const int Longest = 512;
    private const string VersionForm = @"[0-9]{1,4}\.[0-9]{1,4}\.[0-9]{1,4}(?:-beta\.[0-9]{1,4})?";
    private const string GameForm = "[a-z0-9-]{1,32}";
    private const string GameVersionForm = "[0-9A-Za-z.]{1,32}";
    private const string CodeForm = "(?<code>[a-z0-9]{26})";
    private const string KeyForm = "(?<key>[A-Za-z0-9_-]{22})";

    /// <summary>Um <c>modbridge://</c>; nulo = não é um convite, e é ignorado.</summary>
    public static InviteLink? FromProtocol(string? text) => Match(text, ProtocolForm());

    /// <summary>O que a pessoa colou: o link inteiro ou o <c>modbridge://</c>; nulo = não é um link.</summary>
    public static InviteLink? FromPasted(string? text) => Match(text?.Trim(), PageForm()) ?? FromProtocol(text?.Trim());

    /// <summary>O link para mandar, a partir do endereço que o serviço devolveu.</summary>
    public static string ToShare(string url, ReadOnlySpan<byte> key, string version, string game = "", string gameVersion = "") =>
        url + '.' + KeyText(key) + Rest('.', version, game, gameVersion);

    // O que não passa no formato fica de fora: o link abre do mesmo jeito.
    private static string Rest(char separator, string version, string game, string gameVersion)
    {
        var known = OnlyGame().IsMatch(game);
        return (OnlyVersion().IsMatch(version) ? $"{separator}v{version}" : "") + (known ? $"{separator}j{game}" : "")
               + (known && OnlyGameVersion().IsMatch(gameVersion) ? $"{separator}k{gameVersion}" : "");
    }

    /// <summary>O mesmo convite como <c>modbridge://</c>.</summary>
    public string ToProtocol() =>
        $"{Scheme}://convite/{Code}{(Key.Length == 0 ? "" : "/" + Key + Rest('/', Version, Game, GameVersion))}";

    // Um record mostra os campos; a chave não pode parar num log.
    /// <inheritdoc/>
    public override string ToString() => nameof(InviteLink);

    /// <summary>A chave em texto.</summary>
    public static string KeyText(ReadOnlySpan<byte> key) => Convert.ToBase64String(key).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>Os 16 bytes da chave; nulo = não é uma.</summary>
    public static byte[]? KeyBytes(string text)
    {
        try
        {
            var raw = Convert.FromBase64String(text.Replace('-', '+').Replace('_', '/').PadRight((text.Length + 3) / 4 * 4, '='));
            return raw.Length == 16 ? raw : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static InviteLink? Match(string? text, Regex form)
    {
        if (text is null || text.Length > Longest || form.Match(text) is not { Success: true } m)
        {
            return null;
        }

        var key = m.Groups["key"].Value;
        return key.Length == 0 || KeyBytes(key) is not null ? new InviteLink(m.Groups["code"].Value, key, m.Groups["version"].Value, m.Groups["game"].Value, m.Groups["gv"].Value) : null;
    }

    // \z, e não $: o $ aceita uma quebra de linha no fim.
    [GeneratedRegex($@"\Amodbridge://convite/{CodeForm}(?:/{KeyForm}(?:/v(?<version>{VersionForm}))?(?:/j(?<game>{GameForm})(?:/k(?<gv>{GameVersionForm}))?)?)?/?\z", RegexOptions.CultureInvariant)]
    private static partial Regex ProtocolForm();

    [GeneratedRegex($@"\Ahttps?://[A-Za-z0-9.:-]{{1,255}}/jogo/?#c\.{CodeForm}\.{KeyForm}(?:\.v(?<version>{VersionForm}))?(?:\.j(?<game>{GameForm})(?:\.k(?<gv>{GameVersionForm}))?)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex PageForm();

    [GeneratedRegex($@"\A{VersionForm}\z", RegexOptions.CultureInvariant)]
    private static partial Regex OnlyVersion();

    [GeneratedRegex($@"\A{GameForm}\z", RegexOptions.CultureInvariant)]
    private static partial Regex OnlyGame();

    [GeneratedRegex($@"\A{GameVersionForm}\z", RegexOptions.CultureInvariant)]
    private static partial Regex OnlyGameVersion();
}
