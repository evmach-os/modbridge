// PartnerSpoken — as ordens CURTAS do dono, sem "!", viram comando na hora: faladas (evento "player.voice": o microfone, que
// ele liga na tela Áudio do Studio) ou escritas no chat. É um reconhecedor só para os dois.
//
// Ninguém diz "!seguir": "vem", "para", "fica aí", "abre o baú", "me dá pão" viram aqui o MESMO comando do chat e saem na
// hora, com ou sem IA (Eventos/player.voice/OnPlayerVoice.cs, Eventos/player.chat/OnChatCommand.cs). O resto é conversa: na
// versão com IA, do cérebro (Cerebros/PartnerMind.cs); na sem IA, nada.
//
// CONSERVADOR: a frase INTEIRA tem de ser a ordem (sem o nome dele, "por favor", "agora" e parecidos). "Para" manda parar;
// "para de graça, isso é sério" não é ordem nenhuma. Na dúvida, nada (fica com a IA):
// - negação ("não vem"), outra pessoa ("ele vem comigo"), pergunta ("vem comigo?") e citação ("ela disse \"abre a porta\"");
// - "abre o/a X", "pega X": só o que ela sabe procurar no mundo (Compartilhado/PartnerObjects.cs) — "abre o olho" não é;
// - "troca para X": só uma aparência que o jogo tem, uma cor ou um item conhecido.
//
// Só a voz e o chat do dono chegam aqui. O som do jogo ("hearing.speech") NUNCA vira comando: vai para as falas ouvidas
// (Compartilhado/PartnerChronicle.cs), como contexto.

using System.Text.RegularExpressions;

public static class PartnerSpoken
{
    /// <summary>A opção "voz" do manifesto: "chamado" (padrão) ou "sempre".</summary>
    public const string OptionKey = "voz";

