using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>Testes que medem tempo: rodam depois dos outros e um de cada vez, para o computador carregado não esticar os prazos.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TimedCollection
{
    public const string Name = "tempo";
}
