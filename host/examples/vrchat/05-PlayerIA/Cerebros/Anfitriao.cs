// Anfitriao — o cérebro do Player IA: o nível 3 (deliberar: conversar, desempatar e compor planos) e o nível 4 (refletir
// sobre os planos), com a memória das pessoas.
//
// Os níveis, neste exemplo:
//   utilidade  (Compartilhado/Utility.cs + Director.cs, sem IA) escolhe o que fazer a cada 2 s e começa as receitas;
//   nível 3    (este cérebro, IA) pensa quando há o que deliberar — EveryMs = 0, sem ritmo fixo:
//              - alguém falou com ele (ação conversar, ou o chat do jogo): responde no chatbox lembrando da pessoa,
//                guarda o que ela contou (ferramentas de memória) e, se ela pediu algo no jogo ("dança!", "vem ver ali"),
//                faz: gesto, seguir_receita ou compor_plano (um plano novo, com as habilidades registradas);
//              - a utilidade empatou: escolhe com seguir_receita (sem escolha, vale a maior nota);
//   nível 4    (Reflection, abaixo; o motor é do ModBridge) confere os planos: 5 s depois de um plano pedido por alguém,
//              quando um passo para ou falha (o "esperar a resposta" sem resposta, a pessoa saiu, parede) e a cada 45 s
//              num plano longo. Decide seguir, reforçar, ajustar, replanejar, desistir ou perguntar, e grava LIÇÕES na
//              memória "Anfitriao" (ReflectionOptions.Character), que voltam no prompt deste cérebro.
//              O estado que ele vê é DescribeForReflection (pessoas, visão, avatar, cansaço e as regras do anfitrião:
//              "está me ignorando → desistir e dar espaço", "a pessoa saiu → desistir sem falar"). Quando o nível 4
//              desiste com a pessoa ainda ali, o Director dá espaço a ela.
//              As falas do nível 4 ficam no log; só vão ao chatbox para avisar quem pediu algo (Director.ShouldSay).
//              Uma pergunta do nível 4 é respondida "não" na hora: ninguém dá ordens a ele, e o objetivo não muda.
//
// O que a IA vê a cada ciclo (Perceive): a memória de cada pessoa que falou (Describe(sobre, consulta)), as lições, o
// objetivo e os pesos, quem está por perto, o plano atual e o último olhar da visão. Sem Conversation(): a continuidade
// vem da memória (as falas viram lembranças "conversa", que sobrevivem a parar o projeto).
// Sem o motor-llm: Fallback com respostas prontas (Lines.CannedReply), e o empate fica com a maior nota.

[Brain(Anfitriao.BrainName, EveryMs = 0, MaxCallsPerMinute = 12,
    Description = "O anfitrião social: responde a quem fala com ele com a memória das pessoas, desempata e compõe planos (nível 3) e reflete sobre os planos (nível 4).")]
public sealed class Anfitriao : Brain
{
    /// <summary>Nome do cérebro (ctx.Brains.Wake, painel IA → Cérebros).</summary>
    public const string BrainName = "anfitriao";

    private const string Silence = "-";
    private const int MaxMessages = 4;

    private readonly List<Message> _messages = [];
    private IReadOnlyList<Choice>? _choice;
    private string? _orderText;
    private string? _orderFrom;

    /// <summary>Ferramenta gesto: {"nome": "dançar"}.</summary>
    public sealed record GestureArgs(string Nome);

    /// <summary>Ferramenta seguir_receita: {"receita": "explorar", "pessoa": null, "assunto": null}.</summary>
    public sealed record RecipeArgs(string Receita, string? Pessoa, string? Assunto);

    /// <summary>Um passo de compor_plano (o significado de texto/numero/alvo depende da habilidade; veja a descrição).</summary>
    public sealed record StepArgs(string Habilidade, string Descricao, string? Texto, double? Numero, string? Alvo);

    /// <summary>Ferramenta compor_plano: {"objetivo": "...", "passos": [...]}.</summary>
    public sealed record PlanArgs(string Objetivo, List<StepArgs> Passos);

    protected override string SystemPrompt => Settings.Persona();