    // A frase inteira → o comando do chat.
    private static readonly Dictionary<string, string> Phrases = new(StringComparer.Ordinal)
    {
        ["vem"] = "!vem", ["vem ca"] = "!vem", ["vem aqui"] = "!vem", ["venha"] = "!vem", ["venha ca"] = "!vem", ["venha aqui"] = "!vem",
        ["cava ate mim"] = "!vem", ["cava ate aqui"] = "!vem", ["sobe aqui"] = "!vem", ["desce aqui"] = "!vem", ["sai do buraco"] = "!vem",
        ["vem pra ca"] = "!vem", ["vem para ca"] = "!vem", ["vem ate aqui"] = "!vem", ["vem ate mim"] = "!vem", ["chega aqui"] = "!vem",
        ["volta"] = "!vem", ["volta aqui"] = "!vem", ["volte"] = "!vem", ["volte aqui"] = "!vem", ["volta pra ca"] = "!vem", ["volta ca"] = "!vem", ["corre aqui"] = "!vem",
        ["segue"] = "!seguir", ["me segue"] = "!seguir", ["me seguir"] = "!seguir", ["vir comigo"] = "!seguir", ["me siga"] = "!seguir", ["vem comigo"] = "!seguir", ["venha comigo"] = "!seguir",
        ["segue comigo"] = "!seguir", ["me acompanha"] = "!seguir", ["me acompanhe"] = "!seguir", ["anda comigo"] = "!seguir", ["fica comigo"] = "!seguir",
        ["gruda em mim"] = "!seguir", ["cola em mim"] = "!seguir", ["anda logo vem"] = "!seguir", ["pode me acompanhar"] = "!seguir",
        ["vem junto"] = "!seguir", ["vem comigo la"] = "!seguir", ["pode vir"] = "!seguir", ["pode vir comigo"] = "!seguir", ["bora"] = "!seguir", ["vamos"] = "!seguir",
        ["vamos la"] = "!seguir", ["vamos embora"] = "!seguir", ["volta a me seguir"] = "!seguir",
        ["fica"] = "!ficar", ["ficar aqui"] = "!ficar", ["ficar ai"] = "!ficar", ["esperar aqui"] = "!ficar", ["me esperar aqui"] = "!ficar", ["fica ai"] = "!ficar", ["fica aqui"] = "!ficar", ["fique"] = "!ficar", ["fique ai"] = "!ficar",
        ["fique aqui"] = "!ficar", ["espera"] = "!ficar", ["espera ai"] = "!ficar", ["me espera"] = "!ficar", ["me espera aqui"] = "!ficar",
        ["espera aqui"] = "!ficar", ["espere"] = "!ficar", ["espere ai"] = "!ficar", ["espere aqui"] = "!ficar", ["me espera ai"] = "!ficar", ["me espere aqui"] = "!ficar",
        ["espera um pouco"] = "!ficar", ["espera um pouco aqui"] = "!ficar", ["espera aqui um pouco"] = "!ficar", ["espera por mim"] = "!ficar", ["espera por mim aqui"] = "!ficar",
        ["aguarda"] = "!ficar", ["aguarda ai"] = "!ficar", ["aguarda aqui"] = "!ficar", ["aguarde"] = "!ficar", ["aguarde aqui"] = "!ficar",
        ["fica parado"] = "!ficar", ["fica parada"] = "!ficar", ["fica parado ai"] = "!ficar", ["fica parada ai"] = "!ficar", ["fica quieto ai"] = "!ficar", ["fica quieta ai"] = "!ficar",
        ["para ai"] = "!ficar", ["pare ai"] = "!ficar", ["para de me seguir"] = "!ficar", ["para de seguir"] = "!ficar",
        ["para"] = "!parar", ["pare"] = "!parar", ["para tudo"] = "!parar", ["para com isso"] = "!parar", ["cancela"] = "!parar", ["cancelar"] = "!parar",
        ["cancela tudo"] = "!parar", ["cancela isso"] = "!parar", ["larga isso"] = "!parar", ["esquece isso"] = "!parar", ["deixa isso pra la"] = "!parar",
        ["coleta"] = "!coletar", ["recolhe"] = "!coletar", ["pega os itens"] = "!coletar", ["recolhe os itens"] = "!coletar", ["pega os itens do chao"] = "!coletar",
        ["pega isso"] = "!pegar", ["pega isso ai"] = "!pegar", ["pega isso aqui"] = "!pegar", ["pega esse item"] = "!pegar", ["pega o item"] = "!pegar", ["pegue isso"] = "!pegar",
        ["inventario"] = "!inventario", ["o que voce tem"] = "!inventario", ["o que voce esta carregando"] = "!inventario",
        ["que voce tem"] = "!inventario", ["que voce esta carregando"] = "!inventario", // o "o" do começo sai com os enfeites
        ["me da tudo"] = "!me-da", ["me da os itens"] = "!me-da",
    };

    // Ordens que são uma negação: "não sai daí" manda ficar.
    private static readonly HashSet<string> StayPut = new(StringComparer.Ordinal)
    {
        "nao sai dai", "nao sai daqui", "nao saia dai", "nao se mexe", "nao se mexa", "nao me segue", "nao me siga", "nao anda", "nao vem comigo",
    };

