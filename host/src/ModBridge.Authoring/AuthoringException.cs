namespace ModBridge.Authoring;

/// <summary>Erro esperado, com a mensagem pronta para o usuário (em português).</summary>
public class AuthoringException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// O modelo escolhido é online e o aceite dos "Modelos online" não está registrado no motor-llm: nada foi enviado.
/// </summary>
public sealed class OnlineConsentException(string message) : AuthoringException(message);
