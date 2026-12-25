namespace ModBridge.Ai;

/// <summary>
/// Erro de uma chamada de IA, com uma frase em português que o usuário entende. <see cref="Outcome"/> diz o tipo
/// (o mesmo valor do rastro): <c>error</c>, <c>unavailable</c>, <c>timeout</c> ou <c>rateLimited</c>.
/// <see cref="OperationCanceledException"/> nunca vira <see cref="AiException"/>: passa direto.
/// </summary>
public class AiException : Exception
{
    /// <summary>Cria o erro.</summary>
    /// <param name="message">Frase para o usuário (pt-BR).</param>
    /// <param name="outcome">Resultado no rastro: <c>error</c>, <c>unavailable</c>, <c>timeout</c>, <c>rateLimited</c>.</param>
    /// <param name="profile">Perfil de IA envolvido, se houver.</param>
    /// <param name="inner">Erro de origem.</param>
    public AiException(string message, string outcome = "error", string? profile = null, Exception? inner = null)
        : base(message, inner)
    {
        Outcome = string.IsNullOrWhiteSpace(outcome) ? "error" : outcome;
        Profile = profile;
    }

    /// <summary>Resultado no rastro (<c>error</c>, <c>unavailable</c>, <c>timeout</c>, <c>rateLimited</c>).</summary>
    public string Outcome { get; }

    /// <summary>Perfil de IA envolvido (nulo se o erro aconteceu antes de escolher um).</summary>
    public string? Profile { get; }

    /// <summary>A chamada já foi registrada no rastro (evita registro duplo).</summary>
    internal bool Traced { get; private set; }

    /// <summary>Marca como registrada no rastro.</summary>
    internal void MarkTraced() => Traced = true;
}

/// <summary>
/// O motor-llm está fechado ou a conexão caiu. A reserva entre perfis não ajuda (é o mesmo motor): trate como
/// "IA desligada" e siga sem ela (as variantes <c>...OrDefault...</c> já fazem isso).
/// </summary>
public sealed class AiUnavailableException : AiException
{
    /// <summary>Cria o erro.</summary>
    public AiUnavailableException(string message, string? profile = null, Exception? inner = null)
        : base(message, "unavailable", profile, inner)
    {
    }
}

/// <summary>A IA não respondeu no prazo do perfil (ou de <c>AiRequest.Timeout</c>); a geração foi cancelada no motor.</summary>
public sealed class AiTimeoutException : AiException
{
    /// <summary>Cria o erro.</summary>
    public AiTimeoutException(string message, string? profile = null, Exception? inner = null)
        : base(message, "timeout", profile, inner)
    {
    }
}

/// <summary>O perfil passou do limite de chamadas por minuto (<see cref="AiProfile.MaxCallsPerMinute"/>).</summary>
public sealed class AiRateLimitedException : AiException
{
    /// <summary>Cria o erro.</summary>
    public AiRateLimitedException(string message, string? profile = null, Exception? inner = null)
        : base(message, "rateLimited", profile, inner)
    {
    }
}

/// <summary>
/// O pedido foi para um modelo ONLINE (<c>provedor:modelo</c>) e o usuário não aceitou (ou revogou), no motor-llm, o
/// envio de dados para fora do computador — e a reserva do perfil (<see cref="AiProfile.Fallback"/>) não tinha um
/// modelo local que servisse. Aceite em Studio › "IA e modelos" › Modelos online (ou na tela do motor), ou ponha um
/// perfil local na reserva. <see cref="AiException.Outcome"/> = <c>error</c>.
/// </summary>
public sealed class AiOnlineConsentRequiredException : AiException
{
    /// <summary>Cria o erro.</summary>
    public AiOnlineConsentRequiredException(string message, string? profile = null, Exception? inner = null)
        : base(message, "error", profile, inner)
    {
    }

    /// <summary>A frase para o usuário quando <paramref name="model"/> (online) foi recusado por falta do aceite.</summary>
    /// <param name="profile">O perfil que pediu.</param>
    /// <param name="model">O modelo online.</param>
    public static string Describe(string profile, string model) =>
        $"o perfil \"{profile}\" usa {(string.IsNullOrWhiteSpace(model) ? "um modelo online" : "o modelo online " + model.Trim())}, mas o uso de modelos online não foi aceito no motor-llm "
        + "(os dados do pedido sairiam do computador): aceite em \"IA e modelos\" › Modelos online, ou ponha um perfil "
        + "com modelo local na reserva";
}

/// <summary>
/// Nenhum perfil serve para o pedido (o modelo não aceita imagem, ferramentas, JSON ou áudio, não existe no motor ou
/// não carregou) e a reserva acabou.
/// </summary>
public sealed class AiNotSupportedException : AiException
{
    /// <summary>Cria o erro.</summary>
    public AiNotSupportedException(string message, string? profile = null, Exception? inner = null)
        : base(message, "error", profile, inner)
    {
    }
}

/// <summary>O pedido exigia o print da tela (<see cref="AiRequest.RequireScreen"/>) e não deu para tirá-lo.</summary>
/// <param name="reason">O motivo.</param>
public sealed class AiScreenUnavailableException(string reason) : AiException("print da tela indisponível: " + reason);