    // Só no parceiro com a opção "iniciativa" (Compartilhado/PartnerAutonomy.cs), antes das outras: "fica comigo" segura a
    // autonomia até o "pode ir".
    private static readonly Dictionary<string, string> InitiativePhrases = new(StringComparer.Ordinal)
    {
        ["fica comigo"] = "!comigo", ["fique comigo"] = "!comigo", ["anda comigo"] = "!comigo", ["fica perto de mim"] = "!comigo", ["fica do meu lado"] = "!comigo",
        ["nao sai de perto"] = "!comigo", ["nao sai de perto de mim"] = "!comigo", ["me segue"] = "!comigo", ["me siga"] = "!comigo", ["vem comigo"] = "!comigo",
        ["pode ir"] = "!livre", ["pode ir la"] = "!livre", ["ta liberado"] = "!livre", ["ta liberada"] = "!livre", ["esta liberado"] = "!livre", ["esta liberada"] = "!livre",
        ["faz o que quiser"] = "!livre", ["faca o que quiser"] = "!livre", ["pode fazer suas coisas"] = "!livre", ["vai fazer suas coisas"] = "!livre",
        ["fica a vontade"] = "!livre", ["fique a vontade"] = "!livre", ["pode continuar"] = "!livre", ["continua o que voce estava fazendo"] = "!livre",
        ["volta ao que voce estava fazendo"] = "!livre", ["continua o que tava fazendo"] = "!livre",
        ["nao mexe aqui"] = "!proteger", ["nao mexa aqui"] = "!proteger", ["nao mexe em nada aqui"] = "!proteger", ["nao mexa em nada aqui"] = "!proteger",
        ["nao quebra nada aqui"] = "!proteger", ["nao quebre nada aqui"] = "!proteger", ["nao toca em nada aqui"] = "!proteger", ["protege aqui"] = "!proteger",
        ["protege esse lugar"] = "!proteger", ["proteja esse lugar"] = "!proteger", ["pode mexer aqui"] = "!desproteger", ["pode quebrar aqui"] = "!desproteger",
    };

    // Só no Skyrim (Compartilhado/Jogos/Skyrim/SkyrimCommands.cs).
    private static readonly Dictionary<string, string> SkyrimPhrases = new(StringComparer.Ordinal)
    {
        ["cura"] = "!curar", ["me cura"] = "!curar", ["me cure"] = "!curar", ["cura eu"] = "!curar", ["usa a cura em mim"] = "!curar",
        ["acampa"] = "!vaguear", ["acampa ai"] = "!vaguear", ["acampa aqui"] = "!vaguear", ["acampa por aqui"] = "!vaguear", ["acampa por aqui um pouco"] = "!vaguear",
        ["acende a tocha"] = "!tocha", ["acenda a tocha"] = "!tocha", ["acende uma tocha"] = "!tocha", ["acende a luz"] = "!tocha",
        ["saqueia"] = "!saquear", ["saqueia o corpo"] = "!saquear", ["revista o corpo"] = "!saquear", ["revista esse corpo"] = "!saquear", ["saqueia esse corpo"] = "!saquear",
    };

    // "me dá um tempo" e parecidos não pedem item nenhum.
    private static readonly Regex NotAnItem = new(
        @"^(?:um |uma |uns |umas |a |o |so |mais )*(?:tempo|tempinho|minuto|minutinho|segundo|momento|instante|dica|ajuda|ajudinha|mao|maozinha|"
        + @"abraco|beijo|licenca|chance|carona|sorte|motivo|razao|noticia|certeza|forca)\b",
        RegexOptions.CultureInvariant);

    private static readonly Regex UseObject = new(
        @"^(?:(?<abrir>abre|abra|abrir)|(?<fechar>fecha|feche|fechar)|(?<destrancar>destranca|destranque|destrancar)|"
        + @"(?<usar>puxa|puxe|puxar|aperta|aperte|apertar|aciona|acione)|(?<minerar>minera|minere|minerar)) (?<que>.{3,60})$",
        RegexOptions.CultureInvariant);

    private static readonly Regex ChangeLook = new(
        @"^(?:(?:troca|troque|trocar|muda|mude|mudar)(?: (?:de|a|sua|tua|a sua|a tua))?(?<cor> cor| aparencia| visual| roupa)? (?:para|pra|pro)(?: (?:o|a))?|"
        + @"vira(?: (?:o|a))?|(?:usa|use|veste|vista) a (?:aparencia|roupa)(?: d[eoa])?|fica com a aparencia(?: d[eoa])?) (?<que>[a-z0-9_ -]{2,30})$",
        RegexOptions.CultureInvariant);

    private static readonly Regex Equip = new(
        @"^(?:usa|use|equipa|equipe|saca|saque|empunha|segura|troca para|troca pra) (?:o |a |sua |seu |essa |esse )?(?<que>[a-z ]{2,30})$",
        RegexOptions.CultureInvariant);

