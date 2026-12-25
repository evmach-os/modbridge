using System.Collections.Concurrent;
using Grpc.Core;
using MotorLlm.Protocolo.V1;

namespace ModBridge.Testing;

/// <summary>Fala → texto do motor falso: modelos, download na hora e transcrições combinadas pelo teste.</summary>
public sealed partial class FakeMotor
{
    /// <summary>O modelo recomendado já está no disco.</summary>
    public bool SpeechDownloaded { get; set; } = true;

    /// <summary>O que responder a cada trecho (padrão: "oi").</summary>
    public Func<PedidoTranscrever, Transcricao> Transcriber { get; set; } = _ => new Transcricao { Texto = "oi", Confianca = 0.9f, Idioma = "pt" };

    /// <summary>Os trechos recebidos.</summary>
    public ConcurrentQueue<PedidoTranscrever> Transcriptions { get; } = new();

    /// <summary>Quantas vezes o modelo de fala saiu da memória.</summary>
    public int SpeechUnloads => _speechUnloads;

    private int _speechUnloads;

    internal void SpeechUnloaded() => Interlocked.Increment(ref _speechUnloads);

    internal EstadoFala Speech() => new()
    {
        Disponivel = true,
        Modelos = { new ModeloFala { Nome = "whisper-small", Descricao = "Whisper small", Bytes = 190_085_487, Baixado = SpeechDownloaded, Recomendado = true } },
    };
}

internal sealed partial class FakeMotorService
{
    public override Task<EstadoFala> Fala(Vazio request, ServerCallContext context) => Task.FromResult(motor.Speech());

    public override Task<EstadoFala> BaixarFala(PedidoFala request, ServerCallContext context)
    {
        motor.SpeechDownloaded = true;
        return Task.FromResult(motor.Speech());
    }

    public override Task<EstadoFala> DescarregarFala(Vazio request, ServerCallContext context)
    {
        motor.SpeechUnloaded();
        return Task.FromResult(motor.Speech());
    }

    public override Task<Transcricao> Transcrever(PedidoTranscrever request, ServerCallContext context)
    {
        motor.Transcriptions.Enqueue(request);
        return Task.FromResult(motor.Transcriber(request));
    }
}
