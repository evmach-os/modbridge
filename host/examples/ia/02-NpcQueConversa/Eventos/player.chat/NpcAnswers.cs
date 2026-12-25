// NpcAnswers — ação de evento "player.chat": o NPC mais perto de quem escreveu responde, pela IA local, LEMBRANDO de
// quem é a pessoa e do que já foi dito.
//
// Cada NPC tem duas lembranças:
// - a SUA conversa no motor-llm (nome "npc-<id>"): o modelo lembra o que já foi dito com aquele NPC, e cada fala nova
//   paga só o que é novo — mas ela some quando o motor fecha;
// - a SUA MEMÓRIA persistente: ctx.Memory("<nome> (<id>)"), deste mundo (o nome sozinho não serve: dois aldeões
//   "Villager" não podem dividir lembranças). Cada fala vira um episódio sobre quem falou ("Ana disse "oi"; respondi
//   "..."."), e cada pessoa tem uma relação: afinidade de -1 a 1, encontros (uma conversa nova depois de 5 min sem
//   falar com ele) e notas. Fica em .state/memoria/<mundo>/ e sobrevive a tudo — o motor fechado, o jogo, o PC.
// O pedido leva a memória: WithMemory(memoria, about: quem falou) põe no contexto a seção "Memória de <NPC>" (se já
// conhece a pessoa, o que acha dela, o que conversaram, e as lembranças ligadas à mensagem). E a IA recebe as
// ferramentas de memória: "opiniao" (gentil → afinidade sobe; grosseiro → desce), "anotar", "lembrar" e
// "guardar_fato".
//
// A conversa usa o perfil "rapido" (Qwen3.5-0.8B na gpu:1); se ele não estiver disponível (ou não tiver ferramentas),
// a reserva do manifesto ("fallback": ["visao"]) responde no lugar — o script não muda nada.
// Sem o motor-llm: frase pronta (as três de sempre, em rodízio, para quem ele ainda não conhece; com o nome e o humor,
// para quem já conhece) e a opinião por uma regra simples de palavras (ByRule). A memória é escrita do mesmo jeito.
//
// e.SourceId = quem escreveu; data "message" = o texto. Mensagens que começam com "/" (comandos) e as da própria
// IA ("[IA] ...") são ignoradas.

using ModBridge.Memory;

[OnEvent("player.chat")]
public sealed class NpcAnswers : IEventHandler
{
    private const double TalkRadius = 12;

    /// <summary>Sem falar com o NPC por este tempo, a próxima fala conta como um encontro novo.</summary>
    private static readonly TimeSpan NewMeetingAfter = TimeSpan.FromMinutes(5);

    private static readonly string[] Canned =
    [
        "Hm? Fala mais devagar, viajante.",
        "Bom dia! Hoje está tudo calmo por aqui.",
        "Se procura trabalho, fale com o guarda.",
    ];

    // A regra sem IA: palavras (sem acento, minúsculas) que deixam o NPC mais ou menos simpático com quem falou.
    private static readonly string[] KindWords =
        ["obrigado", "obrigada", "valeu", "por favor", "bom dia", "boa tarde", "boa noite", "ola", "oi", "amigo", "legal"];

    private static readonly string[] RudeWords =
        ["idiota", "burro", "chato", "cala a boca", "feio", "otario", "lixo", "inutil", "some daqui"];

    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var message = e.GetString("message")?.Trim();
        if (string.IsNullOrEmpty(message) || message.StartsWith('/') || message.StartsWith("[IA]", StringComparison.Ordinal))
        {
            return;
        }

        var caps = ctx.Session.Capabilities;
        if (!caps.Has(CapabilityNames.PlayerQuery) || !caps.Has(CapabilityNames.NpcQuery))
        {
            ctx.Log.Debug("sem player.query/npc.query: não dá para achar o NPC mais perto.");
            return;
        }

