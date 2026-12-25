namespace ModBridge.Studio.Language;

/// <summary>Opções do <see cref="LanguageService"/>.</summary>
public sealed class LanguageServiceOptions
{
    /// <summary>
    /// Caminhos de DLLs extras que os scripts podem usar, além das referências padrão do runtime
    /// (assemblies da plataforma + SDK + Scripting + Google.Protobuf). Arquivos inexistentes são ignorados.
    /// </summary>
    public IReadOnlyList<string> AdditionalReferences { get; set; } = [];

    /// <summary>
    /// Autocomplete (completion + ajuda de assinatura) ligado ao criar o serviço. Desligado, nada de completion é
    /// criado nem aquecido. Pode ser trocado depois por <see cref="LanguageService.CompletionEnabled"/>.
    /// </summary>
    public bool CompletionEnabled { get; set; } = true;
}
