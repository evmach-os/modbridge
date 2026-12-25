// PartnerCall — COM QUEM o dono está falando, quando há mais de um parceiro no mundo.
//
// - "Apertar para falar" (tela Áudio do Studio): se ele apertou a tecla, é com o parceiro DELE, sem precisar dizer o nome.
// - Chamou OUTRO parceiro ("Kael, vem cá", "vem cá, Kael"): este fica quieto. O outro roda no PC do dono dele e não ouve
//   este microfone: a frase vai para o chat do jogo, onde ele atende pelo nome (Compartilhado/PartnerHearing.cs, na
//   versão com IA).
// - Só CITAR o outro ("segue o Kael", "cadê a Lucy?") não é chamar: continua sendo com este.

using System.Text.RegularExpressions;

public static class PartnerCall
{
    // Antes do nome, no começo: "ô Kael", "ei Kael", "fala Kael".
    private static readonly HashSet<string> Openers = new(StringComparer.Ordinal) { "o", "ei", "oi", "ola", "opa", "fala", "olha", "escuta", "eai", "e", "ai", "hey" };

    // Antes do nome, no fim: aí ele é assunto ("segue o Kael"), não quem é chamado.
    private static readonly HashSet<string> Links = new(StringComparer.Ordinal)
    {
        "o", "a", "do", "da", "de", "no", "na", "ao", "com", "pro", "pra", "para", "pelo", "pela", "e", "ou", "cade", "que", "chama", "chame", "ajuda", "ajude",
        "segue", "siga", "espera", "espere", "protege", "proteja", "ataca", "ataque", "cura", "cure", "igual", "sou", "eh",
    };

    // Depois do nome, no começo: "Kael é forte", "Kael e eu".
    private static readonly HashSet<string> About = new(StringComparer.Ordinal) { "e", "eh", "esta", "ta", "foi", "era", "tem", "tinha", "morreu", "sumiu", "caiu", "disse", "falou", "vai", "ficou" };

    private static readonly object Sync = new();
    private static IReadOnlyList<string> _others = [];

    /// <summary>Os nomes dos parceiros dos OUTROS jogadores neste mundo.</summary>
    public static IReadOnlyList<string> Others
    {
        get
        {
            lock (Sync)
            {
                return _others;
            }
        }
    }

    /// <summary>A fala veio com a tecla de falar apertada?</summary>
    public static bool Pressed(GameEvent e) => e.Is(EventTypes.PlayerVoice) && e.GetBool("push_to_talk") == true;

    /// <summary>O dono chamou outro parceiro neste evento (chat ou voz)?</summary>
    public static bool IsForAnother(GameEvent e) => Called(e.GetString(e.Is(EventTypes.PlayerVoice) ? "text" : "message"), Partner.Name, Others) is not null;

    /// <summary>
    /// Qual dos <paramref name="others"/> a frase CHAMA (no começo ou no fim dela); nulo = nenhum, ou ela chama também
    /// este (<paramref name="mine"/>).
    /// </summary>
    public static string? Called(string? text, string mine, IEnumerable<string> others)
    {
        var plain = PartnerGear.Plain(text);
        return Calls(plain, mine) ? null : others.FirstOrDefault(o => !PartnerNames.Same(o, mine) && Calls(plain, o));
    }

    /// <summary>Relê os parceiros dos outros (sozinho no mundo, nenhum).</summary>
    public static async Task RefreshAsync(ScriptContext ctx, string companionId, string ownerId, int players, CancellationToken ct)
    {
        IReadOnlyList<string> names = [];
        if (players > 1)
        {
            try
            {
                names = (await ctx.Session.Companions.ListAsync(ct))
                    .Where(c => c.Alive && c.Id != companionId && !(c.Extra.TryGetValue("owner", out var owner) && owner.AsString() == ownerId))
                    .Select(c => PartnerNames.BaseOf(c.Name))
                    .Where(n => n.Length > 1)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch (ModBridgeException)
            {
                return; // o jogo não respondeu: ficam os que já se sabia
            }
        }

        lock (Sync)
        {
            _others = names;
        }
    }

    /// <summary>
    /// A fala do dono é com outro parceiro: escreve no chat do jogo, em nome dele, para o outro ouvir. Falso = não é com
    /// outro. Nunca vira comando: o texto não começa com "/" nem "!".
    /// </summary>
    public static async Task<bool> PassOnAsync(ScriptContext ctx, string text, CancellationToken ct)
    {
        if (Called(text, Partner.Name, Others) is not { } other)
        {
            return false;
        }

        var line = text.ReplaceLineEndings(" ").TrimStart(' ', '/', '!');
        line = line.Length > 200 ? line[..200] : line;
        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerChat))
        {
            ctx.Log.Info($"você chamou {other}, mas este jogo não me deixa passar o recado no chat.");
            return true;
        }

        try
        {
            await ctx.Session.Player.ChatAsync(line, ct: ct);
            ctx.Log.Info($"você chamou {other}: passei para o chat (\"{line}\").");
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"você chamou {other}, mas o chat não aceitou ({ex.Message}).");
        }

        return true;
    }

    private static bool Calls(string plain, string name)
    {
        var words = Regex.Replace(plain, "[^a-z0-9]+", " ").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var target = Regex.Replace(PartnerGear.Plain(name), "[^a-z0-9]+", " ").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (target.Length == 0 || words.Length < target.Length)
        {
            return false;
        }

        bool At(int start) => start >= 0 && start + target.Length <= words.Length && words.AsSpan(start, target.Length).SequenceEqual(target);
        var first = words.TakeWhile((w, i) => i < 2 && !At(i) && Openers.Contains(w)).Count();
        if (At(first))
        {
            var after = first + target.Length;
            return after >= words.Length || !About.Contains(words[after]) || Regex.IsMatch(plain, $@"{Regex.Escape(target[^1])}\s*[,:!.]");
        }

        var last = words.Length - target.Length;
        return At(last) && last > 0 && !Links.Contains(words[last - 1]);
    }
}
