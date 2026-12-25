using System.Runtime.CompilerServices;
using Grpc.Core;
using MotorLlm.Protocolo.V1;

namespace ModBridge.Llm;

/// <summary>O modelo padrão de uma função no motor (texto, transcrição, voz ou 3D).</summary>
/// <param name="Function"><c>texto</c>, <c>transcricao</c>, <c>voz</c> ou <c>3d</c>.</param>
/// <param name="Model">O principal (vazio = nenhum).</param>
/// <param name="Fallback">A reserva (vazio = nenhuma).</param>
/// <param name="Online">O principal roda num provedor externo.</param>
/// <param name="InUse">O que vale agora: o principal ou a reserva (vazio = nenhum disponível).</param>
public sealed record LlmFunctionDefault(string Function, string Model, string Fallback, bool Online, string InUse);

/// <summary>Um modelo de texto → voz.</summary>
/// <param name="Name">Local, ou <c>provedor:modelo</c>.</param>
/// <param name="Online">O texto de cada fala sai do computador.</param>
/// <param name="Ready">Dá para usar agora.</param>
/// <param name="Reason">Por que não dá.</param>
/// <param name="Emotions">Interpreta emoções (falso = a emoção é ignorada).</param>
public sealed record LlmVoiceModel(string Name, bool Online, bool Ready, string Reason, bool Emotions);

/// <summary>Uma voz criada no motor.</summary>
/// <param name="Id">Identificador.</param>
/// <param name="Name">Ex.: Lucy.</param>
/// <param name="Language">Ex.: <c>pt-BR</c>.</param>
/// <param name="Model">O modelo para o qual foi criada.</param>
/// <param name="Emotions">As emoções com referência própria.</param>
/// <param name="IsDefault">É a padrão.</param>
public sealed record LlmSavedVoice(string Id, string Name, string Language, string Model, IReadOnlyList<string> Emotions, bool IsDefault)
{
    /// <summary><c>masculino</c>, <c>feminino</c> ou <c>outros</c>; vazio = não informado (ou motor anterior a isso).</summary>
    public string Gender { get; init; } = "";

    /// <summary><c>adolescente</c>, <c>jovem</c>, <c>adulto</c> ou <c>idoso</c>; vazio = não informada.</summary>
    public string AgeGroup { get; init; } = "";

    /// <summary>De onde vieram as gravações, com o crédito, uma por item (protocolo v8). Vazia = sem gravações, ou motor anterior.</summary>
    public IReadOnlyList<string> Origins { get; init; } = [];

    /// <summary>As licenças das gravações: valem todas ao mesmo tempo (protocolo v8).</summary>
    public IReadOnlyList<string> Licenses { get; init; } = [];

    /// <summary>Uma pessoa declarou, em todas as gravações, que a voz é inventada ou autorizada (protocolo v8).</summary>
    public bool IsAuthorized { get; init; }

    /// <summary>Sintética ou inventada (<c>true</c>), de alguém real (<c>false</c>); nulo = não informado, ou motor anterior ao protocolo 8.</summary>
    public bool? IsSynthetic { get; init; }

