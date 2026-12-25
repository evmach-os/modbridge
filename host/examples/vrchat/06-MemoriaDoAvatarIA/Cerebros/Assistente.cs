// Assistente — o cérebro do assistente: responde no chatbox com a MEMÓRIA do dono e anota o que for importante.
//
// Quando pensa (EveryMs = 0: sem ritmo fixo, só quando há o que dizer):
// - boas-vindas: SessionKeeper abriu uma sessão nova (Inbox) — o ciclo "start" ou um Wake;
// - mensagem do dono: a ação conversar (Inbox + Wake). O VRChat não manda o que você digita no chatbox para apps
//   externos, então a conversa entra pelo Studio;
// - o avatar: WakeOn entity.parameters_changed, filtrado em ShouldWake — voltou do AFK, mudou MB_Humor, ligou
//   MB_Marcar. O resto (velocidade, gestos, VRCEmote...) chega o tempo todo e não acorda ninguém.
// Nada pendente (ex.: o ciclo "start" depois de um hot reload, com a sessão continuando) → p.Skip().
//
// O que a IA vê (Perceive): a memória GLOBAL do dono e a DESTE MUNDO — Describe(sobre, consulta): o resumo, os fatos,
// a relação com o "dono" e as lembranças que combinam com o que foi dito —, o "agora" (sessão, humor, AFK) e o pedido.
// É o mesmo bloco que .WithMemory(memoria, sobre) põe num pedido avulso (veja Acoes/Assincronas/WhatDoYouRemember.cs);
// aqui ele entra pela Perception, com p.Note. Sem Conversation(): cada ciclo é independente, e a continuidade vem da
// memória — as mensagens e as respostas viram lembranças "conversa", que sobrevivem a parar o projeto.
// O que a IA pode fazer (Tools): as ferramentas de memória — lembrar, anotar, guardar_fato, opiniao — sobre a memória
// global, e um emote. A resposta final é a fala no chatbox ("-" = ficar quieto).
//
// Um ciclo pode ser interrompido por um evento novo (a IA ainda pensava): as boas-vindas e as mensagens ficam nos
// campos e entram no ciclo seguinte; elas só saem depois de respondidas (ActAsync ou Fallback).
// Sem o motor-llm, Fallback: as mesmas frases da versão sem IA (Greetings) e respostas prontas — "meu nome é Pedro"
// ainda vira o fato "dono".

using ModBridge.Memory;

[Brain(Assistente.BrainName, EveryMs = 0, WakeOn = ["entity.parameters_changed"],
    Description = "Responde no chatbox com a memória do dono (nome, preferências, sessões, humor, lugares) e anota o que for importante.")]
public sealed class Assistente : Brain
{
    /// <summary>Nome do cérebro (ctx.Brains.Wake, painel IA → Cérebros).</summary>
    public const string BrainName = "assistente";

    private const string Silence = "-";
    private const int MaxMessages = 5;

    private static readonly string[] NameMarkers = ["meu nome é ", "me chamo ", "pode me chamar de "];

    private readonly List<string> _messages = [];
    private SessionStart? _greeting;
    private Happened? _happening;
    private bool _afk;
    private string? _mood;

    /// <summary>Um argumento do emote (o esquema sai do tipo: {"numero": 5}).</summary>
    public sealed record EmoteArgs(int Numero);

    // O que aconteceu no avatar: o pedido para a IA e a frase pronta (sem motor).
    private sealed record Happened(string Prompt, string Canned);

    protected override string SystemPrompt =>
        "Você é o assistente pessoal do dono deste avatar no VRChat, e tem MEMÓRIA: lembra dele entre sessões e mundos. "
        + "Fale em português do Brasil, no máximo duas frases curtas (o chatbox tem 144 caracteres), com carinho e bom "
        + "humor, sem emojis e sem aspas. Use o que está na memória (nome, preferências, sessões, emotes, humor, lugares, "
        + "rotinas) e não invente lembranças. Quando o dono contar algo sobre ele, GUARDE antes de responder: guardar_fato "
        + "para dados fixos (chave \"dono\" = o nome dele; \"pref.<assunto>\" = uma preferência) e anotar para o resto "
        + "(planos, rotinas, acontecimentos). Para achar algo antigo, use lembrar. Nas ferramentas, o dono é \"dono\". "
        + "Se não houver nada a dizer, responda apenas \"-\".";

