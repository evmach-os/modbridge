using System.Text.Json;
using ModBridge.Authoring.Avatars;
using ModBridge.Authoring.Blender;
using ModBridge.Authoring.Coding;
using ModBridge.Llm;

namespace ModBridge.Studio.Rpc;

// Tipos da criação assistida: painel "Programar" (coding/*) e painel "Blender" (blender/*).
// Documentados em README.md (Ponte JS ↔ .NET) e em docs/STUDIO.md ("Programar com a IA do motor" e "Blender").

/// <summary><c>coding/run</c> e <c>blender/run</c>: um pedido em português.</summary>
/// <param name="Prompt">O pedido.</param>
/// <param name="Profile">Perfil de IA do projeto (vazio = o padrão).</param>
/// <param name="Model">Troca o modelo do perfil só nesta conversa (vazio = o do perfil).</param>
/// <param name="ShareView">Blender: mandar a imagem do viewport ao modelo.</param>
/// <param name="AllowPython">Blender: oferecer Python livre neste pedido (cada código ainda pede aprovação).</param>
internal sealed record AgentRunParams(string? Prompt, string? Profile, string? Model, bool ShareView = false, bool AllowPython = false);

/// <summary><c>coding/apply</c> e <c>coding/discard</c>: quais arquivos (nulo = todos).</summary>
internal sealed record CodingFilesParams(IReadOnlyList<string>? Paths);

/// <summary>Estado do painel "Programar".</summary>
/// <param name="Directory">Projeto aberto (nulo = nenhum).</param>
/// <param name="ReadOnly">O projeto usa um nativo: a IA não edita.</param>
/// <param name="Busy">Trabalhando num pedido.</param>
/// <param name="Model">Modelo da conversa (nulo = ainda não começou).</param>
/// <param name="Online">O modelo é online.</param>
/// <param name="Changes">Propostas com o diff.</param>
/// <param name="Applied">Lotes aplicados, o mais novo primeiro (o que "Desfazer" devolve).</param>
/// <param name="Errors">Erros da última compilação das propostas.</param>
/// <param name="Warnings">Avisos da última compilação.</param>
internal sealed record CodingStateDto(
    string? Directory,
    bool ReadOnly,
    bool Busy,
    string? Model,
    bool Online,
    IReadOnlyList<ProposedChange> Changes,
    IReadOnlyList<AppliedBatch> Applied,
    int Errors,
    int Warnings);

/// <summary><c>coding/apply</c> e <c>coding/undo</c>: os arquivos gravados (caminhos absolutos, para o editor recarregar).</summary>
internal sealed record CodingChangeDto(IReadOnlyList<string> Files, CodingStateDto State);

/// <summary><c>mod/start</c>: o mod pedido.</summary>
/// <param name="Request">O pedido em português.</param>
/// <param name="Game">Id do jogo (vazio = a IA descobre ou pergunta).</param>
internal sealed record ModStartParams(string? Request, string? Game, string? Profile, string? Model);

/// <summary><c>mod/answer</c> (resposta ou ajuste do cartão) e <c>mod/fix</c> (o que o usuário viu no jogo).</summary>
internal sealed record ModTextParams(string? Text, string? Profile, string? Model);

/// <summary><c>mod/create</c>: a pasta onde o projeto nasce.</summary>
internal sealed record ModCreateParams(string? Directory, string? Language = null);

/// <summary><c>mod/write</c>, <c>mod/rehearse</c> e <c>mod/play</c>: o modelo que escreve ou corrige.</summary>
internal sealed record ModPlayParams(string? Profile, string? Model);

/// <summary><c>mod/accept</c>: a assinatura do aviso que o usuário leu (<c>mod/safety</c>).</summary>
internal sealed record ModAcceptParams(string? Signature);

/// <summary><c>mod/restore</c>: a versão.</summary>
internal sealed record ModVersionParams(int Number);

/// <summary>Um jogo que dá para escolher.</summary>
internal sealed record ModGameDto(string Id, string Title);

/// <summary><c>mod/files</c>: arquivos gravados (absolutos), para o editor recarregar.</summary>
internal sealed record ModFilesDto(IReadOnlyList<string> Paths);

