// PartnerNames — o NOME PRÓPRIO do parceiro: a lista de "nomes de IA", a escolha, as regras de um nome novo, o rótulo
// em cima dele e a troca de nome. O "!nome" do chat (Eventos/player.chat/OnChatCommand.cs) e, na versão com IA, a
// ferramenta mudar_nome (Cerebros/PartnerMind.cs) passam pelo mesmo RenameAsync.
//
// - Escolha: na primeira vez, um nome da lista pelo ID do dono (o mesmo dono ganha sempre o mesmo nome) — e, se outro
//   companheiro da sessão já usa esse nome, o próximo livre da lista: ninguém repete nome no mesmo mundo.
// - NOMES SEM REPETIR (KeepUniqueAsync, a cada 5 s com o Principal): o nome vale em todos os mundos, então dois PCs na
//   mesma LAN podem chegar com dois "Nova". Se o jogo mostra outro companheiro, de OUTRO dono, com o mesmo nome, um dos
//   dois troca por um livre da lista — sempre o mesmo lado (desempate pelo ID do dono, o maior troca; sem o dono do
//   outro, pelo ID da entidade), para os dois PCs não trocarem juntos. A troca passa pelo mesmo caminho do "!nome"
//   (memória global + rótulo), ele avisa numa frase e lembra. Com o nome fixado na opção "nome", não troca: avisa.
// - Memória: o nome fica no fato global "nome" (PartnerMemory.NameKey) e vale em TODOS os mundos; um parceiro novo (o
//   anterior caiu) volta com o mesmo nome. A CHAVE da memória continua "Parceiro" (Partner.MemoryName): trocar o nome
//   não apaga nada do que ele lembra. Cada troca vira lembrança ("Pedro me deu o nome Aurora (antes eu era Nova).").
// - Rótulo (o nome em cima dele): sozinho no mundo → "Nova"; com mais jogadores (LAN, servidor) → "Nova (Pedro)",
//   para todo mundo saber de quem ele é. O Principal reavalia a cada 5 s (junto com os encontros) e só chama o jogo
//   (Companions.RenameAsync, protocolo 1.5) quando o rótulo muda. Jogo sem a ação "rename" (ModBridge antes do 0.3.5):
//   um aviso, e ele continua se chamando assim nas falas e na memória — só o nome em cima dele não muda.
// - Trocar: "!nome Aurora" (só o dono; de 1 a 20 letras, sem parênteses — no rótulo eles mostram o dono). Ele fala o
//   nome novo e atende por ele no chat: "Aurora, !seguir" vale como "!seguir", e chamar "Aurora" faz ele responder.
// - O apelido "parceiro" só vale na boca do DONO (cada jogador chama o seu de "parceiro"); os outros jogadores o chamam
//   pelo nome próprio (Compartilhado/PartnerHearing.cs: quem ele ouve).
// - Opção "nome" (painel Opções do Studio, Compartilhado/PartnerOptions.cs): preenchida, ela MANDA — é o nome dele em
//   todo começo, e o "!nome" responde que o nome se troca lá.

using System.Text;

public static class PartnerNames
{
    /// <summary>Os "nomes de IA": curtos e fáceis de falar em português.</summary>
    public static readonly string[] Pool =
    [
        "Nova", "Kai", "Íris", "Theo", "Luma", "Órion", "Zara", "Ravi", "Vega", "Atlas", "Nyx", "Sol", "Jade", "Echo",
        "Lyra", "Bento", "Dante", "Maia", "Pixel", "Rúbi", "Tito", "Yara", "Zion", "Aurora", "Juno", "Nico", "Lua", "Faísca",
    ];

    /// <summary>Tamanho máximo de um nome escolhido pelo dono.</summary>
    public const int MaxLength = 20;

    /// <summary>Tamanho máximo do rótulo em cima dele (o jogo recusa mais que isto).</summary>
    public const int MaxLabelLength = 32;

    /// <summary>A palavra que também o chama no chat, além do nome.</summary>
    public const string Nickname = "parceiro";