    // Nível 4: ligado. As lições vão para a memória global "Anfitriao" (a mesma das pessoas).
    protected override ReflectionOptions? Reflection => new()
    {
        AfterOrder = TimeSpan.FromSeconds(5),
        StallAfter = TimeSpan.FromSeconds(20),
        LongTaskEvery = TimeSpan.FromSeconds(45),
        AfterFight = false,
        MinInterval = TimeSpan.FromSeconds(10),
        Character = People.Name,
    };

    protected override string DescribeForReflection(ScriptContext ctx) => Director.DescribeForReflection(DateTimeOffset.UtcNow);

    protected override Task OnReflectionSaidAsync(ReflectionSpeech speech, ScriptContext ctx, CancellationToken ct)
    {
        if (speech.IsQuestion)
        {
            ctx.Log.Info($"nível 4 ({speech.Trigger}) pergunta: \"{speech.Text}\" — {speech.Reason}");
            Director.AnswerQuestion(ctx, speech.RunId);
            return Task.CompletedTask;
        }

        if (!Director.ShouldSay(speech))
        {
            ctx.Log.Info($"nível 4 ({speech.Trigger}, {speech.Verdict}): {speech.Reason} — fala só no log: \"{speech.Text}\"");
            return Task.CompletedTask;
        }

        ctx.Log.Info($"nível 4 ({speech.Trigger}, {speech.Verdict}): {speech.Reason}");
        Chatbox.Say(speech.Text, SpeechKind.Reply);
        return Task.CompletedTask;
    }

    // As ferramentas: as de memória (sobre a memória das pessoas) + gesto, seguir_receita e compor_plano.
    protected override GameToolset? Tools(ScriptContext ctx) =>
        GameToolset.Empty(ctx.Session)
            .WithMemory(People.Memory(ctx))
            .Add<GestureArgs>(
                "gesto",
                "Faz um gesto do avatar agora: nome = acenar, aplaudir, apontar, comemorar ou dançar.",
                (a, ct) =>
                {
                    if (!Body.CanGesture(ctx))
                    {
                        return Task.FromResult("erro: este jogo não deixa fazer gestos");
                    }

                    var emote = Body.ParseEmote(a.Nome) ?? 1;
                    ctx.Fire(() => Body.EmoteAsync(ctx, emote, Body.EmoteTime, ctx.CancellationToken), "gesto da IA");
                    return Task.FromResult($"ok: {Body.EmoteName(emote)}");
                })
            .Add<RecipeArgs>(
                "seguir_receita",
                "Começa uma receita pronta (troca o plano atual): cumprimentar, puxar_assunto, explorar, descansar ou "
                + "dar_espaco. pessoa = com quem (nulo = quem falou com você); assunto = dica para puxar_assunto.",
                (a, ct) => Task.FromResult(Director.StartFromTool(ctx, a.Receita, a.Pessoa, a.Assunto, _orderText, _orderFrom)))
            .Add<PlanArgs>(
                "compor_plano",
                "Monta e começa um plano curto (até 8 passos) quando alguém pede algo com vários passos (ex.: \"vem ver ali e "
                + "dança\"). Cada passo: habilidade + descricao + texto/numero/alvo: andar (numero = passos), virar (numero = "
                + "graus, + direita; ou alvo = interessante, gente, esquerda, direita ou atras), pular (numero = vezes), falar "
                + "(texto = a frase; alvo = a pessoa), gesto (texto = acenar, aplaudir, apontar, comemorar ou dançar; numero = "
                + "segundos), esperar (numero = segundos; alvo = resposta ou gente), descansar (numero = segundos).",
                (a, ct) => Task.FromResult(Director.StartComposed(
                    ctx,
                    a.Objetivo,
                    (a.Passos ?? []).Select(p => (p.Habilidade, (string?)p.Descricao, p.Texto, p.Numero, p.Alvo)).ToList(),
                    _orderText,
                    _orderFrom)));

    protected override async Task OnStartAsync(ScriptContext ctx, CancellationToken ct)
    {
        Settings.Load(ctx);
        Skills.Register(ctx);
        ctx.Log.Info(await ctx.Ai().IsAvailableAsync(ct)
            ? "IA local pronta: o anfitrião conversa, desempata, compõe planos e reflete (nível 4)."
            : "motor-llm fechado: o anfitrião segue pela utilidade, com frases prontas e sem visão nem reflexão (abra o EvMachMotorLLM.exe).");
    }