/// <summary>Estado do painel "Criar mod".</summary>
/// <param name="Enabled">Ligado nas Configurações.</param>
/// <param name="Working">Trabalho em andamento: <c>conversa</c>, <c>codigo</c>, <c>ensaio</c>, <c>inicio</c> ou <c>versao</c> (nulo = parado).</param>
/// <param name="Question">A pergunta esperando resposta.</param>
/// <param name="Card">O cartão: a aprovar (sem <paramref name="Directory"/>) ou o do mod aberto.</param>
/// <param name="Directory">O projeto do mod (nulo = ainda na conversa).</param>
/// <param name="OpenMod">Nome do mod aberto, também durante a conversa de outro (para voltar a ele).</param>
/// <param name="CurrentVersion">Versão igual ao disco (nula = há mudanças que não são versão).</param>
/// <param name="Report">O último ensaio ou execução.</param>
/// <param name="ReportFrom"><c>no ensaio</c> ou <c>no jogo</c>.</param>
/// <param name="Playing">Rodando no jogo por este painel.</param>
/// <param name="Played">Já rodou no jogo nesta versão: vale perguntar se funcionou.</param>
/// <param name="Rehearsed">Já passou num ensaio.</param>
/// <param name="Worked">O usuário disse que funcionou.</param>
/// <param name="Fixes">Correções automáticas desde o último relato do usuário.</param>
/// <param name="Active">É o projeto ativo (roda sozinho): a IA não mexe nele assim.</param>
internal sealed record ModStateDto(
    bool Enabled,
    string? Working,
    IReadOnlyList<ModGameDto> Games,
    ModQuestion? Question,
    ModCard? Card,
    string? Directory,
    string? OpenMod,
    IReadOnlyList<ModVersion> Versions,
    int? CurrentVersion,
    ModRunReport? Report,
    string? ReportFrom,
    bool Playing,
    bool Played,
    bool Rehearsed,
    bool Worked,
    int Fixes,
    int MaxFixes,
    bool Active);

/// <summary>Estado do painel "Blender".</summary>
/// <param name="Installs">Blenders achados (o primeiro é o usado).</param>
/// <param name="AddonVersion">Versão do add-on que vem com este ModBridge (nula = a ferramenta não veio).</param>
/// <param name="Connected">Conectado a um Blender.</param>
/// <param name="Waiting">Esperando o usuário clicar em "Conectar ao Studio" no Blender.</param>
/// <param name="Version">Versão do Blender conectado.</param>
/// <param name="Busy">Trabalhando num pedido ou enviando para o jogo.</param>
/// <param name="Paused">Pausado.</param>
/// <param name="GameRunning">O jogo está aberto (o envio guarda o avatar, mas não copia para o jogo).</param>
/// <param name="Avatars">A lista de aparência do jogo.</param>
/// <param name="Items">Os objetos do usuário no jogo.</param>
/// <param name="Mesh">Geração 3D em andamento (nulo = nenhuma).</param>
/// <param name="Motion">Extração de movimento em andamento (nulo = nenhuma).</param>
/// <param name="Game">O jogo que recebe os avatares e objetos (nulo = nenhum preparado aqui aceita).</param>
internal sealed record BlenderStateDto(
    IReadOnlyList<BlenderInstall> Installs,
    string? AddonVersion,
    bool Connected,
    bool Waiting,
    string? Version,
    bool Busy,
    bool Paused,
    bool GameRunning,
    IReadOnlyList<AvatarDto> Avatars,
    IReadOnlyList<ItemDto> Items,
    MeshProgress? Mesh,
    MeshProgress? Motion,
    string? Game);

/// <summary><c>blender/sendItem</c>: "Enviar objeto para o jogo".</summary>
/// <param name="Objects">Objetos da cena (vazio = os selecionados no Blender).</param>
/// <param name="Title">Nome no jogo.</param>
/// <param name="Weight">Peso no inventário.</param>
/// <param name="Material">madeira, metal, pedra, tecido ou vidro.</param>
internal sealed record BlenderSendItemParams(IReadOnlyList<string>? Objects, string? Title, double Weight, string? Material);

/// <summary><c>avatar/drop</c> e <c>avatar/appearance</c>.</summary>
/// <param name="Message">O que dizer.</param>
internal sealed record AvatarLiveResultDto(string Message);