    private static readonly Regex Negation = new(@"\b(?:nao|naum|nem|nunca|jamais)\b", RegexOptions.CultureInvariant);

    /// <summary>Responde a tudo o que o dono fala ("sempre"), sem precisar chamar pelo nome?</summary>
    public static bool Always(ScriptContext ctx) => ctx.Options.Get(OptionKey, "chamado") == "sempre";

    /// <summary>O comando do chat para uma ordem falada ("Nova, fica aí!" → "!ficar"); nulo = não é uma ordem curta.</summary>
    public static string? Command(string? text, string partnerName, bool skyrim)
    {
        var plain = Bare(text, partnerName);
        if (Phrases.TryGetValue(plain, out var command) || (skyrim && SkyrimPhrases.TryGetValue(plain, out command)))
        {
            return command;
        }

        // "me dá 2 pães": o item vai junto (quem não conhece o item responde é o comando).
        return Regex.Match(plain, "^me (?:da|de|passa) (.{2,40})$") is { Success: true } give
               && !give.Groups[1].Value.Contains(" e ")
               && !NotAnItem.IsMatch(give.Groups[1].Value)
            ? $"!me-da {give.Groups[1].Value}"
            : null;
    }

    /// <summary>
    /// A ordem com alvo ou escrita no chat: as frases do <see cref="Command"/> mais "abre o barril", "fecha a porta",
    /// "troca para Kael", "fica verde", "usa a espada". Mais rigoroso: pergunta, citação e negação nunca são ordem.
    /// <paramref name="looks"/> = as aparências do jogo.
    /// </summary>
    public static string? Order(string? text, string partnerName, bool skyrim, IReadOnlyCollection<string> looks)
    {
        var original = (text ?? string.Empty).Trim();
        if (original.Length == 0 || original.StartsWith('!') || original.IndexOfAny(['?', '"', '“', '”', '«', '»']) >= 0)
        {
            return null;
        }

        var plain = Bare(original, partnerName);
        if (StayPut.Contains(plain))
        {
            return "!ficar";
        }

        if (plain.Length == 0 || Negation.IsMatch(plain))
        {
            return null;
        }

        if (Command(original, partnerName, skyrim) is { } simple)
        {
            // Escrito, "me dá X" só vale com um item que ela conhece: o resto ("me dá essa história") é conversa.
            return simple.StartsWith("!me-da ", StringComparison.Ordinal) && !IsItem(simple["!me-da ".Length..], skyrim) ? null : simple;
        }

        // "abre aí pra mim essa porta": o recheio não muda o alvo.
        if (UseObject.Match(Regex.Replace(plain, @" (?:ai|la|(?:pra|para) (?:mim|gente|nos))\b", string.Empty)) is { Success: true } use)
        {
            var what = use.Groups["que"].Value;
            if (!PartnerObjects.Knows(what) || (use.Groups["minerar"].Success && !skyrim))
            {
                return null;
            }

            var verb = use.Groups["abrir"].Success ? "!abrir"
                : use.Groups["fechar"].Success ? "!fechar"
                : use.Groups["destrancar"].Success ? "!destrancar"
                : use.Groups["minerar"].Success ? "!minerar" : "!usar-objeto";
            return $"{verb} {what}";
        }

        if (ChangeLook.Match(plain) is { Success: true } change)
        {
            var what = change.Groups["que"].Value.Trim();
            if (skyrim)
            {
                if (looks.FirstOrDefault(l => PartnerGear.Plain(l).Replace('_', ' ') == what.Replace('_', ' ')) is { } look)
                {
                    return $"!aparencia {look}";
                }
            }
            else if (change.Groups["cor"].Value == " cor" && CompanionSkins.FromText(what) is { } color)
            {
                return $"!cor {color}";
            }
        }

        if (!skyrim && Regex.Match(plain, "^(?:fica|fique|vira) ([a-z]+)$") is { Success: true } paint
            && CompanionSkins.FromText(paint.Groups[1].Value) is { } skin && skin != CompanionSkins.Default)
        {
            return $"!cor {skin}";
        }

        return Equip.Match(plain) is { Success: true } gear && PartnerGear.IsKnownItem(gear.Groups["que"].Value)
            ? $"!equipar {gear.Groups["que"].Value}"
            : null;
    }

