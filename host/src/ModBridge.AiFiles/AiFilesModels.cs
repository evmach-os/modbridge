using ModBridge.Scripting;

namespace ModBridge.AiFiles;

/// <summary>
/// Pedido de geração dos arquivos de IA de um projeto (<see cref="AiFilesGenerator.Generate"/>). Só valores simples: o
/// gerador lê o resto (chaves <c>"aiFiles"</c> e <c>"game"</c> do manifesto, <c>.modbridge/ai/versao.json</c>, os
/// <c>.cs</c> para detectar o jogo) direto do disco.
/// </summary>
public sealed record AiFilesRequest
{
    /// <summary>Pasta (absoluta) do projeto do usuário: onde os arquivos são gravados.</summary>
    public required string ProjectDirectory { get; init; }

    /// <summary>Nome do projeto (manifesto).</summary>
    public string ProjectName { get; init; } = string.Empty;

    /// <summary>Descrição do projeto (manifesto).</summary>
    public string ProjectDescription { get; init; } = string.Empty;

    /// <summary>
    /// Pasta dos fontes (a do nativo quando o projeto o USA, <c>"nativeRef"</c>; senão a do projeto). Nulo = a do projeto.
    /// Só para detectar o jogo pelo código.
    /// </summary>
    public string? SourceDirectory { get; init; }

    /// <summary>Id do nativo que o projeto USA (<c>"nativeRef"</c>; nulo = o código é do projeto).</summary>
    public string? NativeRef { get; init; }

    /// <summary>Título do nativo usado (para o texto do guia).</summary>
    public string? NativeTitle { get; init; }

    /// <summary>Id do nativo de onde o projeto veio ("tornar seu", <c>"nativeOrigin"</c>).</summary>
    public string? NativeOrigin { get; init; }

    /// <summary>
    /// Jogo sugerido na criação (ex.: a categoria do exemplo copiado, <c>minecraft</c>). Fica gravado no
    /// <c>versao.json</c> e vale enquanto o manifesto não disser outro (<c>"game"</c>).
    /// </summary>
    public string? GameHint { get; init; }

    /// <summary>Caminho do executável do ModBridge usado nas configs MCP (<c>"&lt;exe&gt;" mcp --project "&lt;pasta&gt;"</c>).</summary>
    public string? ExePath { get; init; }

    /// <summary>Versão do ModBridge (nulo = a deste assembly, ex.: <c>0.3.6</c>).</summary>
    public string? Version { get; init; }

    /// <summary>Regera mesmo sem mudança de versão, jogo, exe, pasta ou nativo (comando "Atualizar arquivos de IA").</summary>
    public bool Force { get; init; }

    /// <summary>Data gravada no <c>versao.json</c> (nulo = agora; os testes fixam).</summary>
    public DateTimeOffset? Now { get; init; }

    /// <summary>Monta o pedido a partir de um projeto carregado.</summary>
    public static AiFilesRequest FromProject(ScriptProject project, string? exePath, string? gameHint = null, bool force = false)
    {
        ArgumentNullException.ThrowIfNull(project);
        return new AiFilesRequest
        {
            ProjectDirectory = project.Directory,
            ProjectName = project.Manifest.Name,
            ProjectDescription = project.Manifest.Description,
            SourceDirectory = project.SourceDirectory,
            NativeRef = project.NativeRef,
            NativeTitle = project.Native?.Info.Title,
            NativeOrigin = project.NativeOrigin?.Id,
            GameHint = gameHint,
            ExePath = exePath,
            Force = force,
        };
    }
}

/// <summary>O que aconteceu numa geração.</summary>
public enum AiFilesStatus
{
    /// <summary>Manifesto com <c>"aiFiles": false</c>: nada foi tocado.</summary>
    Disabled,

    /// <summary>Tudo em dia (mesma versão, jogo, exe, pasta e nativo): nada gravado.</summary>
    UpToDate,

    /// <summary>Arquivos criados ou atualizados.</summary>
    Generated,
}

/// <summary>Resultado de <see cref="AiFilesGenerator.Generate"/>.</summary>
/// <param name="Status">O que aconteceu.</param>
/// <param name="Game">Jogo usado no guia (<c>minecraft</c>, <c>vrchat</c>... ou <c>geral</c>).</param>
/// <param name="GameName">Nome do jogo para mostrar.</param>
/// <param name="Reason">Por que gerou (ex.: "primeira vez", "versão 0.3.5 → 0.3.6"); vazio se não gerou.</param>
/// <param name="Written">Arquivos gravados (caminhos relativos, com <c>/</c>).</param>
/// <param name="Kept">Arquivos mexidos pelo usuário que NÃO foram sobrescritos (caminhos relativos): ponteiros/skills editados,
/// configs MCP inválidas e o <c>.claude/settings.json</c> inválido ou com entradas do ModBridge tiradas/bloqueadas.</param>
/// <param name="Warnings">Avisos para o log do Studio.</param>
public sealed record AiFilesResult(
    AiFilesStatus Status,
    string Game,
    string GameName,
    string Reason,
    IReadOnlyList<string> Written,
    IReadOnlyList<string> Kept,
    IReadOnlyList<string> Warnings);