/// <summary>Um nome da lista de aparência da companheira.</summary>
/// <param name="Bundled">Vem com o ModBridge.</param>
/// <param name="Avatar">Os dados do avatar do usuário (nulo nos do pacote).</param>
/// <param name="Editable">Dá para abrir no Blender: há a cena guardada, ou o Studio sabe montar o personagem.</param>
internal sealed record AvatarDto(string Name, bool Bundled, UserAvatar? Avatar, bool Editable);

/// <summary>Um objeto do usuário no jogo.</summary>
internal sealed record ItemDto(string Name, string Title, IReadOnlyList<double> SizeM, bool Editable);

/// <summary><c>blender/edit</c>: "Editar no Blender".</summary>
/// <param name="Name">Avatar ou objeto.</param>
/// <param name="Item">É um objeto.</param>
internal sealed record BlenderEditParams(string Name, bool Item);

/// <summary><c>blender/choose</c>, <c>blender/installAddon</c>: qual <c>blender.exe</c>.</summary>
internal sealed record BlenderPathParams(string? Path);

/// <summary><c>blender/open</c>: abre o Blender (com um .blend do usuário, se houver).</summary>
internal sealed record BlenderOpenParams(string? File);

/// <summary><c>blender/pause</c>.</summary>
internal sealed record BlenderPauseParams(bool Paused);

/// <summary><c>blender/operation</c>: uma operação do painel (só as de <c>BlenderService.PanelOperations</c>).</summary>
internal sealed record BlenderOperationParams(string Op, JsonElement? Args);

/// <summary><c>blender/meshStatus</c>: os geradores 3D do motor-llm, o aceite e os modelos prontos.</summary>
/// <param name="ConsentAccepted">O aceite vale para a versão atual do texto do motor.</param>
/// <param name="Ready">Modelos prontos que o motor guarda.</param>
/// <param name="Default">O gerador padrão do motor que vale agora (<c>local</c>, provedor ou <c>provedor:modelo</c>; vazio = nenhum).</param>
internal sealed record MeshStatusDto(bool ConsentAccepted, IReadOnlyList<Llm3DProvider> Providers, IReadOnlyList<MeshReadyDto> Ready, string Default);

/// <summary>Um modelo pronto no motor.</summary>
internal sealed record MeshReadyDto(string TaskId, string Provider, string Prompt, long Triangles, string Cost, string Model, bool CanRefine, bool IsRefined, bool CanOptimize, MeshLightDto? Optimization);

/// <summary>A versão leve comparada com a original.</summary>
/// <param name="Use"><c>near</c>, <c>normal</c> ou <c>far</c>.</param>
/// <param name="Similarity">De 0 a 1.</param>
internal sealed record MeshLightDto(string Use, float Similarity, long TrianglesBefore);

/// <summary><c>blender/meshOptimize</c>.</summary>
/// <param name="Use">De que distância o objeto será visto: <c>near</c>, <c>normal</c> ou <c>far</c>.</param>
internal sealed record MeshOptimizeParams(string TaskId, string? Use);

/// <summary><c>blender/meshEstimate</c>, <c>blender/meshGenerate</c> e a resposta de <c>blender/meshAsk</c>.</summary>
/// <param name="ImagePath">A imagem escolhida pelo usuário (vazio = texto → 3D).</param>
/// <param name="PaidConfirmed">O usuário confirmou esta geração paga vendo <paramref name="ShownCost"/>.</param>
internal sealed record MeshOrderDto(
    string Provider, string? Model, string? Prompt, string? ImagePath, bool HighQuality, bool PaidConfirmed, Llm3DCost? ShownCost, MeshPlacement? Placement);

/// <summary><c>blender/meshEstimate</c>.</summary>
/// <param name="Text">O custo por extenso.</param>
internal sealed record MeshCostDto(string Text, Llm3DCost Cost);

/// <summary><c>blender/meshRefine</c>, <c>blender/meshImport</c> (<paramref name="Placement"/>) e <c>blender/meshSave</c> (<paramref name="Path"/>).</summary>
internal sealed record MeshTaskParams(string TaskId, MeshPlacement? Placement, string? Path);