    /// <summary>
    /// Um nome da lista pelo ID do dono (sempre o mesmo para o mesmo dono); se já estiver em uso por outro companheiro
    /// (<paramref name="taken"/>: os nomes ou rótulos dos OUTROS companheiros da sessão), o próximo livre.
    /// </summary>
    public static string Choose(string? ownerId, IEnumerable<string?> taken)
    {
        var used = taken
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => Fold(BaseOf(n)))
            .ToHashSet(StringComparer.Ordinal);
        var start = (int)(StableHash(ownerId ?? string.Empty) % (uint)Pool.Length);
        for (var i = 0; i < Pool.Length; i++)
        {
            var candidate = Pool[(start + i) % Pool.Length];
            if (!used.Contains(Fold(candidate)))
            {
                return candidate;
            }
        }

        return Pool[start]; // mais companheiros que nomes: repete o do dono
    }

    /// <summary>
    /// Um nome novo pedido pelo dono, limpo ("  Dona   Benta " → "Dona Benta", sem aspas), ou o motivo de não valer: de
    /// 1 a 20 letras, sem parênteses (no rótulo eles mostram o dono) e sem começar com "!" (seria um comando).
    /// </summary>
    public static (string? Name, string? Error) Clean(string? text)
    {
        var trimmed = (text ?? string.Empty).Trim().Trim('"', '\'', '“', '”', '«', '»').Trim();
        var name = string.Join(' ', trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (name.Length == 0)
        {
            return (null, "Qual nome? Ex.: !nome Aurora");
        }

        if (name.Length > MaxLength)
        {
            return (null, $"Esse é comprido demais: o nome pode ter até {MaxLength} letras.");
        }

        if (name.Contains('(') || name.Contains(')'))
        {
            return (null, "Sem parênteses no nome: eles mostram o meu dono quando tem mais gente no mundo.");
        }

        if (name.StartsWith('!') || name.Any(char.IsControl))
        {
            return (null, "Esse nome não dá. Tenta outro?");
        }

        return (name, null);
    }

    /// <summary>
    /// O rótulo em cima dele: só <paramref name="name"/>, ou "Nova (Pedro)" com o dono quando há mais jogadores no mundo.
    /// Até 32 letras (o jogo recusa mais): um nome de dono comprido é cortado.
    /// </summary>
    public static string Label(string name, string? owner, bool withOwner)
    {
        var who = (owner ?? string.Empty).Trim();
        var room = MaxLabelLength - name.Length - 3; // " (" e ")"
        if (!withOwner || who.Length == 0 || room < 3)
        {
            return name;
        }

        return $"{name} ({(who.Length > room ? who[..room] : who)})";
    }

    /// <summary>O nome sem o dono: "Nova (Pedro)" → "Nova".</summary>
    public static string BaseOf(string? label)
    {
        var text = (label ?? string.Empty).Trim();
        var open = text.LastIndexOf(" (", StringComparison.Ordinal);
        return open > 0 && text.EndsWith(')') ? text[..open].TrimEnd() : text;
    }

    /// <summary>Mesmo nome, sem diferenciar maiúsculas nem acentos ("iris" = "Íris").</summary>
    public static bool Same(string? a, string? b) =>
        a is not null && b is not null && Fold(a.Trim()) == Fold(b.Trim());

    /// <summary>
    /// A mensagem chama o parceiro: pelo nome ("ô Nova, vem cá") ou — só do dono (<paramref name="fromOwner"/>) — por
    /// "parceiro" (palavra inteira). "Parceiro, vem cá" de outro jogador é com o parceiro DELE.
    /// </summary>
    public static bool Calls(string? text, string name, bool fromOwner) =>
        HasWord(text, name) || (fromOwner && HasWord(text, Nickname));

    /// <summary>
    /// Comando com o nome na frente: "Nova, !seguir" (ou, do dono, "parceiro: !seguir") → ("!seguir", endereçado). Sem
    /// um comando depois do nome, devolve o texto como veio (não endereçado).
    /// </summary>
    public static (string Text, bool Named) Address(string text, string name, bool fromOwner)
    {
        foreach (var call in fromOwner ? new[] { name, Nickname } : [name])
        {
            if (!StartsWithWord(text, call))
            {
                continue;
            }

            var rest = text[call.Length..].TrimStart(' ', ',', ':', ';', '-');
            if (rest.StartsWith('!'))
            {
                return (rest, true);
            }
        }

        return (text, false);
    }

    /// <summary>O texto sem o nome na frente de um comando (<see cref="Address"/>; padrão: como o dono fala).</summary>
    public static string WithoutAddress(string text, string name, bool fromOwner = true) => Address(text, name, fromOwner).Text;

    /// <summary>
    /// O nome dele ao chegar ou ser reencontrado: o da memória global; na primeira vez, um da lista — pelo dono e livre
    /// entre os OUTROS companheiros da sessão (<paramref name="others"/>) —, que vai para a memória. Um nome lembrado
    /// fica aqui; se outro parceiro do mundo também o usa, quem resolve é o KeepUniqueAsync (um dos dois troca).
    /// </summary>
    public static string Settle(ScriptContext ctx, string ownerId, IEnumerable<string?> others)
    {
        var name = PartnerMemory.RememberedName(ctx);
        if (PartnerOptions.Name(ctx) is { } chosen)
        {
            // O nome das Opções manda: vale desde já e vai para a memória (com a lembrança da troca).
            if (!Same(chosen, name))
            {
                PartnerMemory.KeepName(ctx, chosen, name, by: null);
                ctx.Log.Info($"o parceiro se chama {chosen} (opção \"{PartnerOptions.NameKey}\"; antes: {name ?? "sem nome"}).");
            }

            name = chosen;
        }
        else if (name is null)
        {
            name = Choose(ownerId, others);
            PartnerMemory.KeepName(ctx, name, old: null, by: null);
            ctx.Log.Info($"o parceiro ganhou um nome da lista: {name} (fica na memória global: vale em todos os mundos).");
        }

        Partner.SetName(name);
        return name;
    }

    /// <summary>
    /// Confere o rótulo em cima dele (sozinho no mundo: "Nova"; com mais jogadores: "Nova (Pedro)") e só chama o jogo
    /// quando ele muda. <paramref name="players"/> nulo = pergunta ao jogo quantos jogadores há. Nunca lança: o que
    /// falhar fica para a próxima conferida (o Principal confere a cada 5 s).
    /// </summary>
    public static async Task KeepLabelAsync(ScriptContext ctx, string companionId, int? players, CancellationToken ct)
    {
        string? label = null;
        try
        {
            var count = players ?? (await ctx.Session.Player.GetPlayersAsync(ct)).Count;
            label = Label(Partner.Name, Partner.OwnerName, count > 1);
            if (label == Partner.Label)
            {
                return;
            }

            await ctx.Session.Companions.RenameAsync(companionId, label, ct);
            Partner.Label = label;
            ctx.Log.Info(count > 1 ? $"rótulo do parceiro: \"{label}\" ({count} jogadores no mundo)." : $"rótulo do parceiro: \"{label}\".");
        }
        catch (ModBridgeException ex) when (ex is CapabilityMissingException or ModBridgeInvalidArgumentException)
        {
            // O jogo não tem a ação "rename" (protocolo 1.4 ou antes: o shim antigo não reconhece a ação) ou não deixa:
            // não insiste até o rótulo mudar de novo.
            if (label is not null)
            {
                Partner.Label = label;
            }

            Partner.WarnOnce(
                ctx,
                "semRenomear",
                $"o jogo não troca o nome em cima do parceiro ({ex.Message}); precisa do ModBridge 0.3.5 (protocolo 1.5) no "
                + $"jogo (ou no servidor). Ele continua se chamando {Partner.Name} nas falas e na memória.");
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"não deu para trocar o rótulo agora ({ex.Message}); tento de novo em instantes.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            ctx.Log.Debug("o jogo demorou a responder à troca de rótulo; tento de novo em instantes.");
        }
    }

    /// <summary>
    /// O dono pediu um nome novo ("!nome Aurora" ou a ferramenta mudar_nome da IA): valida, confere se outro companheiro
    /// da sessão já usa, guarda na memória global (fato "nome" + lembrança de quem deu, <paramref name="by"/>) e troca o
    /// rótulo em cima dele. Devolve se deu certo e o que o parceiro fala.
    /// </summary>
    public static async Task<(bool Ok, string Line)> RenameAsync(ScriptContext ctx, string companionId, string? requested, string? by, CancellationToken ct)
    {
        if (PartnerOptions.Name(ctx) is { } fixedName)
        {
            return (false, $"Meu nome vem das Opções do projeto ({fixedName}): troque lá, no painel Opções.");
        }

        var (name, error) = Clean(requested);
        if (name is null)
        {
            return (false, error ?? "Não entendi o nome.");
        }

        var old = Partner.Name;
        if (name == old)
        {
            return (false, $"Eu já me chamo {old}.");
        }

        if (await UsedByAnotherAsync(ctx, companionId, name, ct))
        {
            return (false, $"Já tem outro companheiro chamado {name} por aqui. Escolhe outro nome?");
        }

        Partner.SetName(name);
        PartnerMemory.KeepName(ctx, name, old, by);
        await PartnerMemory.SaveNowAsync(ctx, ct); // um nome não pode se perder
        ctx.Log.Info($"{by ?? "o dono"} trocou o nome do parceiro: {old} → {name}.");
        await KeepLabelAsync(ctx, companionId, null, ct);
        return (true, by is null
            ? $"{name}? Gostei. Pode me chamar assim no chat."
            : $"{name}? Gostei. Pode me chamar assim no chat.");
    }

    /// <summary>Um companheiro que o jogo mostra: o nome (sem o dono), o ID do dono (vazio = não informado) e o ID dele.</summary>
    public sealed record NamedCompanion(string Name, string? OwnerId, string Id);

    /// <summary>
    /// Outro companheiro, de OUTRO dono, com o nome <paramref name="myName"/>? Devolve o primeiro (pelo ID) e se é o MEU
    /// que troca: o desempate é o mesmo nos dois PCs — o de ID de dono maior troca; sem o dono de um dos dois, o de ID de
    /// entidade maior. Nulo = nenhum repetido.
    /// </summary>
    public static (NamedCompanion Other, bool MineYields)? Clash(string myName, string? myOwnerId, string myId, IEnumerable<NamedCompanion> others)
    {
        foreach (var other in others.Where(o => o.Id != myId && Same(o.Name, myName)).OrderBy(o => o.Id, StringComparer.Ordinal))
        {
            if (!string.IsNullOrEmpty(other.OwnerId) && other.OwnerId == myOwnerId)
            {
                continue; // outro companheiro MEU (o chamar-parceiro reaproveita um só): não é conflito de nome
            }

            var mineYields = !string.IsNullOrEmpty(other.OwnerId) && !string.IsNullOrEmpty(myOwnerId)
                ? string.CompareOrdinal(myOwnerId, other.OwnerId) > 0
                : string.CompareOrdinal(myId, other.Id) > 0;
            return (other, mineYields);
        }

        return null;
    }

    /// <summary>O dono de um companheiro (extra["owner"]), ou nulo.</summary>
    public static string? OwnerOf(EntityState companion) =>
        companion.Extra.TryGetValue("owner", out var value) && value.AsString() is { Length: > 0 } owner ? owner : null;

    /// <summary>
    /// NOMES SEM REPETIR (veja o topo): outro parceiro no mundo com o mesmo nome → o lado que perde o desempate troca por
    /// um nome livre da lista (memória global + rótulo, como o "!nome"), avisa numa frase e lembra. Nome fixado na opção
    /// "nome": não troca, só avisa (no log e, uma vez, no chat). Nunca lança: o que falhar fica para a próxima conferida.
    /// </summary>
    public static async Task KeepUniqueAsync(ScriptContext ctx, string companionId, string ownerId, CancellationToken ct)
    {
        IReadOnlyList<EntityState> all;
        try
        {
            all = await ctx.Session.Companions.ListAsync(ct);
        }
        catch (ModBridgeException)
        {
            return;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return;
        }

        var others = all.Where(c => c.Alive && c.Id != companionId)
            .Select(c => new NamedCompanion(BaseOf(c.Name), OwnerOf(c), c.Id))
            .ToList();
        var old = Partner.Name;
        if (Clash(old, ownerId, companionId, others) is not { } clash)
        {
            return;
        }

        if (PartnerOptions.Name(ctx) is not null)
        {
            Partner.WarnOnce(ctx, "nomeRepetido:" + old,
                $"outro parceiro no mundo também se chama {old}, mas o nome vem da opção \"{PartnerOptions.NameKey}\": não troco. Troque lá para diferenciar.");
            if (Partner.FirstWarning("nomeRepetidoChat:" + old))
            {
                await PartnerTalk.SayAsync(ctx, companionId, $"Tem outro {old} por aqui. Meu nome vem das Opções, troca lá se quiser diferenciar.", ct);
            }

            return;
        }

        if (!clash.MineYields)
        {
            ctx.Log.Debug($"outro parceiro também se chama {old} ({clash.Other.Id}); pelo desempate, quem troca é o outro.");
            return;
        }

        var next = Choose(ownerId, others.Select(o => o.Name).Append(old));
        if (Same(next, old))
        {
            ctx.Log.Info($"outro parceiro também se chama {old}, mas não há nome livre na lista; fico com este.");
            return;
        }

        Partner.SetName(next);
        PartnerMemory.KeepName(ctx, next, old, by: null);
        PartnerMemory.Note(ctx, $"Encontrei outro parceiro chamado {old} neste mundo e passei a me chamar {next}.", "nome", 0.6);
        await PartnerMemory.SaveNowAsync(ctx, ct); // um nome não pode se perder
        ctx.Log.Info($"nome repetido: outro parceiro ({clash.Other.Id}, dono {clash.Other.OwnerId ?? "?"}) também se chama {old}; agora este é {next}.");
        await KeepLabelAsync(ctx, companionId, null, ct);
        await PartnerTalk.SayAsync(ctx, companionId, $"Já tem outro {old} por aqui, então agora eu sou {next}.", ct);
    }

    // Outro companheiro da sessão (de outro jogador, ou de outro projeto) já usa este nome?
    private static async Task<bool> UsedByAnotherAsync(ScriptContext ctx, string companionId, string name, CancellationToken ct)
    {
        try
        {
            var all = await ctx.Session.Companions.ListAsync(ct);
            return all.Any(c => c.Alive && c.Id != companionId && Same(BaseOf(c.Name), name));
        }
        catch (ModBridgeException)
        {
            return false; // sem a lista agora: não dá para conferir, então vale
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return false;
        }
    }

    // A palavra (ou o nome, mesmo com espaço) aparece inteira no texto, sem diferenciar maiúsculas nem acentos.
    private static bool HasWord(string? text, string word)
    {
        var haystack = Fold(text ?? string.Empty);
        var needle = Fold(word);
        if (needle.Length == 0)
        {
            return false;
        }

        for (var at = haystack.IndexOf(needle, StringComparison.Ordinal); at >= 0; at = haystack.IndexOf(needle, at + 1, StringComparison.Ordinal))
        {
            var end = at + needle.Length;
            if ((at == 0 || !char.IsLetterOrDigit(haystack[at - 1])) && (end == haystack.Length || !char.IsLetterOrDigit(haystack[end])))
            {
                return true;
            }
        }

        return false;
    }

    // O texto começa com a palavra inteira ("Nova, ..." sim; "Novato" não).
    private static bool StartsWithWord(string text, string word)
    {
        var folded = Fold(text);
        var needle = Fold(word);
        return needle.Length > 0
               && folded.StartsWith(needle, StringComparison.Ordinal)
               && (folded.Length == needle.Length || !char.IsLetterOrDigit(folded[needle.Length]));
    }

    // Minúsculas e sem acento, LETRA A LETRA ("Íris" → "iris"): o tamanho não muda, então as posições achadas valem no
    // texto original.
    private static string Fold(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            var plain = c < 128 || char.IsSurrogate(c) ? c : c.ToString().Normalize(NormalizationForm.FormD)[0];
            sb.Append(char.ToLowerInvariant(plain));
        }

        return sb.ToString();
    }

    /// <summary>
    /// FNV-1a de 32 bits: o mesmo número em toda execução (string.GetHashCode muda cada vez que o programa abre). Escolhe
    /// o nome da lista pelo dono e, na cor automática (Compartilhado/PartnerColors.cs), a cor.
    /// </summary>
    public static uint StableHash(string text)
    {
        var hash = 2166136261u;
        foreach (var c in text)
        {
            hash = unchecked((hash ^ c) * 16777619u);
        }

        return hash;
    }
}
