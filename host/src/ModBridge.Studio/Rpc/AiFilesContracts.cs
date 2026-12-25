namespace ModBridge.Studio.Rpc;

// Tipos dos arquivos de IA e do "Abrir com IA": ai-files/update, ai-tools/list, ai-tools/open, ai-tools/autoOpen,
// ai-tools/setAutoOpen.
// Documentados em README.md (Ponte JS ↔ .NET) e em docs/STUDIO.md ("Arquivos de IA e Abrir com IA").

/// <summary>Resultado de uma geração dos arquivos de IA (<c>ai-files/update</c>, e dentro de <c>ai-tools/open</c>).</summary>
/// <param name="Status"><c>generated</c> | <c>upToDate</c> | <c>disabled</c>.</param>
/// <param name="Game">Jogo usado (<c>minecraft</c>, <c>vrchat</c>... ou <c>geral</c>).</param>
/// <param name="GameName">Nome do jogo para mostrar.</param>
/// <param name="Reason">Por que gerou (vazio se não gerou).</param>
/// <param name="Written">Arquivos gravados (relativos ao projeto).</param>
/// <param name="Kept">Ponteiros editados pelo usuário que não foram sobrescritos.</param>
/// <param name="Warnings">Avisos (também vão para o painel Console).</param>
internal sealed record AiFilesResultDto(
    string Status,
    string Game,
    string GameName,
    string Reason,
    IReadOnlyList<string> Written,
    IReadOnlyList<string> Kept,
    IReadOnlyList<string> Warnings);

/// <summary>Uma ferramenta de IA do "Abrir com IA" (<c>ai-tools/list</c>).</summary>
/// <param name="Id"><c>claude</c> | <c>code</c> | <c>cursor</c> | <c>grok</c> | <c>gemini</c> | <c>codex</c>.</param>
/// <param name="Name">Nome para mostrar.</param>
/// <param name="Kind"><c>cli</c> (abre num terminal) | <c>editor</c> (abre a pasta).</param>
/// <param name="Found">Achada no PATH (ou na pasta de instalação conhecida).</param>
/// <param name="Path">Caminho do executável achado (nulo se não achou).</param>
/// <param name="AcceptsPrompt">Recebe o pedido inicial como argumento (senão o front-end copia o pedido).</param>
/// <param name="InstallUrl">Onde instalar.</param>
/// <param name="Description">O que a ferramenta lê do projeto.</param>
internal sealed record AiToolDto(
    string Id,
    string Name,
    string Kind,
    bool Found,
    string? Path,
    bool AcceptsPrompt,
    string InstallUrl,
    string Description);

/// <summary><c>ai-tools/list</c>.</summary>
/// <param name="Tools">As ferramentas conhecidas (achadas ou não).</param>
/// <param name="Terminal">Terminal usado pelas CLIs: <c>wt</c> (Windows Terminal) | <c>cmd</c>.</param>
/// <param name="ProjectDirectory">Pasta do projeto aberto (nula = nenhum).</param>
/// <param name="AiFilesEnabled">O projeto quer os arquivos de IA (<c>"aiFiles"</c> não é <c>false</c>).</param>
internal sealed record AiToolsListDto(
    IReadOnlyList<AiToolDto> Tools,
    string Terminal,
    string? ProjectDirectory,
    bool AiFilesEnabled)
{
    /// <summary>Abrir sozinho ao abrir o projeto (do manifesto e da preferência global).</summary>
    public AiAutoOpenConfigDto? AutoOpen { get; init; }
}

/// <summary>Ferramenta aberta sozinha ao abrir o projeto (<c>ai-tools/list</c>, <c>ai-tools/setAutoOpen</c>).</summary>
/// <param name="Project"><c>"aiTools.autoOpen"</c> do manifesto: id, <c>none</c> ou nulo (o projeto não define).</param>
/// <param name="Global">Preferência global do Studio (<c>autoOpenAiTool</c>; vazio = nenhuma).</param>
/// <param name="Effective">A que vale para este projeto (nula = nenhuma).</param>
/// <param name="Source">De onde veio: <c>project</c> | <c>global</c> | <c>none</c>.</param>
internal sealed record AiAutoOpenConfigDto(
    string? Project,
    string Global,
    string? Effective,
    string Source);

/// <summary><c>ai-tools/setAutoOpen</c>: id da ferramenta, <c>none</c> (este projeto não abre nada sozinho) ou nulo/vazio (tira a
/// chave do manifesto: vale a preferência global).</summary>
internal sealed record AiAutoOpenParams(string? Tool);

/// <summary>Resultado de <c>ai-tools/autoOpen</c> (chamado pelo front-end logo depois de abrir um projeto).</summary>
/// <param name="Action"><c>none</c> (nada configurado) | <c>opened</c> (abriu agora) | <c>ask</c> (já abriu nesta sessão do
/// Studio: o front-end pergunta, sem modal) | <c>notFound</c> (configurada, mas não achada no PATH ou id desconhecido).</param>
/// <param name="Tool">Id da ferramenta (nulo com <c>none</c>).</param>
/// <param name="Name">Nome para mostrar.</param>
/// <param name="Source">De onde veio a configuração: <c>project</c> | <c>global</c> | <c>none</c>.</param>
/// <param name="Message">Texto para o usuário (vazio com <c>none</c>).</param>
internal sealed record AiAutoOpenResultDto(
    string Action,
    string? Tool,
    string? Name,
    string Source,
    string Message)
{
    /// <summary>Com <c>opened</c>: o resultado da abertura (como em <c>ai-tools/open</c>).</summary>
    public AiToolOpenResultDto? Opened { get; init; }
}

/// <summary><c>ai-tools/open</c>: a ferramenta e o pedido inicial (opcional).</summary>
internal sealed record AiToolOpenParams(string Id, string? Prompt);

/// <summary>Resultado de <c>ai-tools/open</c>.</summary>
/// <param name="Tool">Id da ferramenta aberta.</param>
/// <param name="Name">Nome da ferramenta.</param>
/// <param name="PromptPassed">O pedido foi passado como argumento.</param>
/// <param name="PromptCopied">O pedido NÃO foi passado: o front-end deve deixá-lo na área de transferência.</param>
/// <param name="Message">Texto para o usuário.</param>
internal sealed record AiToolOpenResultDto(
    string Tool,
    string Name,
    bool PromptPassed,
    bool PromptCopied,
    string Message)
{
    /// <summary>Arquivos de IA conferidos antes de abrir (nulo = sem projeto ou falhou: ver o Console).</summary>
    public AiFilesResultDto? Files { get; init; }
}
