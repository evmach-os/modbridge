namespace ModBridge.Scripting;

/// <summary>
/// Nível 4 "Refletir" de um cérebro (NIVEL-4-E-PLANOS §9.2): de vez em quando a IA confere se o plano do agente está
/// dando certo e decide <c>seguir</c>, <c>reforcar</c>, <c>ajustar</c>, <c>replanejar</c>, <c>desistir</c> ou
/// <c>perguntar</c>, e pode gravar uma <b>lição</b>. Ligue sobrescrevendo <c>Reflection</c> no cérebro:
/// <code>
/// protected override ReflectionOptions? Reflection =&gt; new() { LongTaskEvery = TimeSpan.FromSeconds(90) };
/// protected override string DescribeForReflection(ScriptContext ctx) =&gt; "mochila: 3 pedra, 1 picareta de madeira";
/// protected override Task OnReflectionSaidAsync(ReflectionSpeech fala, ScriptContext ctx, CancellationToken ct) =&gt;
///     ctx.Session.Npcs.SayAsync(meuId, fala.Text, ct: ct);   // perguntas: no evento PlanEventKind.WaitingAnswer
/// </code>
/// Sem IA (motor fechado ou o modelo carregando) não reflete: o plano segue sozinho. Enquanto a IA pensa, o personagem
/// não para (<see cref="ThinkWhileActing"/>). Guia: docs/IA.md §8.3.
/// </summary>
public sealed record ReflectionOptions
{
    /// <summary>Quanto esperar depois de um plano iniciado com <c>Order</c> para conferir se começou de verdade (padrão 5 s).</summary>
    public TimeSpan AfterOrder { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Passo parado (sem andamento nem fim) há tanto tempo → reflete (padrão 15 s, o mesmo do "parado" do runner). Valores
    /// maiores esperam mais depois do aviso de "parado"; menores não adiantam (o aviso vem do runner).
    /// </summary>
    public TimeSpan StallAfter { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Com um plano rodando há muito tempo, reflete a cada tanto (padrão 60 s; zero = nunca).</summary>
    public TimeSpan LongTaskEvery { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Depois de cada luta (um reflexo agiu e já são 10 s sem nenhum agindo): revisão das decisões dos reflexos, que vira
    /// até 3 <b>sugestões</b> de pesos para aprovar no Studio (nada é aplicado sozinho), e uma reflexão do plano ativo.
    /// </summary>
    public bool AfterFight { get; init; } = true;

    /// <summary>Perfil de IA da reflexão (nulo = o do cérebro).</summary>
    public string? Profile { get; init; }

    /// <summary>Intervalo mínimo entre duas reflexões do mesmo agente (padrão 5 s). Nunca há duas ao mesmo tempo por agente.</summary>
    public TimeSpan MinInterval { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Personagem cuja memória <b>global</b> guarda as lições (tipo <c>licao</c>). Nulo = o agente do plano
    /// (<c>PlanRun.Agent</c>). Ex.: <c>Character = "Parceiro"</c> para usar a mesma chave da memória do personagem.
    /// </summary>
    public string? Character { get; init; }

    /// <summary>
    /// <b>Pensar enquanto age</b> (padrão: sim). Um passo que falhou (com as alternativas) não espera a reflexão parado:
    /// o runner tenta o passo de novo na hora — a ação provisória — enquanto a IA pensa. Quando a decisão chega, ele só
    /// troca o que está fazendo se ela mudar algo (<c>ajustar</c>, <c>replanejar</c>, <c>desistir</c>, <c>perguntar</c>);
    /// <c>seguir</c> e <c>reforcar</c> não mexem (ele já está tentando de novo). Se a tentativa provisória também falhar
    /// antes da decisão, o plano falha (o padrão sem IA). Uma decisão velha — o plano andou, foi revisado ou terminou
    /// enquanto a IA pensava — é descartada (nos gatilhos por tempo, um <c>ajustar</c> de um passo que ainda falta vale).
    /// Falso = o modo antigo: o runner espera a decisão (até 90 s) sem fazer nada. Os gatilhos por tempo, "parado" e
    /// luta nunca param o passo, nos dois modos.
    /// </summary>
    public bool ThinkWhileActing { get; init; } = true;

    /// <summary>
    /// <b>A conversa vem antes</b> (padrão: sim). O mesmo motor-llm atende a conversa do cérebro e a reflexão: quando o
    /// cérebro acorda por um evento de <c>WakeOn</c> (o chat), a reflexão em andamento é cancelada — o pedido no motor
    /// também (o cliente manda <c>Cancelar</c>) — e refeita depois do ciclo; nenhuma reflexão nova começa enquanto a
    /// conversa não termina. Assim a resposta ao chat não fica na fila atrás de uma reflexão. Falso = as duas disputam o
    /// motor (a do chat pode esperar a reflexão terminar).
    /// </summary>
    public bool YieldToConversation { get; init; } = true;
}

/// <summary>Gatilhos de uma reflexão (campo <c>trigger</c> do registro <c>.state/planos/reflexoes.jsonl</c>).</summary>
public static class ReflectionTriggers
{
    /// <summary><see cref="ReflectionOptions.AfterOrder"/> depois de um plano iniciado com <c>Order</c>.</summary>
    public const string AfterOrder = "ordem";

    /// <summary>Um passo parou (sem andamento).</summary>
    public const string Stalled = "parado";

    /// <summary>Um passo falhou (e as alternativas também), antes de o runner desistir.</summary>
    public const string Failed = "falha";

    /// <summary>A cada <see cref="ReflectionOptions.LongTaskEvery"/> com o plano rodando.</summary>
    public const string Periodic = "periodico";

    /// <summary>Depois de uma luta (<see cref="ReflectionOptions.AfterFight"/>).</summary>
    public const string AfterFight = "luta";
}

/// <summary>
/// O que a reflexão quer dizer ao jogador quando muda o plano (vereditos <c>ajustar</c>, <c>replanejar</c> e
/// <c>desistir</c>). Chega ao projeto por <c>OnReflectionSaidAsync</c> do cérebro, que fala no jogo do jeito dele.
/// A pergunta (<c>perguntar</c>) não vem por aqui: o plano entra em <see cref="PlanStatus.WaitingAnswer"/> e o projeto
/// fala a pergunta no evento <see cref="PlanEventKind.WaitingAnswer"/> (<c>Detail</c>), como qualquer pergunta de plano.
/// </summary>
/// <param name="Agent">O agente do plano (<c>PlanRun.Agent</c>).</param>
/// <param name="Text">A frase (pt-BR, curta).</param>
/// <param name="Verdict">O veredito (<see cref="ReflectionVerdicts"/>).</param>
/// <param name="Reason">O motivo (para o log; não é para falar).</param>
/// <param name="RunId">A execução do plano.</param>
/// <param name="Goal">O objetivo do plano.</param>
/// <param name="Trigger">O gatilho (<see cref="ReflectionTriggers"/>).</param>
public sealed record ReflectionSpeech(
    string Agent,
    string Text,
    string Verdict,
    string Reason,
    string? RunId,
    string? Goal,
    string Trigger)
{
    /// <summary>A fala é uma PERGUNTA do nível 4 (veredito "perguntar"): o plano espera a resposta (<see cref="PlanRun.Answer"/>).</summary>
    public bool IsQuestion => string.Equals(Verdict, ReflectionVerdicts.Ask, StringComparison.Ordinal);
}
