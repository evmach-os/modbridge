// PartnerColors — a COR do corpo do parceiro: a opção "cor", a cor pedida pelo dono (lembrada em todos os mundos) e a
// cor automática. Só o corpo/roupa muda: a viseira, as expressões e a antena continuam como estão. Tudo por
// Companions.SetSkinAsync (a ação "expression" só com a cor, capacidade companion.control); a cor fica salva no mundo e
// todos os jogadores veem igual. Paleta (CompanionSkins.All): azul (a cor original do robô), vermelho, verde, amarelo,
// roxo, laranja, rosa e grafite.
//
// Qual cor ele usa, nesta ordem:
// 1. a opção "cor" (painel Opções do Studio, Compartilhado/PartnerOptions.cs), se não for "auto": ela MANDA — vale em
//    toda chegada, e o "!cor" (e, na versão com IA, o pedido pela conversa) responde que a cor se troca lá, como o
//    "!nome" com a opção "nome";
// 2. a cor PEDIDA pelo dono — "!cor vermelho" (Eventos/player.chat/OnChatCommand.cs) ou, na versão com IA, "muda tua
//    cor pra vermelho" (Compartilhado/PartnerIntents.cs) e a ferramenta mudar_cor (Cerebros/PartnerMind.cs), todos pelo
//    mesmo RequestAsync: fica no fato global "cor" (PartnerMemory.ColorKey) e vale em TODOS os mundos, como o nome.
//    "padrão", "normal" ou "original" = a cor original (azul), também lembrada; "!cor auto" esquece a pedida;
// 3. a AUTOMÁTICA: uma cor fixa por parceiro — a posição do nome dele na lista de nomes (Compartilhado/PartnerNames.cs;
//    um nome de fora da lista vale pelo hash) somada ao hash do ID do dono (FNV-1a: o mesmo número em toda execução),
//    na paleta. Com outros companheiros no mundo, pula as cores que eles já usam (sem cor = azul) e fica com a próxima
//    livre: cada parceiro de uma cor. Todas usadas, fica com a dele mesmo.
//
// Quando: ao chegar ou ser reencontrado (Acoes/Assincronas/SummonPartner.cs — o que acontece também a cada recarga,
// então mudar a opção "cor" no painel vale na hora) e quando o dono pede. Só chama o jogo quando a cor que ele mostra
// (EntityState.Skin, "" = a original) é OUTRA: nada de reenviar à toa. Vale até com ele desligado.
// Jogo sem as cores (ModBridge antigo: a ação é recusada) ou sem companion.control: um aviso no log, uma vez, e ele
// fica com a cor de antes — chamar o parceiro nunca falha por causa da cor.

public static class PartnerColors
{
    /// <summary>A cor automática (o valor "auto" da opção "cor" e do "!cor auto").</summary>
    public const string Auto = "auto";

    /// <summary>A paleta para as falas: "azul, vermelho, verde, amarelo, roxo, laranja, rosa, grafite".</summary>
    public static string Palette { get; } = string.Join(", ", CompanionSkins.All);

    /// <summary>"auto" (ou "automática"): a cor volta a ser escolhida pelo próprio parceiro.</summary>
    public static bool IsAuto(string? text) => PartnerGear.Plain(text) is Auto or "automatica" or "automatico" or "automatic";

    /// <summary>
    /// A cor que ele mostra, em palavras e para comparar: "" (sem cor) e "default" = "azul" (a original); um nome da
    /// paleta (ou apelido: "vermelha", "preto"), o nome da paleta.
    /// </summary>
    public static string Look(string? skin)
    {
        var text = (skin ?? string.Empty).Trim().ToLowerInvariant();
        var named = CompanionSkins.FromText(text);
        return text.Length == 0 || named == CompanionSkins.Default ? CompanionSkins.Azul : named ?? text;
    }

    /// <summary>
    /// A cor que ele deve ter agora e de onde ela vem (para o log): a opção "cor" (se não for "auto"), senão a pedida pelo
    /// dono (memória global), senão a automática — livre entre os OUTROS companheiros de <paramref name="all"/>.
    /// </summary>
    public static (string Color, string Source) Wanted(ScriptContext ctx, string companionId, string? ownerId, IEnumerable<EntityState> all)
    {
        if (PartnerOptions.Color(ctx) is { } chosen)
        {
            return (chosen, $"opção \"{PartnerOptions.ColorKey}\"");
        }

        if (PartnerMemory.RememberedColor(ctx) is { } remembered)
        {
            return (remembered, "pedida pelo dono, da memória global");
        }

        return (Choose(Partner.Name, ownerId, TakenBy(all, companionId)), "automática");
    }