/// <summary><c>blender/meshGenerate</c>, <c>blender/meshImport</c>, <c>blender/meshSave</c>.</summary>
/// <param name="Ok">Deu certo (falso = cancelado, ou gerado sem entrar no Blender).</param>
/// <param name="TaskId">A tarefa no motor (nulo = não gerou).</param>
internal sealed record MeshResultDto(bool Ok, string Message, string? TaskId, BlenderStateDto State);

/// <summary><c>blender/meshAsk</c> (.NET → front-end): a IA quer gerar uma malha.</summary>
internal sealed record MeshAskDto(int Id, string Description, MeshPlacement Placement);

/// <summary><c>blender/meshAnswer</c>: o pedido confirmado pelo usuário (nulo = recusou).</summary>
internal sealed record MeshAnswerParams(int Id, MeshOrderDto? Order);

/// <summary><c>blender/motionStatus</c>: "Animação de vídeo".</summary>
/// <param name="Supported">O motor fala o protocolo 9 ou mais novo.</param>
/// <param name="Notice">O que falta (motor antigo, modelo por baixar); vazio = nada.</param>
/// <param name="Ready">Os movimentos prontos que o motor guarda.</param>
internal sealed record MotionStatusDto(bool Supported, string Notice, IReadOnlyList<MotionModelDto> Models, IReadOnlyList<MotionReadyDto> Ready);

/// <summary>Um modelo de movimento do motor.</summary>
internal sealed record MotionModelDto(string Id, string Name, string Description, bool IsReady, bool TracksHands, double MaxSeconds, string License);

/// <summary>Um movimento pronto no motor.</summary>
/// <param name="Warning">O que dizer da confiança baixa (nulo = nada).</param>
internal sealed record MotionReadyDto(string TaskId, string Name, double Seconds, int Fps, double Confidence, string? Warning);

/// <summary><c>blender/motionVideo</c>: o endereço da prévia do vídeo escolhido (nulo = sem prévia).</summary>
internal sealed record MotionVideoDto(string? Url);

/// <summary><c>blender/motionExtract</c>.</summary>
/// <param name="Apply">Aplicar ao terminar.</param>
/// <param name="Armature">Em qual armadura (vazio = a selecionada no Blender, ou a única).</param>
internal sealed record MotionExtractParams(MotionOrder Order, bool Apply, string? Armature);

/// <summary><c>blender/motionApply</c> (<paramref name="Armature"/>, <paramref name="InPlace"/>) e <c>blender/motionSave</c> (<paramref name="Path"/>).</summary>
internal sealed record MotionTaskParams(string TaskId, string? Armature, bool InPlace, string? Path);

/// <summary><c>blender/motionExtract</c>, <c>blender/motionApply</c>, <c>blender/motionSave</c>.</summary>
/// <param name="Ok">Deu certo (falso = cancelado, ou extraído sem entrar no Blender).</param>
/// <param name="Animation">A ação criada no Blender (nulo = nenhuma).</param>
internal sealed record MotionResultDto(bool Ok, string Message, string? TaskId, string? Animation, BlenderStateDto State);

/// <summary><c>blender/capture</c>.</summary>
internal sealed record BlenderCaptureDto(string DataUrl, int Width, int Height);

/// <summary><c>blender/pythonAsk</c> (.NET → front-end): o código que a IA quer rodar.</summary>
internal sealed record PythonAskDto(int Id, string Code);

/// <summary><c>blender/pythonAnswer</c>: a decisão do usuário.</summary>
internal sealed record PythonAnswerParams(int Id, bool Approved);

/// <summary><c>blender/send</c>: "Enviar para o jogo".</summary>
/// <param name="Character">Personagem na cena (nulo = o último).</param>
/// <param name="Name">Nome na lista de aparência.</param>
/// <param name="Draft">Texturas na metade do tamanho.</param>
internal sealed record BlenderSendParams(string? Character, string? Name, bool Draft);

/// <summary><c>blender/removeAvatar</c>.</summary>
internal sealed record AvatarNameParams(string Name);

/// <summary><c>blender/send</c>, <c>blender/installAvatars</c>, <c>blender/removeAvatar</c>.</summary>
/// <param name="Installed">Já está na pasta do jogo.</param>
/// <param name="Message">O que dizer.</param>
/// <param name="State">O estado novo.</param>
internal sealed record BlenderSendResultDto(bool Installed, string Message, BlenderStateDto State);
