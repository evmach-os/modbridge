using System.Diagnostics;
using System.Text.Json;

namespace ModBridge.Ai;

public sealed partial class AiRequest
{
    /// <summary>
    /// Envia e devolve o resultado com a resposta em JSON no esquema <paramref name="jsonSchema"/> (o motor só deixa o
    /// modelo escrever JSON válido nele). Para quando o esquema é montado na hora (ex.: a lista de habilidades vira um
    /// <c>enum</c>) e não cabe num tipo C#. <see cref="AiResult.Text"/> = o JSON; ferramentas não são usadas. Mesmo
    /// caminho de <see cref="DecideAsync{T}"/>: perfil, reserva, conversa, prazo, limite e rastro.
    /// </summary>
    /// <param name="jsonSchema">O JSON Schema (um objeto).</param>
    /// <param name="ct">Cancelamento.</param>
    /// <exception cref="ArgumentException">Esquema vazio ou que não é JSON.</exception>
    /// <exception cref="AiException">Como em <see cref="AskAsync"/>, ou a resposta não veio em JSON.</exception>
    public async Task<AiResult> SendJsonAsync(string jsonSchema, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jsonSchema);
        try
        {
            using var _ = JsonDocument.Parse(jsonSchema);
        }
        catch (JsonException e)
        {
            throw new ArgumentException($"O esquema não é JSON válido: {e.Message}", nameof(jsonSchema), e);
        }

        if (_tools is not null || _gameTools is not null)
        {
            Env.Log.Debug("IA: o pedido com esquema JSON não usa ferramentas; elas foram ignoradas neste pedido.");
        }

        var started = Stopwatch.GetTimestamp();
        var (primary, prepared) = await StartAsync(_profile, "decide", started, acquire: true, ct).ConfigureAwait(false);
        var spec = new CallSpec
        {
            Mode = CallMode.Json,
            Primary = primary,
            Kind = "decide",
            Started = started,
            UseTools = false,
            Schema = jsonSchema,
        };
        var (result, _) = await RunAsync<JsonElement>(prepared, spec, ct).ConfigureAwait(false);
        return result;
    }
}