    /// <summary>
    /// A cor automática: uma por parceiro, sempre a mesma — a posição de <paramref name="name"/> na lista de nomes (fora
    /// dela, o hash do nome) mais o hash do dono, na paleta. Se outro companheiro já usa essa cor
    /// (<paramref name="taken"/>, nomes da paleta), a próxima livre; todas usadas, a dele mesmo.
    /// </summary>
    public static string Choose(string name, string? ownerId, HashSet<string> taken)
    {
        var palette = CompanionSkins.All;
        var index = Array.FindIndex(PartnerNames.Pool, n => PartnerNames.Same(n, name));
        var own = index >= 0 ? (uint)index : PartnerNames.StableHash(name.Trim().ToLowerInvariant());
        var start = (int)(unchecked(own + PartnerNames.StableHash(ownerId ?? string.Empty)) % (uint)palette.Count);
        for (var i = 0; i < palette.Count; i++)
        {
            var candidate = palette[(start + i) % palette.Count];
            if (!taken.Contains(candidate))
            {
                return candidate;
            }
        }

        return palette[start]; // mais companheiros que cores: repete a dele
    }

    /// <summary>
    /// Ao chegar ou ser reencontrado: põe a cor que ele deve ter (Wanted) — só chama o jogo se a que ele mostra
    /// (<paramref name="partner"/>.Skin) for outra. <paramref name="all"/> = os companheiros da sessão (a lista do
    /// chamado). Nunca lança: o que falhar vira log (o aviso de jogo sem as cores sai uma vez só).
    /// </summary>
    public static async Task KeepAsync(ScriptContext ctx, EntityState partner, string ownerId, IEnumerable<EntityState> all, CancellationToken ct)
    {
        var (color, source) = Wanted(ctx, partner.Id, ownerId, all);
        if (Look(color) == Look(partner.Skin))
        {
            return;
        }

        if (await SendAsync(ctx, partner.Id, color, ct) is null)
        {
            ctx.Log.Info($"cor do parceiro: {Look(color)} ({source}).");
        }
    }

    /// <summary>
    /// O dono pediu uma cor ("!cor vermelho", "fica verde", a ferramenta mudar_cor da IA). <paramref name="requested"/> =
    /// o que ele escreveu — apelidos valem ("vermelha", "preto" = grafite, "padrão" = a original); "auto" esquece a cor
    /// pedida e volta à automática. Troca no jogo (só se for outra), guarda no fato global "cor" com a lembrança de quem
    /// pediu (<paramref name="by"/>) e devolve se deu certo, a cor e o que o parceiro fala. Com a opção "cor" escolhida,
    /// não troca (o painel manda, como no "!nome").
    /// </summary>
    public static async Task<(bool Ok, string? Color, string Line)> RequestAsync(
        ScriptContext ctx, string companionId, string? requested, string? by, CancellationToken ct)
    {
        if (PartnerOptions.Color(ctx) is { } fixedColor)
        {
            return (false, null, $"Minha cor vem das Opções do projeto ({Look(fixedColor)}): troque lá, no painel Opções.");
        }

        var text = (requested ?? string.Empty).Trim().Trim('"', '\'', '“', '”', '.', '!').Trim();
        if (text.Length == 0)
        {
            return (false, null, $"Qual cor? Ex.: !cor vermelho ({Palette}, padrão ou auto).");
        }

        var auto = IsAuto(text);
        var named = auto ? null : CompanionSkins.FromText(text);
        if (!auto && named is null)
        {
            return (false, null, $"Não conheço a cor \"{text}\". Tenho: {Palette} (ou padrão, ou auto).");
        }

        var all = await ListAsync(ctx, ct);
        var current = all.FirstOrDefault(c => c.Id == companionId) is { } me ? Look(me.Skin) : null; // nulo = não deu para ver
        var color = named ?? Choose(Partner.Name, Partner.OwnerId, TakenBy(all, companionId));
        if (!auto && current == Look(color) && PartnerMemory.RememberedColor(ctx) == color)
        {
            return (false, color, $"Eu já sou {current}.");
        }

        if (current != Look(color) && await SendAsync(ctx, companionId, color, ct) is { } error)
        {
            return (false, null, $"Não consegui mudar de cor: {error}.");
        }

        if (auto)
        {
            var forgot = PartnerMemory.ForgetColor(ctx);
            await PartnerMemory.SaveNowAsync(ctx, ct);
            ctx.Log.Info($"{by ?? "o dono"} devolveu a escolha da cor ao parceiro: automática, {Look(color)}{(forgot ? string.Empty : " (já era)")}.");
            return (true, color, $"Combinado: eu mesmo escolho a minha cor. Fico {Look(color)}.");
        }

        PartnerMemory.KeepColor(ctx, color, current, by);
        await PartnerMemory.SaveNowAsync(ctx, ct); // uma cor pedida não pode se perder
        ctx.Log.Info($"{by ?? "o dono"} trocou a cor do parceiro: {current ?? "?"} → {Look(color)} (memória global: vale em todos os mundos).");
        return (true, color, color == CompanionSkins.Default ? "Pronto, voltei à minha cor original." : $"Pronto, agora tô {Look(color)}.");
    }

