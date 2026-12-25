namespace ModBridge.Studio.Rpc;

// ---------------------------------------------------------------------- aba "Planos" (NIVEL-4-E-PLANOS §9.4)
// Parâmetros e retornos dos RPCs plans/*. plans/active e plans/history devolvem os registros públicos do
// ModBridge.Scripting (PlanRunInfo), plans/recipes devolve RecipeInfo e plans/reflections as linhas de
// .state/planos/reflexoes.jsonl como estão (camelCase; tempos em ms Unix).

/// <summary><c>plans/history</c> (padrão 50) e <c>plans/reflections</c> (padrão 100).</summary>
internal sealed record PlansLimitParams(int? Limit);

/// <summary><c>plans/cancel</c>.</summary>
internal sealed record PlansCancelParams(string? RunId);

/// <summary><c>plans/control</c>: a ação de um botão da linha "Agora".</summary>
internal sealed record PlansControlParams(string? Action);

/// <summary>Resposta de <c>plans/cancel</c>: <c>ok</c> falso = projeto parado ou o plano já terminou (o porquê em <c>message</c>).</summary>
internal sealed record PlansCancelResultDto(bool Ok, string? Message);

/// <summary>
/// Uma lição do nível 4 (<c>plans/lessons</c>): episódio de tipo <c>licao</c> na memória global de um personagem.
/// </summary>
/// <param name="Character">Personagem (dono da memória).</param>
/// <param name="Id">Id do episódio na memória.</param>
/// <param name="At">Quando foi aprendida (ms Unix).</param>
/// <param name="Text">A lição.</param>
/// <param name="Importance">Importância (0 a 1).</param>
/// <param name="Source">Quem anotou, se informado.</param>
internal sealed record PlanLessonDto(string Character, long Id, long At, string Text, double Importance, string? Source);
