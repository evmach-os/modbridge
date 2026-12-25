// PartnerHearing — QUEM o parceiro ouve no chat (a conversa do cérebro e os comandos "!"), sobretudo com mais gente no
// mundo (LAN, servidor), onde cada jogador pode ter o seu parceiro — cada um no PC do dono, com o motor-llm de lá.
//
// Conversa (Cerebros/PartnerMind.cs, ShouldWake):
// - SOZINHO no mundo (ou a lista de jogadores ainda não lida): todo chat do dono é com ele;
// - com MAIS GENTE, o chat do dono acorda o cérebro quando:
//     a) chama o parceiro: pelo nome próprio ("Nova, ...") ou por "parceiro" — o apelido só vale do DONO;
//     b) é uma ORDEM que o reconhecedor entende ("procura ferro", "vem cá", "fica aí" — Compartilhado/PartnerIntents.cs);
//     c) é CONTINUAÇÃO de conversa: o dono falou com ele, ou ele com o dono, há menos de ConversationWindow (60 s);
//   fora disso, o chat do dono é com os outros jogadores e ele não se mete;
// - de OUTRO jogador: só pelo nome próprio ("Nova, ..."). "Parceiro, vem cá" de outro jogador é com o parceiro DELE.
// Comandos "!" (Eventos/player.chat/OnChatCommand.cs): os do dono, sempre; os liberados para os outros (!lembra,
// !lugares, !inventario, !nome e !cor sem argumento) só com o nome dele na frente ("Nova, !lugares") quando há mais
// gente — sem o nome, quem responde é o parceiro de quem digitou, não todos os parceiros do mundo de uma vez.

public static class PartnerHearing
{
    /// <summary>O dono e o parceiro conversaram há menos que isto = o próximo chat do dono ainda é com ele.</summary>
    public static readonly TimeSpan ConversationWindow = TimeSpan.FromSeconds(60);

    private static readonly object Sync = new();
    private static DateTimeOffset _lastExchange = DateTimeOffset.MinValue;

    /// <summary>
    /// O chat acorda o cérebro? <paramref name="fromOwner"/> = quem escreveu é o dono; <paramref name="players"/> =
    /// jogadores no mundo (0 = ainda não leu: conta como sozinho); <paramref name="inConversation"/> = o dono e ele
    /// conversaram há pouco (<see cref="InConversation"/>); <paramref name="places"/>, <paramref name="playerNames"/> e
    /// <paramref name="longTasks"/> vão para o reconhecedor de ordens (PartnerIntents.Recognize).
    /// </summary>
    public static bool Wakes(
        string message,
        string partnerName,
        bool fromOwner,
        int players,
        bool inConversation,
        IEnumerable<string> places,
        IEnumerable<string> playerNames,
        bool longTasks)
    {
        if (PartnerNames.Calls(message, partnerName, fromOwner))
        {
            return true; // chamado pelo nome (ou, o dono, por "parceiro")
        }

        if (!fromOwner)
        {
            return false;
        }

        return players <= 1 || inConversation || IsOrder(message, partnerName, places, playerNames, longTasks);
    }

    /// <summary>A frase do dono é uma ordem que o reconhecedor entende ("procura ferro", "vem cá")?</summary>
    public static bool IsOrder(string message, string partnerName, IEnumerable<string> places, IEnumerable<string> playerNames, bool longTasks) =>
        PartnerIntents.Recognize(message, partnerName, places, playerNames, longTasks) is not null;

    /// <summary>
    /// A ordem do dono (chat ou voz) que sai NA HORA, sem esperar a IA, como o comando "!" equivalente; nulo = é conversa,
    /// do cérebro. As frases curtas (Compartilhado/PartnerSpoken.cs) e, no Minecraft, as do reconhecedor de ordens
    /// (Compartilhado/PartnerIntents.cs: "procura ferro", "me dá 1 pão"). Pergunta e citação ficam com a IA. Com mais gente
    /// no mundo, vale quem ele ouve (<see cref="Wakes"/>). O chat e o cérebro perguntam aqui: ou um age, ou o outro.
    /// </summary>
    public static string? FastOrder(ScriptContext ctx, GameEvent e)
    {
        var spoken = e.Is(EventTypes.PlayerVoice);
        if (!spoken && e.SourceId != Partner.OwnerId)
        {
            return null;
        }

        var message = (e.GetString(spoken ? "text" : "message") ?? string.Empty).Trim();
        var longTasks = ctx.Session.Capabilities.Has(CapabilityNames.CompanionDig);
        var order = PartnerSpoken.Fast(ctx, e) ?? (PartnerGame.IsMinecraft ? IntentCommand(message, Partner.Name, PartnerMemory.PlaceNames(ctx), Partner.PlayerNames, longTasks) : null);
        return order is null || spoken || Wakes(message, Partner.Name, fromOwner: true, Partner.PlayerCount, InConversation, PartnerMemory.PlaceNames(ctx), Partner.PlayerNames, longTasks)
            ? order
            : null;
    }

    /// <summary>A ordem do PartnerIntents como comando "!" (testável); nulo = nenhuma, ou uma pergunta/citação.</summary>
    public static string? IntentCommand(string message, string partnerName, IEnumerable<string> places, IEnumerable<string> playerNames, bool longTasks)
    {
        if (message.IndexOfAny(['"', '“', '”', '«', '»']) >= 0
            || PartnerIntents.Recognize(message, partnerName, places, playerNames, longTasks) is not { } intent)
        {
            return null;
        }

        // "o que você tem?" é pergunta, e a resposta é a lista: não precisa da IA.
        return message.Contains('?') && intent.Kind != PartnerIntentKind.Inventory ? null : intent.ToCommand(PartnerIntents.IsCall(message));
    }

    /// <summary>
    /// Um comando "!" é com ESTE parceiro? Do dono, sempre; de outro jogador, com o nome dele na frente
    /// (<paramref name="named"/>) — ou sozinho no mundo (<paramref name="players"/> ≤ 1: ninguém mais tem parceiro).
    /// </summary>
    public static bool CommandForMe(bool fromOwner, bool named, int players) => fromOwner || named || players <= 1;

    /// <summary>O dono e o parceiro acabaram de se falar (abre a janela da conversa).</summary>
    public static void MarkConversation()
    {
        lock (Sync)
        {
            _lastExchange = DateTimeOffset.UtcNow;
        }
    }

    /// <summary>O dono e o parceiro se falaram há menos de <see cref="ConversationWindow"/>?</summary>
    public static bool InConversation
    {
        get
        {
            lock (Sync)
            {
                return DateTimeOffset.UtcNow - _lastExchange < ConversationWindow;
            }
        }
    }
}