    // As ferramentas: as de memória (sobre a memória global do dono) + um emote. Monta um conjunto novo a cada ciclo.
    protected override GameToolset? Tools(ScriptContext ctx) =>
        GameToolset.Empty(ctx.Session)
            .WithMemory(Memories.Owner(ctx))
            .Add<EmoteArgs>(
                "emote",
                "Toca um emote do avatar: numero 1 acenar, 2 aplaudir, 3 apontar, 4 comemorar, 5 dançar.",
                (a, ct) =>
                {
                    if (!ctx.Session.Capabilities.Has(CapabilityNames.EntityParameters))
                    {
                        return Task.FromResult("erro: este jogo não deixa tocar emotes");
                    }

                    var emote = Math.Clamp(a.Numero, 1, 255);
                    ctx.Fire(() => Avatar.PlayEmoteAsync(ctx, emote, ctx.CancellationToken), "emote da IA");
                    return Task.FromResult($"ok: emote {Avatar.EmoteName(emote)}");
                });

    // Avisa se a IA está pronta e guarda o estado atual do avatar (para ShouldWake só acordar com MUDANÇAS).
    protected override async Task OnStartAsync(ScriptContext ctx, CancellationToken ct)
    {
        _afk = Diary.IsAfk;
        _mood = Memories.Owner(ctx).GetFact<string>(Fact.Mood);
        ctx.Log.Info(await ctx.Ai().IsAvailableAsync(ct)
            ? "IA local pronta: o assistente responde às boas-vindas, à ação conversar e ao avatar (AFK, humor, momento)."
            : "motor-llm fechado: o assistente responde com frases prontas (abra o EvMachMotorLLM.exe para a IA).");
    }

    // Só acorda com o que vale um comentário. O VRChat repete valores (ao trocar de avatar, por exemplo): só a MUDANÇA
    // conta. Roda na thread dos eventos: rápido, sem chamar o jogo.
    protected override bool ShouldWake(ScriptContext ctx, GameEvent e)
    {
        var wake = false;
        if (e.TryGetChangedParameter<bool>(Avatar.AfkParameter, out var afk))
        {
            wake |= _afk && !afk;
            _afk = afk;
        }

        if (e.TryGetChangedParameter<int>(Avatar.MoodParameter, out var value))
        {
            var mood = Avatar.MoodName(value);
            wake |= mood != _mood;
            _mood = mood;
        }

        if (e.TryGetChangedParameter<bool>(Avatar.MarkParameter, out var mark) && mark)
        {
            wake = true;
        }

        return wake;
    }

    protected override void Perceive(Perception p, BrainCycle cycle)
    {
        var ctx = p.Ctx;
        var owner = Memories.Owner(ctx);
        _greeting = Inbox.TakeGreeting() ?? _greeting;
        _messages.AddRange(Inbox.TakeMessages());
        if (_messages.Count > MaxMessages)
        {
            _messages.RemoveRange(0, _messages.Count - MaxMessages);
        }

        _happening = Happening(cycle.Trigger.Event, Memories.Comma(owner));
        if (_greeting is null && _messages.Count == 0 && _happening is null)
        {
            p.Skip();
            return;
        }

        // O que foi dito também é a CONSULTA da memória: as lembranças que combinam vêm primeiro no Describe.
        var world = Memories.World(ctx);
        var query = string.Join(" ", _messages.Append(_happening?.Prompt ?? string.Empty)).Trim();
        var search = query.Length > 0 ? query : null;
        p.Note($"Memória de {owner.Name} (o dono, em todos os mundos)", owner.Describe(about: Memories.OwnerKey, query: search))
            .Note($"Memória deste mundo ({world.World})", world.Describe(query: search, maxEpisodes: 4))
            .Facts(Now(owner), "Agora");

        if (_greeting is { } start)
        {
            p.Prompt(start.Number == 1
                ? "É a primeira vez que o dono usa você. Apresente-se em uma frase e pergunte o nome dele."
                : $"O dono acabou de entrar no VRChat ({start.Number}ª sessão, {start.Today}ª hoje). Dê as boas-vindas "
                  + "lembrando algo dele (o nome, a última sessão, uma rotina de hoje).");
        }

        foreach (var message in _messages)
        {
            p.Prompt($"O dono disse: \"{message}\". Se ele contou algo sobre ele (nome, gosto, plano, rotina), guarde com "
                + "a ferramenta certa antes de responder.");
        }

        if (_happening is { } happening)
        {
            p.Prompt($"Aconteceu agora: {happening.Prompt}. Comente em uma frase curta, ou responda \"{Silence}\".");
        }
    }

