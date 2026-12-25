using System.Collections.Concurrent;
using Google.Protobuf;
using Grpc.Core;
using MotorLlm.Protocolo.V1;

namespace ModBridge.Testing;

/// <summary>Texto → voz do motor falso (protocolo 6): uma voz "Lucy" e pedaços de silêncio no ritmo combinado pelo teste.</summary>
public sealed partial class FakeMotor
{
    /// <summary>Falso = um motor anterior à voz (Padroes, Voz e Falar não existem).</summary>
    public bool VoiceSupported { get; set; } = true;

    /// <summary>Há voz e modelo prontos.</summary>
    public bool VoiceReady { get; set; } = true;

    /// <summary>O modelo de voz em uso (<c>provedor:modelo</c> = online).</summary>
    public string VoiceModel { get; set; } = "voz-local";

    /// <summary>O idioma da voz.</summary>
    public string VoiceLanguage { get; set; } = "pt-BR";

    /// <summary>A voz online ainda não foi aceita no motor.</summary>
    public bool VoiceNeedsConsent { get; set; }

    /// <summary>Quanto dura cada fala.</summary>
    public TimeSpan VoiceLength { get; set; } = TimeSpan.FromMilliseconds(300);

    /// <summary>Espera antes do primeiro pedaço.</summary>
    public TimeSpan VoiceDelay { get; set; }

    /// <summary>As falas pedidas.</summary>
    public ConcurrentQueue<PedidoFalar> Spoken { get; } = new();

    /// <summary>Quantas gerações o cliente cancelou.</summary>
    public int VoiceCancels => _voiceCancels;

    private int _voiceCancels;

    internal void VoiceCancelled() => Interlocked.Increment(ref _voiceCancels);
}

internal sealed partial class FakeMotorService
{
    private const int VoiceRate = 24_000;

    private void RequireVoice()
    {
        if (!motor.VoiceSupported)
        {
            throw new RpcException(new Status(StatusCode.Unimplemented, "método desconhecido"));
        }
    }

    public override Task<ListaPadroes> Padroes(Vazio request, ServerCallContext context)
    {
        RequireVoice();
        return Task.FromResult(new ListaPadroes
        {
            Padroes = { new PadraoFuncao { Funcao = "voz", Modelo = motor.VoiceModel, Online = motor.VoiceModel.Contains(':'), EmUso = motor.VoiceReady ? motor.VoiceModel : "" } },
        });
    }

    public override Task<EstadoVoz> Voz(Vazio request, ServerCallContext context)
    {
        RequireVoice();
        return Task.FromResult(new EstadoVoz
        {
            Disponivel = motor.VoiceReady,
            Motivo = motor.VoiceReady ? "" : "Nenhuma voz criada.",
            Modelos = { new ModeloVoz { Nome = motor.VoiceModel, Online = motor.VoiceModel.Contains(':'), Pronto = motor.VoiceReady, Emocoes = true } },
            Vozes = { new VozSalva { Id = "v1", Nome = "Lucy", Idioma = motor.VoiceLanguage, Modelo = motor.VoiceModel, Padrao = true, Genero = "feminino" }, new VozSalva { Id = "v2", Nome = "Kael", Idioma = motor.VoiceLanguage, Modelo = motor.VoiceModel, Genero = "homem", Faixa = "adulto" } },
        });
    }

    public override async Task Falar(PedidoFalar request, IServerStreamWriter<PedacoVoz> responseStream, ServerCallContext context)
    {
        RequireVoice();
        motor.Spoken.Enqueue(request);
        if (motor.VoiceNeedsConsent)
        {
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "Aceite o envio online no motor."), new Metadata { { "motivo", "consentimento_online" } });
        }

        if (!motor.VoiceReady)
        {
            throw new RpcException(new Status(StatusCode.Unavailable, "Nenhuma voz criada."), new Metadata { { "motivo", "voz_indisponivel" } });
        }

        try
        {
            await Task.Delay(motor.VoiceDelay, context.CancellationToken);
            var bytes = (int)(motor.VoiceLength.TotalSeconds * VoiceRate) * 2;
            var first = new PedacoVoz { TaxaHz = VoiceRate, Modelo = motor.VoiceModel, Pcm = ByteString.CopyFrom(new byte[bytes / 2 & ~1]) };
            await responseStream.WriteAsync(first, context.CancellationToken);
            await responseStream.WriteAsync(new PedacoVoz { Pcm = ByteString.CopyFrom(new byte[bytes - first.Pcm.Length]) }, context.CancellationToken);
            await responseStream.WriteAsync(new PedacoVoz { Fim = true, DuracaoMs = (uint)motor.VoiceLength.TotalMilliseconds }, context.CancellationToken);
        }
        catch (OperationCanceledException)
        {
            motor.VoiceCancelled();
            throw;
        }
    }
}
