using System.Text.Json;
using ModBridge.Scripting;

namespace ModBridge.Studio.Rpc;

// Tipos dos nativos (projetos prontos do app) e das opções sem código: natives/*, project/options, project/saveOptions.
// Documentados em README.md (Ponte JS ↔ .NET) e em docs/STUDIO-CONTRACTS.md §9.

/// <summary><c>natives/link</c>: id do nativo.</summary>
internal sealed record NativeIdParams(string Id);

/// <summary><c>project/saveOptions</c>: chave → valor (JSON; <c>null</c> = volta ao padrão).</summary>
internal sealed record SaveOptionsParams(Dictionary<string, JsonElement?>? Values);

/// <summary>Um nativo da galeria (<c>natives/list</c>).</summary>
/// <param name="Id">O que vai em <c>natives/link</c> (e em <c>"nativeRef"</c>).</param>
/// <param name="Title">Título (seção <c>"native"</c>).</param>
/// <param name="Description">Descrição (seção <c>"native"</c>, senão a do manifesto).</param>
/// <param name="Version">Versão do nativo (acompanha o app).</param>
/// <param name="RequiresAi">Usa a IA local: só com a IA ativa.</param>
/// <param name="Name">Nome do projeto do nativo (manifesto).</param>
/// <param name="FileCount">Arquivos <c>.cs</c>.</param>
/// <param name="OptionCount">Opções sem código declaradas.</param>
/// <param name="Directory">Pasta do nativo (dentro do app).</param>
/// <param name="Titles">Título por jogo (<c>native.titles</c>): id do jogo → título; vazio = só o <c>Title</c>.</param>
internal sealed record NativeDto(
    string Id,
    string Title,
    string Description,
    string Version,
    bool RequiresAi,
    string Name,
    int FileCount,
    int OptionCount,
    string Directory,
    IReadOnlyDictionary<string, string> Titles);

/// <summary><c>ProjectInfo.native</c>: o nativo que o projeto usa.</summary>
/// <param name="Directory">Pasta do nativo (os arquivos só leitura); nula se não foi encontrado.</param>
/// <param name="Error">Por que não dá para usar (nativo ausente...); nulo se está tudo certo.</param>
/// <param name="Titles">Título por jogo (<c>native.titles</c>).</param>
internal sealed record ProjectNativeDto(
    string Id,
    string Title,
    string Description,
    string Version,
    bool RequiresAi,
    string? Directory,
    string? Error,
    IReadOnlyDictionary<string, string> Titles);

/// <summary><c>ProjectInfo.nativeOrigin</c>: de qual nativo (e versão) o projeto foi copiado.</summary>
internal sealed record NativeOriginDto(string Id, string Version);

/// <summary>Resultado de <c>natives/fork</c> ("Tornar este projeto seu").</summary>
/// <param name="Project">O projeto reaberto (editável, sem <c>native</c>).</param>
/// <param name="NativeDirectory">Pasta do nativo de onde os arquivos vieram (para reabrir as abas no projeto).</param>
/// <param name="Copied">Arquivos copiados (relativos, com <c>/</c>).</param>
/// <param name="Skipped">Arquivos que já existiam no projeto (ficaram como estavam).</param>
/// <param name="StateCopied">O estado/memória do vinculado foi copiado para <c>.state</c> do projeto.</param>
internal sealed record NativeForkResultDto(
    ProjectInfoDto Project,
    string NativeDirectory,
    IReadOnlyList<string> Copied,
    IReadOnlyList<string> Skipped,
    bool StateCopied);

/// <summary>Resultado de <c>natives/replace</c> e <c>examples/replace</c> ("Substituir o atual").</summary>
/// <param name="Project">O projeto reaberto.</param>
/// <param name="BackupDirectory">Pasta com o projeto como era (abre no Studio).</param>
/// <param name="StateBrought">A memória passou para o nativo.</param>
/// <param name="StateLeftBehind">Havia memória e ela ficou só na cópia.</param>
internal sealed record ProjectReplaceResultDto(ProjectInfoDto Project, string BackupDirectory, bool StateBrought, bool StateLeftBehind);

/// <summary>Um valor de uma opção <c>choice</c>.</summary>
internal sealed record ProjectOptionChoiceDto(string Value, string Label);

/// <summary>Uma opção sem código (o formato de <c>"options"</c> do manifesto, com o padrão já normalizado).</summary>
/// <param name="Type"><c>string</c> | <c>int</c> | <c>double</c> | <c>bool</c> | <c>choice</c> | <c>ai-model</c> | <c>ai-voice</c>.</param>
internal sealed record ProjectOptionDto(
    string Key,
    string Label,
    string Type,
    JsonElement? Default,
    IReadOnlyList<ProjectOptionChoiceDto> Choices,
    string Help,
    double? Min,
    double? Max);

/// <summary><c>project/options</c> e <c>project/saveOptions</c>.</summary>
/// <param name="Source">De onde vêm as declarações: <c>native</c> (o nativo vinculado), <c>project</c> (o próprio
/// manifesto) ou <c>none</c> (sem opções).</param>
/// <param name="NativeId">Id do nativo vinculado (nulo se não for).</param>
/// <param name="NativeTitle">Título do nativo vinculado.</param>
/// <param name="Options">As opções declaradas, na ordem.</param>
/// <param name="Values">Os valores salvos no projeto (<c>"optionValues"</c>), chave → JSON.</param>
/// <param name="Running">O projeto está rodando (F5 ou segundo plano): gravar recarrega.</param>
/// <param name="Character">A tela Personagem, se o projeto declara uma.</param>
internal sealed record ProjectOptionsDto(
    string Source,
    string? NativeId,
    string? NativeTitle,
    IReadOnlyList<ProjectOptionDto> Options,
    IReadOnlyDictionary<string, JsonElement> Values,
    bool Running,
    ProjectCharacter? Character = null);
