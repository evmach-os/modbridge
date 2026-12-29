namespace ModBridge.Coop.Meeting;

/// <summary>A sala no serviço que apresenta as pessoas. Os nomes são os do contrato dele.</summary>
public sealed record MeetingRoomDto(
    string Id, string Jogo, string? Nome, uint Maximo, string MinhaPessoaId, uint? MinhaVaga, string MeuEstado, IReadOnlyList<string>? Stun,
    IReadOnlyList<MeetingPersonDto>? Pessoas);

/// <summary>Alguém nela. <paramref name="Conta"/> nula = convidado sem conta, e o nome é texto livre.</summary>
public sealed record MeetingPersonDto(string PessoaId, string Nome, MeetingAccountDto? Conta, uint? Vaga, string Estado, string? Impressao, bool Amigo);

/// <summary>A conta de alguém, segundo o serviço.</summary>
public sealed record MeetingAccountDto(string Sub, string Nome);

/// <summary>O que volta ao abrir ou pedir para entrar. O acesso é uma credencial: nunca em log nem na tela.</summary>
public sealed record MeetingEntryDto(string Acesso, MeetingRoomDto Sala)
{
    /// <inheritdoc/>
    public override string ToString() => nameof(MeetingEntryDto);
}

/// <summary>O que mudou.</summary>
public sealed record MeetingNewsDto(long Versao, string? Fim, MeetingRoomDto? Sala, IReadOnlyList<MeetingSignalDto>? Sinais, string? Retomada)
{
    /// <inheritdoc/>
    public override string ToString() => $"{nameof(MeetingNewsDto)} {Versao}";
}

/// <summary>Um sinal de outra vaga.</summary>
public sealed record MeetingSignalDto(uint De, string Dados);

/// <summary>Um link novo.</summary>
public sealed record MeetingLinkDto(string Id, string Codigo, string Url)
{
    /// <inheritdoc/>
    public override string ToString() => nameof(MeetingLinkDto);
}

/// <summary>A sala de um link, antes de entrar.</summary>
public sealed record MeetingPreviewDto(string Jogo, string? Nome, uint Pessoas, uint Maximo);

/// <summary>O bilhete do relé.</summary>
public sealed record MeetingRelayDto(IReadOnlyList<string> Enderecos, string Bilhete, string Chave)
{
    /// <inheritdoc/>
    public override string ToString() => nameof(MeetingRelayDto);
}

/// <summary>O serviço recusou ou não respondeu.</summary>
/// <param name="code">O código dele (<see cref="MeetingErrors"/>), ou vazio = sem resposta.</param>
/// <param name="message">Em português, para mostrar.</param>
/// <param name="wait">Quanto esperar antes de tentar de novo.</param>
public sealed class MeetingException(string code, string message, TimeSpan? wait = null) : Exception(message)
{
    /// <summary>O código do serviço.</summary>
    public string Code { get; } = code;

    /// <summary>Quanto esperar antes de tentar de novo.</summary>
    public TimeSpan? Wait { get; } = wait;
}

/// <summary>Os erros do serviço que mudam o que se faz ou se diz.</summary>
public static class MeetingErrors
{
    /// <summary>A sala não está mais lá.</summary>
    public const string NotFound = "nao_encontrado";

    /// <summary>O relé está desligado ou cheio.</summary>
    public const string NoRelay = "rele_indisponivel";

    /// <summary>A frase para a pessoa.</summary>
    public static string Text(string code) => code switch
    {
        "convite_invalido" => "Este link não vale mais. Peça um novo a quem convidou.",
        "sala_cheia" => "A sala está cheia.",
        "nome_em_uso" => "Já há alguém com esse nome na sala. Mude o seu nome e tente de novo.",
        "muitas_requisicoes" => "Muitas tentativas seguidas. Espere um pouco e tente de novo.",
        "servidor_cheio" => "O servidor de convites está cheio agora. Tente mais tarde.",
        "jogo_desligado" => "O convite por link está desligado no servidor.",
        "conta_necessaria" => "O servidor de convites está pedindo uma conta.",
        NoRelay => "O servidor de passagem não está disponível.",
        "" => "O servidor de convites não respondeu. Confira a internet e tente de novo.",
        _ => "O servidor de convites recusou o pedido.",
    };

    /// <summary>Como o bridge diz que os dois computadores não se acharam (<c>PeerError::NoPath</c>); o resto da frase é técnico e fica no diagnóstico.</summary>
    private const string NoPathStart = "não consegui ligar os dois computadores";

    /// <summary>A frase para a pessoa quando a entrada falha.</summary>
    /// <param name="reason">O que o bridge disse.</param>
    /// <param name="noRelay">O servidor de passagem está desligado ou cheio.</param>
    /// <param name="hidden">A pessoa pediu para não mostrar o endereço dela.</param>
    public static string NotLinked(string reason, bool noRelay, bool hidden) =>
        !reason.Contains(NoPathStart, StringComparison.Ordinal) ? reason
        : !noRelay ? "Não deu para ligar os dois computadores, nem direto nem pelo servidor de passagem. Tente de novo; se continuar, copie o diagnóstico abaixo."
        : hidden ? "Você escolheu não mostrar o seu endereço, e o servidor de passagem está desligado. Desligue essa escolha em \"Convites por link\" e tente de novo."
        : $"Não deu para ligar os dois computadores direto, e o servidor de passagem está desligado. {OtherWay}";

    /// <summary>O que fazer sem ligação direta nem relé.</summary>
    public const string OtherWay = "Usem a mesma rede, ou Radmin VPN ou Hamachi, com o convite por código.";

    /// <summary>Por que a sala acabou no serviço.</summary>
    public static string End(string end) => end switch
    {
        "recusado" => "O host não aceitou a entrada.",
        "removido" => "O host tirou você da sala.",
        "vencida" => "O tempo da sala acabou.",
        _ => "A sala foi encerrada.",
    };
}
