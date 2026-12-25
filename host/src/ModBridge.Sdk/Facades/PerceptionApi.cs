using ModBridge.Protocol.V1;

namespace ModBridge.Sdk;

/// <summary>Percepção dos NPCs (serviço <c>Perception</c>): quem cada observador vê e ouve.</summary>
public sealed class PerceptionApi : SessionApi
{
    internal PerceptionApi(GameSession session)
        : base(session)
    {
    }

    /// <summary>
    /// Relatório de percepção de um observador (<c>perception.vision</c> e/ou <c>perception.hearing</c>).
    /// </summary>
    public Task<PerceptionReport> GetAsync(string observerId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(observerId);
        var request = new GetPerceptionRequest { Session = SessionId, ObserverId = observerId };
        var capability = Session.Capabilities.Has(CapabilityNames.PerceptionVision)
            ? CapabilityNames.PerceptionHearing
            : CapabilityNames.PerceptionVision;
        return CallAsync(o => Raw.Perception.GetPerceptionAsync(request, o), capability, ct);
    }

    /// <summary>
    /// Ajusta campo de visão, alcances e oclusão (<paramref name="observerId"/> nulo = padrão de todos)
    /// (<c>perception.vision</c>).
    /// </summary>
    public Task<CommandReply> SetParamsAsync(
        PerceptionParams parameters,
        string? observerId = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        var request = new SetPerceptionParamsRequest
        {
            Session = SessionId,
            ObserverId = observerId ?? string.Empty,
            Params = parameters,
        };
        return CommandAsync(
            o => Raw.Perception.SetPerceptionParamsAsync(request, o),
            CapabilityNames.PerceptionVision,
            ct);
    }

    /// <summary>O observador vê <paramref name="entityId"/> agora (com linha de visada)?</summary>
    public async Task<bool> CanSeeAsync(string observerId, string entityId, CancellationToken ct = default)
    {
        var report = await GetAsync(observerId, ct).ConfigureAwait(false);
        return report.Seen.Any(s => s.Entity?.Id == entityId && s.LineOfSight);
    }
}