    /// <summary>A ordem que este evento do dono (chat ou voz) dá, com as aparências desta sessão; nulo = é conversa.</summary>
    public static string? Fast(ScriptContext ctx, GameEvent e)
    {
        var voice = e.Is(EventTypes.PlayerVoice);
        if (ctx.Options.Has(PartnerOptions.InitiativeKey) && (voice || e.SourceId == Partner.OwnerId)
            && e.GetString(voice ? "text" : "message") is { } said && !said.Contains('?')
            && InitiativePhrases.TryGetValue(Bare(said, Partner.Name), out var initiative))
        {
            return initiative;
        }

        var looks = PartnerGame.IsSkyrim ? SkyrimActs.Avatars(ctx) : [];
        if (voice)
        {
            var heard = e.GetString("text");
            return Command(heard, Partner.Name, PartnerGame.IsSkyrim) ?? Order(heard, Partner.Name, PartnerGame.IsSkyrim, looks);
        }

        return e.SourceId == Partner.OwnerId ? Order(e.GetString("message"), Partner.Name, PartnerGame.IsSkyrim, looks) : null;
    }

    /// <summary>A fala como uma mensagem do chat do dono, para passar pelas mesmas rotinas.</summary>
    public static GameEvent AsChat(GameEvent voice, string message)
    {
        var chat = voice.Raw.Clone();
        chat.Type = EventTypes.PlayerChat;
        chat.Source = new EntityRef { Session = voice.Session, Id = Partner.OwnerId ?? voice.SourceId };
        chat.Data["message"] = new Value { StringValue = message };
        return new GameEvent(chat);
    }

    /// <summary>O som do jogo repete o que o diálogo já contou (o Skyrim manda as legendas em "dialogue.line")?</summary>
    public static bool AlreadyHeard(string text)
    {
        var words = PartnerGear.Plain(text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return PartnerChronicle.RecentLines
            .Where(l => DateTimeOffset.UtcNow - l.At < TimeSpan.FromSeconds(30))
            .Select(l => PartnerGear.Plain(l.Text).Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Any(known => words.Count(known.Contains) >= words.Length * 0.6);
    }

    // Sem acento nem pontuação, e sem o que não muda a ordem: o nome (ou "parceiro/a") no começo ou no fim, "por favor"...
    private static string Bare(string? text, string partnerName)
    {
        var plain = Regex.Replace(PartnerGear.Plain(text), "[^a-z0-9 _]+", " ");
        var name = Regex.Replace(PartnerGear.Plain(partnerName), "[^a-z0-9 ]+", " ").Trim();
        var fillers = $"(?:{(name.Length > 0 ? Regex.Escape(name) + "|" : "")}parceir[oa]|companheir[oa]|por favor|agora|ja|logo|rapido|ei|o|ok|entao)";
        plain = Regex.Replace(plain, @"\s+", " ").Trim();
        for (var before = ""; before != plain;)
        {
            before = plain;
            plain = Regex.Replace(plain, $"^{fillers} | {fillers}$", "").Trim();
        }

        return plain;
    }

    private static bool IsItem(string what, bool skyrim)
    {
        var (item, _) = PartnerGear.SplitCount(what);
        return PartnerGear.IsKnownItem(item)
               || (skyrim && PartnerGear.Plain(item).Split(' ')[0] is "pocao" or "pocoes" or "gazua" or "gazuas" or "ouro" or "moedas" or "comida" or "flechas" or "adaga" or "cajado" or "armadura" or "tocha" or "tochas");
    }
}