        var ct = ctx.CancellationToken;
        try
        {
            var speaker = await ctx.Session.Player.GetAsync(e.SourceId, ct);
            var npcs = await ctx.Session.Npcs.ListAsync(near: speaker.Position, radius: TalkRadius, ct: ct);
            var npc = npcs.Where(n => n.Alive && !n.IsHostile).OrderBy(n => n.DistanceTo(speaker)).FirstOrDefault();
            if (npc is null)
            {
                ctx.Log.Info($"ninguém a até {TalkRadius:0} m para responder a \"{message}\".");
                return;
            }

            var name = string.IsNullOrEmpty(npc.Name) ? npc.Type : npc.Name;
            var who = string.IsNullOrWhiteSpace(speaker.Name) ? (string.IsNullOrEmpty(speaker.Id) ? "jogador" : speaker.Id) : speaker.Name.Trim();

            // A memória DESTE NPC neste mundo. "before" = a relação antes desta fala (0 encontros = não conhece).
            var memory = ctx.Memory($"{name} ({ShortId(npc.Id)})");
            var before = memory.About(who);
            if (IsNewMeeting(ctx, npc.Id, who))
            {
                memory.Met(who);
            }

            var canned = CannedReply(ctx, who, before);

            // Uma conversa por NPC (o motor guarda o histórico) + a memória sobre quem falou + as ferramentas de memória.
            var request = ctx.Ai("rapido").Conversation($"npc-{npc.Id}", Persona(name, npc.Type))
                .Prompt($"{who} disse: \"{message}\"")
                .WithMemory(memory, about: who)
                .WithGameTools(GameToolset.Empty(ctx.Session).WithMemory(memory));

            string reply;
            string opinion;
            try
            {
                var result = await request.SendAsync(ct);
                reply = (result.Text ?? string.Empty).Trim();
                opinion = result.ToolCalls.Any(c => c.Name == "opiniao") ? "a IA mudou a opinião" : "a IA não mudou a opinião";
            }
            catch (AiException ex)
            {
                // Sem IA: frase pronta e a opinião pela regra simples.
                reply = canned;
                opinion = "regra: " + ApplyRule(memory, who, message);
                if (ctx.Time.Every("semIa", TimeSpan.FromMinutes(1)))
                {
                    ctx.Log.Info($"a IA local não respondeu ({ex.Message}): frases prontas e opinião por regra.");
                }
            }

            if (reply.Length == 0)
            {
                reply = canned;
            }

            // A fala vira lembrança sobre quem falou (o que a pessoa disse e o que o NPC respondeu).
            memory.Remember($"{who} disse \"{Short(message)}\"; respondi \"{Short(reply)}\".", kind: "conversa", about: [who], importance: 0.4, source: "chat");
            var after = memory.About(who);
            ctx.Log.Info($"{name}: {reply}");
            ctx.Log.Info($"{name} sobre {who}: afinidade {after.Affinity:+0.00;-0.00;0}, {after.Meetings} encontro(s), {memory.EpisodeCount} lembrança(s) ({opinion}).");

            if (caps.Has(CapabilityNames.NpcLookAt) && !string.IsNullOrEmpty(speaker.Id))
            {
                await ctx.Session.Npcs.LookAtEntityAsync(npc.Id, speaker.Id, ct);
            }

            if (caps.Has(CapabilityNames.NpcSay))
            {
                await ctx.Session.Npcs.SayAsync(npc.Id, reply, ct: ct);
            }
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"o NPC não conseguiu responder: {ex.Message}");
        }
    }

    private static string Persona(string name, string type) =>
        $"Você é {name} ({type}), um personagem de um jogo. Responda ao jogador em português, com no máximo duas "
        + "frases curtas, no seu jeito. A seção \"Memória de ...\" diz o que você lembra de quem está falando (se já se "
        + "conhecem, o que acha da pessoa, o que conversaram): use isso e chame a pessoa pelo nome, sem inventar "
        + "lembranças. Se a pessoa for gentil ou grosseira com você, chame a ferramenta opiniao antes de responder. "
        + "Fale só a sua fala: sem aspas, sem narrar ações, sem emojis.";

    /// <summary>Frase pronta: o rodízio de sempre para quem o NPC não conhece; com o nome e o humor para quem conhece.</summary>
    private static string CannedReply(ScriptContext ctx, string who, Relationship before)
    {
        var n = ctx.State.Increment("falas");
        if (before.Meetings == 0)
        {
            return Canned[(int)((n - 1) % Canned.Length)];
        }

        return before.Affinity switch
        {
            >= 0.3 => $"{who}! Sempre bom te ver por aqui.",
            <= -0.3 => $"Hmpf. O que você quer agora, {who}?",
            _ => $"De novo por aqui, {who}?",
        };
    }

    /// <summary>Uma conversa nova (para contar o encontro) se a pessoa não falava com este NPC havia 5 min.</summary>
    private static bool IsNewMeeting(ScriptContext ctx, string npcId, string who)
    {
        var key = $"conversa:{npcId}:{who}";
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var last = ctx.State.Get(key, 0L);
        ctx.State.Set(key, now);
        return last == 0 || now - last > (long)NewMeetingAfter.TotalMilliseconds;
    }

    /// <summary>A regra sem IA: grosseiro → -0,2; gentil → +0,1; o resto não muda a opinião. Devolve o que fez.</summary>
    private static string ApplyRule(CharacterMemory memory, string who, string message)
    {
        var text = " " + Normalize(message) + " ";
        if (RudeWords.Any(w => text.Contains($" {w} ", StringComparison.Ordinal)))
        {
            memory.Adjust(who, -0.2, "foi grosseiro comigo");
            return "grosseiro";
        }

        if (KindWords.Any(w => text.Contains($" {w} ", StringComparison.Ordinal)))
        {
            memory.Adjust(who, 0.1, "foi gentil comigo");
            return "gentil";
        }

        return "neutro";
    }

    /// <summary>Minúsculas, sem acento, só letras e números separados por um espaço ("Olá, AMIGO!" → "ola amigo").</summary>
    private static string Normalize(string text)
    {
        var chars = text.ToLowerInvariant()
            .Normalize(System.Text.NormalizationForm.FormD)
            .Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
            .Select(c => char.IsLetterOrDigit(c) ? c : ' ')
            .ToArray();
        return string.Join(' ', new string(chars).Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>Até 100 letras (a lembrança guarda o essencial da fala).</summary>
    private static string Short(string text) => text.Length <= 100 ? text : text[..97].TrimEnd() + "...";

    /// <summary>IDs curtos para o nome da memória: "mock-npc-1" fica; um UUID do Minecraft vira os 8 primeiros caracteres.</summary>
    private static string ShortId(string id) => id.Length <= 12 ? id : id[..8];
}
