using ModBridge.Sdk;

// Extensões parciais das mensagens geradas (mesmo assembly do código do Grpc.Tools).
namespace ModBridge.Protocol.V1;

/// <summary>
/// Protocolo 1.9 (complemento): um objeto do mundo (<c>World.GetObjectsAsync</c>). Ajudantes de leitura do
/// <c>extra</c>; nada aqui muda o formato no fio.
/// </summary>
public sealed partial class WorldObject
{
    /// <summary>O tipo de estação (<c>extra["station"]</c>, ver <see cref="CraftStations"/>); vazio se não é estação.</summary>
    public string Station() => ExtraText("station");

    /// <summary>O minério do veio (<c>extra["ore"]</c>), quando o jogo informa.</summary>
    public string Ore() => ExtraText("ore");

    /// <summary>O item no chão, <c>"id xN"</c> (<c>extra["item"]</c>), para <see cref="ObjectKinds.Item"/>.</summary>
    public string ItemText() => ExtraText("item");

    /// <summary>É deste kind (<see cref="ObjectKinds"/>)? Ignora maiúsculas.</summary>
    public bool IsKind(string kind) => string.Equals(Kind, kind, StringComparison.OrdinalIgnoreCase);

    private string ExtraText(string key) =>
        Extra.TryGetValue(key, out var v) && v is not null ? v.AsString() ?? string.Empty : string.Empty;
}