    /// <summary>"!cor" sem cor: a cor de agora, de onde ela vem e, para o dono, como trocar.</summary>
    public static async Task<string> DescribeAsync(ScriptContext ctx, string companionId, bool forOwner, CancellationToken ct)
    {
        var all = await ListAsync(ctx, ct);
        var look = all.FirstOrDefault(c => c.Id == companionId) is { } me
            ? Look(me.Skin)
            : Look(Wanted(ctx, companionId, Partner.OwnerId, all).Color);
        var fixedColor = PartnerOptions.Color(ctx) is not null;
        var source = fixedColor ? "a cor das Opções do projeto"
            : PartnerMemory.RememberedColor(ctx) is not null ? (forOwner ? "a que você escolheu" : "a que o meu dono escolheu")
            : "escolhi sozinho";
        if (!forOwner)
        {
            return $"Tô {look} ({source}).";
        }

        return fixedColor
            ? $"Tô {look} ({source}): ela se troca lá, no painel Opções."
            : $"Tô {look} ({source}). Para trocar: !cor <cor> — {Palette}, padrão ou auto.";
    }

    // As cores dos OUTROS companheiros no mundo (vivos ou desligados; sem cor = azul).
    private static HashSet<string> TakenBy(IEnumerable<EntityState> all, string companionId) =>
        all.Where(c => c.Id != companionId && (c.Alive || Partner.IsShutDown(c)))
            .Select(c => Look(c.Skin))
            .ToHashSet(StringComparer.Ordinal);

    // Os companheiros da sessão; vazio se o jogo não responder agora (aí a cor vai sem conferir a de agora).
    private static async Task<IReadOnlyList<EntityState>> ListAsync(ScriptContext ctx, CancellationToken ct)
    {
        try
        {
            return await ctx.Session.Companions.ListAsync(ct);
        }
        catch (ModBridgeException)
        {
            return [];
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return [];
        }
    }

    // Manda a cor ao jogo. Nulo = deu certo; senão, o motivo (o log já foi escrito). Nunca lança, a não ser o
    // cancelamento do próprio script.
    private static async Task<string?> SendAsync(ScriptContext ctx, string companionId, string color, CancellationToken ct)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.CompanionControl))
        {
            Partner.WarnOnce(ctx, "semCor", "a sessão não tem companion.control: a cor do parceiro não muda.");
            return "aqui eu não consigo mudar de cor (falta companion.control)";
        }

        try
        {
            await ctx.Session.Companions.SetSkinAsync(companionId, color, ct);
            return null;
        }
        catch (ModBridgeException ex) when (ex is CapabilityMissingException or ModBridgeInvalidArgumentException)
        {
            // O jogo não tem as cores (ModBridge antigo: a expressão só com a cor é recusada) ou o servidor não deixa.
            Partner.WarnOnce(
                ctx,
                "semCor",
                $"o jogo não muda a cor do parceiro ({ex.Message}); precisa de um ModBridge com as cores do parceiro no jogo "
                + "(ou no servidor). Ele fica com a cor de antes.");
            return "este jogo não muda a minha cor (precisa de um ModBridge mais novo)";
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"não deu para trocar a cor do parceiro agora ({ex.Message}).");
            return $"o jogo não deixou agora ({ex.Message})";
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            ctx.Log.Debug("o jogo demorou a responder à troca de cor.");
            return "o jogo demorou a responder";
        }
        catch (ArgumentException ex)
        {
            ctx.Log.Debug($"cor recusada pelo SDK: {ex.Message}");
            return $"não conheço essa cor ({ex.Message})";
        }
    }
}
