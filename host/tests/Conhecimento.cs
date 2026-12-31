using System.Runtime.CompilerServices;

/// <summary>Os testes usam o que os conectores da pasta de prova sabem, como o programa.</summary>
internal static class Conhecimento
{
    [ModuleInitializer]
    internal static void Usar() => ModBridge.Runtime.ConnectorKnowledge.Use();
}