    internal static string[] Lines(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// <summary>Estado do texto → voz no motor.</summary>
/// <param name="Available">Uma fala sem escolher nada funcionaria agora.</param>
/// <param name="Reason">Por que não.</param>
/// <param name="Models">Os modelos.</param>
/// <param name="Voices">As vozes salvas.</param>
public sealed record LlmVoiceStatus(bool Available, string Reason, IReadOnlyList<LlmVoiceModel> Models, IReadOnlyList<LlmSavedVoice> Voices)
{
    /// <summary>O motor em uso é anterior à voz (protocolo 5 ou menos).</summary>
    public static LlmVoiceStatus NotSupported { get; } = new(false, "Esta versão do motor-llm não gera voz. Atualize o motor-llm.", [], []);

    /// <summary>A voz padrão (nulo = nenhuma).</summary>
    public LlmSavedVoice? DefaultVoice => Voices.FirstOrDefault(v => v.IsDefault);

    /// <summary>
    /// A voz pedida: o id, o nome (<c>Lucy</c>) ou um perfil — <c>masculino</c>, <c>feminino</c> ou <c>outros</c>, com ou sem a idade
    /// (<c>feminino jovem</c>). No perfil, a padrão ganha se servir; depois, uma com gravações. Nulo = nenhuma serve.
    /// </summary>
    /// <param name="wanted">Vazio = a padrão.</param>
    public LlmSavedVoice? Find(string? wanted)
    {
        wanted = wanted?.Trim() ?? "";
        if (wanted.Length == 0)
        {
            return DefaultVoice;
        }

        var byName = Voices.FirstOrDefault(v => v.Id == wanted) ?? Voices.FirstOrDefault(v => string.Equals(v.Name, wanted, StringComparison.CurrentCultureIgnoreCase));
        if (byName is not null)
        {
            return byName;
        }

        var (gender, age) = ("", "");
        foreach (var word in wanted.ToLowerInvariant().Split([' ', ',', '-'], StringSplitOptions.RemoveEmptyEntries))
        {
            switch (word)
            {
                case "masculino" or "masculina" or "homem":
                    gender = "masculino";
                    break;
                case "feminino" or "feminina" or "mulher":
                    gender = "feminino";
                    break;
                case "outros" or "outro" or "outra":
                    gender = "outros";
                    break;
                case "adolescente" or "jovem" or "adulto" or "idoso":
                    age = word;
                    break;
                case "adulta" or "idosa":
                    age = word[..^1] + "o";
                    break;
                default:
                    return null;
            }
        }

        return Voices.Where(v => (gender.Length == 0 || v.Gender == gender) && (age.Length == 0 || v.AgeGroup == age))
            .OrderByDescending(v => v.IsDefault).ThenByDescending(v => v.Emotions.Count > 0).FirstOrDefault();
    }
}

/// <summary>O que falar.</summary>
/// <param name="Text">Até 600 caracteres.</param>
/// <param name="Emotion"><c>neutra</c>, <c>alegre</c>, <c>sussurro</c>, <c>raiva</c>, <c>medo</c>, <c>triste</c> ou <c>surpresa</c>.</param>
/// <param name="Intensity">0 a 1 (0 = o padrão do motor, contido).</param>
/// <param name="Voice">Id da voz (vazio = a padrão).</param>
/// <param name="Model">Vazio = o padrão da função voz.</param>
public sealed record LlmSpeakRequest(string Text, string Emotion = "neutra", float Intensity = 0, string Voice = "", string Model = "");

/// <summary>Um pedaço da fala.</summary>
/// <param name="SampleRate">Amostras por segundo (igual em todos os pedaços).</param>
/// <param name="Pcm">PCM de 16 bits, mono, little-endian.</param>
/// <param name="Model">Quem falou de fato (pode ser a reserva).</param>
/// <param name="FromCache">Repetição guardada na memória do motor.</param>
public sealed record LlmVoiceChunk(int SampleRate, ReadOnlyMemory<byte> Pcm, string Model, bool FromCache);

public sealed partial class MotorLlmClient
{
    /// <summary>O <see cref="LlmException.Reason"/> de quem pede uma fala sem voz ou modelo pronto.</summary>
    public const string VoiceUnavailable = "voz_indisponivel";

    /// <summary>O modelo padrão de cada função. Vazio num motor anterior ao protocolo 6.</summary>
    public async Task<IReadOnlyList<LlmFunctionDefault>> GetDefaultsAsync(CancellationToken ct = default)
    {
        var grpc = await ConectarAsync(ct).ConfigureAwait(false);
        try
        {
            var r = await grpc.PadroesAsync(new Vazio(), cancellationToken: ct).ConfigureAwait(false);
            return r.Padroes.Select(p => new LlmFunctionDefault(p.Funcao, p.Modelo, p.Reserva, p.Online, p.EmUso)).ToList();
        }
        catch (RpcException e) when (e.StatusCode == StatusCode.Unimplemented)
        {
            return [];
        }
        catch (RpcException e)
        {
            throw Traduzir(e);
        }
    }

    /// <summary>Os modelos de voz, as vozes salvas e se dá para falar agora. Num motor antigo, <see cref="LlmVoiceStatus.NotSupported"/>.</summary>
    public async Task<LlmVoiceStatus> GetVoiceAsync(CancellationToken ct = default)
    {
        var grpc = await ConectarAsync(ct).ConfigureAwait(false);
        try
        {
            var r = await grpc.VozAsync(new Vazio(), cancellationToken: ct).ConfigureAwait(false);
            return new LlmVoiceStatus(
                r.Disponivel,
                r.Motivo,
                r.Modelos.Select(m => new LlmVoiceModel(m.Nome, m.Online, m.Pronto, m.Motivo, m.Emocoes)).ToList(),
                r.Vozes.Select(v => new LlmSavedVoice(v.Id, v.Nome, v.Idioma, v.Modelo, [.. v.Emocoes], v.Padrao) { Gender = v.Genero switch { "homem" => "masculino", "mulher" => "feminino", "outro" => "outros", var g => g }, AgeGroup = v.Faixa, Origins = LlmSavedVoice.Lines(v.Origem), Licenses = LlmSavedVoice.Lines(v.Licenca), IsAuthorized = v.Autorizada, IsSynthetic = v.HasSintetica ? v.Sintetica : null }).ToList());
        }
        catch (RpcException e) when (e.StatusCode == StatusCode.Unimplemented)
        {
            return LlmVoiceStatus.NotSupported;
        }
        catch (RpcException e)
        {
            throw Traduzir(e);
        }
    }

    /// <summary>
    /// Transforma um texto em voz, em pedaços conforme ficam prontos. Parar de ler (ou cancelar) cancela a geração. Sem voz
    /// pronta lança <see cref="LlmException"/> com <see cref="LlmException.Reason"/> = <see cref="VoiceUnavailable"/>.
    /// </summary>
    public async IAsyncEnumerable<LlmVoiceChunk> SpeakAsync(LlmSpeakRequest request, [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var grpc = await ConectarAsync(ct).ConfigureAwait(false);
        using var call = grpc.Falar(
            new PedidoFalar
            {
                Texto = request.Text,
                Emocao = request.Emotion,
                Intensidade = request.Intensity,
                Voz = request.Voice,
                Modelo = request.Model,
            },
            cancellationToken: ct);
        var (rate, model, cached) = (0, "", false);
        while (true)
        {
            PedacoVoz piece;
            try
            {
                if (!await call.ResponseStream.MoveNext(ct).ConfigureAwait(false))
                {
                    yield break;
                }

                piece = call.ResponseStream.Current;
            }
            catch (RpcException e) when (e.StatusCode == StatusCode.Cancelled && ct.IsCancellationRequested)
            {
                throw new OperationCanceledException(ct);
            }
            catch (RpcException e) when (e.StatusCode == StatusCode.Unimplemented)
            {
                throw new LlmException(LlmVoiceStatus.NotSupported.Reason, CodigoErro.Desconhecido, e, VoiceUnavailable);
            }
            catch (RpcException e)
            {
                throw Traduzir(e);
            }

            if (rate == 0)
            {
                (rate, model, cached) = ((int)piece.TaxaHz, piece.Modelo, piece.DoCache);
                if (rate is < 8_000 or > 96_000)
                {
                    throw new LlmException($"O motor-llm mandou uma voz com taxa inválida ({rate} Hz).");
                }
            }

            if (piece.Pcm.Length > 0)
            {
                yield return new LlmVoiceChunk(rate, piece.Pcm.Memory, model, cached);
            }

            if (piece.Fim)
            {
                yield break;
            }
        }
    }
}