    protected override void Perceive(Perception p, BrainCycle cycle)
    {
        var ctx = p.Ctx;
        _messages.AddRange(Inbox.TakeMessages());
        if (_messages.Count > MaxMessages)
        {
            _messages.RemoveRange(0, _messages.Count - MaxMessages);
        }

        _choice = Inbox.TakeChoice() ?? _choice;
        if (_messages.Count == 0 && _choice is null)
        {
            p.Skip();
            return;
        }

        var last = _messages.LastOrDefault();
        _orderText = last?.Text;
        _orderFrom = last?.From;

        var now = DateTimeOffset.UtcNow;
        foreach (var speaker in _messages.GroupBy(m => m.From, StringComparer.OrdinalIgnoreCase))
        {
            var query = string.Join(" ", speaker.Select(m => m.Text));
            var memory = People.Describe(ctx, speaker.Key, query);
            p.Note($"Memória sobre {speaker.Key}", memory.Length > 0 ? memory : "(nada ainda: é a primeira conversa)");
        }

        var lessons = ReflectionLessons.Describe(People.Memory(ctx), 5);
        if (lessons.Length > 0)
        {
            p.Note("Lições", lessons);
        }

        p.Note("Objetivo", Settings.Describe())
            .Note("Por perto", Social.Describe(now))
            .Note("Agora", Director.Describe(now));
        var sight = Vision.Describe(now);
        if (sight.Length > 0)
        {
            p.Note("Visão", sight);
        }

        foreach (var message in _messages)
        {
            p.Prompt($"{message.From} disse: \"{message.Text}\".");
        }

        if (_messages.Count > 0)
        {
            p.Prompt("Responda pelo nome, em no máximo duas frases curtas, de um jeito que mantenha a conversa (uma pergunta "
                + "de volta ajuda). Se a pessoa contou algo sobre ela (de onde é, do que gosta, o que faz), guarde ANTES de "
                + "responder: guardar_fato com a chave \"pessoa.<nome>.<assunto>\" ou anotar com sobre = o nome. Se ela pediu "
                + "para você fazer algo no jogo, use gesto, seguir_receita ou compor_plano. Se ela quer encerrar, despeça-se. "
                + $"Nada a dizer: responda apenas \"{Silence}\".");
        }

        if (_choice is { Count: > 0 } choice)
        {
            p.Prompt("Duas coisas empataram no que fazer agora: "
                + string.Join("; ", choice.Select(c => $"{c.Recipe}{(c.Person is null ? string.Empty : $" com {c.Person}")} ({c.Why})"))
                + ". Escolha uma chamando seguir_receita (com a pessoa, se houver), pensando no objetivo."
                + (_messages.Count == 0 ? $" Depois responda apenas \"{Silence}\"." : string.Empty));
        }
    }

    protected override Task ActAsync(string decision, ScriptContext ctx, BrainCycle cycle, CancellationToken ct)
    {
        var answered = _messages.ToList();
        var tie = _choice is not null;
        Done();
        if (tie)
        {
            Director.SettleTie(ctx); // se a IA não chamou seguir_receita, vale a maior nota
        }

        var line = Lines.CleanLine(decision);
        if (line.Length == 0 || line == Silence)
        {
            return Task.CompletedTask;
        }

        ctx.Log.Info($"anfitrião: {line}");
        Chatbox.Say(line, answered.Count > 0 ? SpeechKind.Reply : SpeechKind.Proactive);
        var now = DateTimeOffset.UtcNow;
        foreach (var name in answered.Select(m => m.From).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            Social.SpokeTo(name, now, greeting: true);
            People.Said(ctx, name, line);
        }

        return Task.CompletedTask;
    }

    // Sem IA (motor fechado, erro, prazo): respostas prontas. "" (não nulo) com só o empate pendente: ActAsync resolve.
    protected override string? Fallback(ScriptContext ctx, BrainCycle cycle, Exception? error)
    {
        if (_messages.Count == 0 && _choice is null)
        {
            return null;
        }

        var replies = _messages
            .GroupBy(m => m.From, StringComparer.OrdinalIgnoreCase)
            .Select(g => Lines.CannedReply(ctx, g.Key, g.Last().Text))
            .ToList();
        return string.Join(" ", replies);
    }

    private void Done()
    {
        _messages.Clear();
        _choice = null;
    }
}