    protected override Task ActAsync(string decision, ScriptContext ctx, BrainCycle cycle, CancellationToken ct)
    {
        var answered = _messages.Count > 0;
        Done();

        var line = decision.Trim().Trim('"').Trim();
        if (line.StartsWith("- ", StringComparison.Ordinal))
        {
            // modelos pequenos às vezes começam a fala com "- " (marcador de lista)
            line = line[2..].Trim().Trim('"').Trim();
        }

        if (line.Length == 0 || line == Silence)
        {
            return Task.CompletedTask;
        }

        ctx.Log.Info($"assistente: {line.ReplaceLineEndings(" ")}");
        Chatbox.Say(line);
        if (answered)
        {
            // A resposta também vira lembrança: na próxima conversa (mesmo depois de parar o projeto) ele sabe o que disse.
            Memories.Owner(ctx).Remember(
                $"O assistente respondeu: \"{line.ReplaceLineEndings(" ")}\"",
                kind: "conversa",
                about: [Memories.OwnerKey],
                importance: 0.2,
                source: BrainName);
        }

        return Task.CompletedTask;
    }

    // Sem IA (motor fechado, erro, tempo esgotado): frases prontas para o que estava pendente. Nulo = não age.
    protected override string? Fallback(ScriptContext ctx, BrainCycle cycle, Exception? error)
    {
        var owner = Memories.Owner(ctx);
        var lines = new List<string>();
        if (_greeting is { } start)
        {
            lines.AddRange(Greetings.Welcome(owner, Memories.World(ctx), start));
        }

        foreach (var message in _messages)
        {
            lines.Add(CannedReply(ctx, owner, message));
        }

        if (_happening is { } happening)
        {
            lines.Add(happening.Canned);
        }

        Done();
        return lines.Count == 0 ? null : string.Join("\n", lines);
    }

    // Respondido: o que estava pendente sai.
    private void Done()
    {
        _greeting = null;
        _messages.Clear();
        _happening = null;
    }

    private static Happened? Happening(GameEvent? e, string comma)
    {
        if (e is null || !e.Is(EventTypes.EntityParametersChanged))
        {
            return null;
        }

        if (e.TryGetChangedParameter<bool>(Avatar.MarkParameter, out var mark) && mark)
        {
            return new Happened("o dono marcou este momento para lembrar (toggle MB_Marcar)", "Momento guardado!");
        }

        if (e.TryGetChangedParameter<bool>(Avatar.AfkParameter, out var afk) && !afk)
        {
            return new Happened("o dono voltou do AFK", $"Que bom que voltou{comma}!");
        }

        if (e.TryGetChangedParameter<int>(Avatar.MoodParameter, out var mood))
        {
            var name = Avatar.MoodName(mood);
            return new Happened($"o humor do avatar mudou para {name}", $"Humor: {name}. Anotado!");
        }

        return null;
    }

    // O "agora" (vai como JSON compacto, rótulo "Agora").
    private static object Now(CharacterMemory owner)
    {
        var now = DateTimeOffset.Now;
        return new
        {
            hoje = $"{Greetings.Weekday(now)}, {now:HH:mm}",
            sessao = owner.GetFact<long>(Fact.CurrentNumber),
            minutosNaSessao = owner.GetFact<long>(Fact.CurrentSeconds) / 60,
            humor = owner.GetFact<string>(Fact.Mood) ?? Avatar.MoodName(0),
            afk = Diary.IsAfk,
        };
    }

    // Sem IA: "meu nome é X" vira o fato "dono"; o resto, frases prontas em rodízio.
    private static string CannedReply(ScriptContext ctx, CharacterMemory owner, string message)
    {
        if (NameIn(message) is { } name)
        {
            owner.SetFact(Fact.Owner, name);
            ctx.Log.Info($"nome do dono (frase pronta): {name}.");
            return $"Prazer, {name}! Vou lembrar.";
        }

        var comma = Memories.Comma(owner);
        string[] canned = [$"Anotado{comma}!", "Hm, vou lembrar disso.", $"Conta mais{comma}!"];
        var n = ctx.State.Increment("frasesProntas");
        return canned[(int)((n - 1) % canned.Length)];
    }

    private static string? NameIn(string message)
    {
        foreach (var marker in NameMarkers)
        {
            var at = message.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (at < 0)
            {
                continue;
            }

            var word = new string(message[(at + marker.Length)..].Trim().TakeWhile(c => char.IsLetter(c) || c is '-' or '\'').ToArray());
            if (word.Length > 0)
            {
                return char.ToUpperInvariant(word[0]) + word[1..];
            }
        }

        return null;
    }
}
