using System.Security.Cryptography;
using ModBridge.Ai;
using ModBridge.Llm;
using ModBridge.Runtime;
using ModBridge.Runtime.Listening;
using ModBridge.Runtime.Speaking;
using ModBridge.Scripting;
using ModBridge.Sdk;
using ModBridge.Studio.Rpc;

namespace ModBridge.Studio.Services;

/// <summary>Estado de uma fonte na tela Áudio.</summary>
internal sealed record AudioSourceDto(string State, string Reason, string Device, bool Testing);

/// <summary>Um modelo de fala do motor-llm.</summary>
internal sealed record AudioModelDto(string Name, string Description, long Bytes, bool Downloaded, bool Downloading, long DownloadedBytes, string Error, bool Loaded, bool Recommended);

/// <summary>A voz da companheira: <c>off</c>, <c>muted</c>, <c>unavailable</c>, <c>ready</c> ou <c>speaking</c>.</summary>
internal sealed record AudioVoiceDto(string State, string Reason, string Voice, string Model, bool Online, bool Emotions);

/// <summary><c>audio/state</c>: tudo o que a tela Áudio e o indicador mostram.</summary>
internal sealed record AudioStateDto(
    AudioSettings Settings, AudioSourceDto Microphone, AudioSourceDto Game, IReadOnlyList<AudioModelDto> Models, string ModelProblem, AudioVoiceDto Voice);

/// <summary>Uma linha do histórico (só em memória).</summary>
internal sealed record AudioHistoryDto(
    long Id, long AtMs, string Source, bool Heard, string Text, string Reason, int DurationMs, float Db, float Speech, float Confidence, int ElapsedMs, bool Testing);

/// <summary><c>audio/level</c>.</summary>
internal sealed record AudioLevelDto(string Source, float RmsDb, float PeakDb, string State, float Speech, bool Limited);

/// <summary><c>audio/voices</c>: uma voz salva no motor-llm.</summary>
internal sealed record SavedVoiceDto(string Name, string Gender, string AgeGroup, bool IsDefault);

internal sealed record AudioDeviceDto(string Id, string Name, bool IsDefault);

/// <summary><c>audio/test</c>: <c>microphone</c>, <c>game</c> ou nulo (termina).</summary>
internal sealed record AudioTestParams(string? Source);

/// <summary><c>audio/mute</c>: silencia (ou volta a ouvir) o microfone.</summary>
internal sealed record AudioMuteParams(bool Muted);

/// <summary><c>audio/voiceTest</c>: a frase a dizer (vazio = cala).</summary>
internal sealed record AudioVoiceTestParams(string? Text);

/// <summary><c>audio/downloadModel</c>.</summary>
internal sealed record AudioModelParams(string Model);

/// <summary>
/// A escuta (<see cref="AudioListening"/>) e a voz da companheira (<see cref="CompanionVoice"/>) no app: vivem enquanto o ModBridge vive, também só na bandeja. A tela Áudio é a
/// ÚNICA que liga uma fonte ou a voz: não há método no SDK, na CLI nem no MCP, e o bridge só aceita a chave deste processo.
/// </summary>
internal sealed class AudioStudioService : IAsyncDisposable
{
    private readonly RuntimeService _runtime;
    private volatile ProjectHost? _manual;

    public AudioStudioService(RuntimeService runtime)
    {
        _runtime = runtime;
        var store = new AudioSettingsStore(ModBridgeHome.PathOf("audio.json"), Seal, Unseal);
        Listening = new AudioListening(
            store, runtime.AudioKey, () => runtime.ControlAddress, Consumer, new MotorSpeechToText(() => AiMotors.Get(null)));
        Listening.Changed += () => Changed?.Invoke();
        Listening.HistoryAdded += LogHeard;
        Voice = new CompanionVoice(() => Listening.Settings.Companion, new MotorTextToSpeech(() => AiMotors.Get(null)), new WindowsVoiceDevice());
        Voice.Changed += () => Changed?.Invoke();
        Listening.OwnVoice = Voice;
        Listening.Level += Voice.Hear;
        runtime.Voice = Voice;
    }

    public AudioListening Listening { get; }

    /// <summary>A voz da companheira.</summary>
    public CompanionVoice Voice { get; }

    /// <summary>O estado mudou (thread do pool).</summary>
    public event Action? Changed;

    /// <summary>O projeto rodando pelo Studio (F5); nulo = nenhum (vale o projeto ativo em segundo plano).</summary>
    public void SetManualHost(ProjectHost? host) => _manual = host;

    public void SetMicrophoneMuted(bool muted)
    {
        var s = Listening.Settings;
        Listening.Update(s with { Microphone = s.Microphone with { Muted = muted } });
        Changed?.Invoke();
    }

    public void SetVoiceMuted(bool muted)
    {
        var s = Listening.Settings;
        Listening.Update(s with { Companion = s.Companion with { Muted = muted } });
        Voice.Refresh();
    }

    /// <summary>Liga os métodos <c>audio/*</c> e as notificações à página.</summary>
    public void Register(JsonRpcHost rpc)
    {
        rpc.Handle<AudioStateDto>("audio/state", _ => Task.FromResult(State()));
        rpc.Handle<AudioSettings, AudioStateDto>("audio/save", (settings, _) => Task.Run(() =>
        {
            var before = Listening.Settings.Companion;
            if (Listening.Update(settings).Companion != before)
            {
                Voice.Refresh();
            }

            return State();
        }));
        rpc.Handle<AudioStateDto>("audio/voiceRefresh", _ => Task.Run(() =>
        {
            Voice.Refresh();
            return State();
        }));
        rpc.Handle<AudioMuteParams, AudioStateDto>("audio/voiceMute", (p, _) => Task.Run(() =>
        {
            SetVoiceMuted(p.Muted);
            return State();
        }));
        rpc.Handle<AudioVoiceTestParams, AudioStateDto>("audio/voiceTest", (p, _) => Task.Run(() =>
        {
            if (string.IsNullOrWhiteSpace(p.Text))
            {
                Voice.Stop();
            }
            else
            {
                Voice.Test(p.Text);
            }

            return State();
        }));
        // Para escolher a voz nas opções de um projeto. Com o motor fechado, lança: a tela mostra só o valor salvo.
        rpc.Handle<IReadOnlyList<SavedVoiceDto>>("audio/voices", async ct =>
            [.. (await AiMotors.Get(null).GetVoiceAsync(ct).ConfigureAwait(false)).Voices.Select(v => new SavedVoiceDto(v.Name, v.Gender, v.AgeGroup, v.IsDefault))]);
        rpc.Handle<IReadOnlyList<AudioDeviceDto>>("audio/outputs", _ => Task.Run<IReadOnlyList<AudioDeviceDto>>(
            () => Voice.Devices.Select(d => new AudioDeviceDto(d.Id, d.Name, false)).ToList()));
        rpc.Handle<AudioMuteParams, AudioStateDto>("audio/mute", (p, _) => Task.Run(() =>
        {
            SetMicrophoneMuted(p.Muted);
            return State();
        }));
        rpc.Handle<AudioTestParams, AudioStateDto>("audio/test", (p, _) => Task.Run(() =>
        {
            Listening.Test(p.Source switch
            {
                "microphone" => AudioSource.Microphone,
                "game" => AudioSource.Game,
                _ => null,
            });
            return State();
        }));
        rpc.Handle<IReadOnlyList<AudioDeviceDto>>("audio/devices", async ct =>
        {
            try
            {
                return (await Listening.ListMicrophonesAsync(ct)).Select(d => new AudioDeviceDto(d.Id, d.Name, d.IsDefault)).ToList();
            }
            catch (ModBridgeException ex)
            {
                throw new StudioException("Não deu para listar os microfones: " + ex.Message);
            }
        });
        rpc.Handle<IReadOnlyList<AudioHistoryDto>>("audio/history", _ => Task.FromResult<IReadOnlyList<AudioHistoryDto>>(Listening.History.Select(ToDto).ToList()));
        rpc.Handle<object?>("audio/clearHistory", _ =>
        {
            Listening.ClearHistory();
            return Task.FromResult<object?>(null);
        });
        rpc.Handle<AudioModelParams, AudioStateDto>("audio/downloadModel", async (p, ct) =>
        {
            try
            {
                await AiMotors.Get(null).DownloadSpeechModelAsync(p.Model, ct);
            }
            catch (LlmException ex)
            {
                throw new StudioException(JsonRpcHost.Describe(ex));
            }

            Listening.RefreshModels();
            return State();
        });

        Changed += () => rpc.Notify("audio/changed", State());
        Listening.Level += l => rpc.Notify("audio/level", new AudioLevelDto(Name(l.Source), l.RmsDb, l.PeakDb, l.State, l.Speech, l.Limited));
        Listening.HistoryAdded += item => rpc.Notify("audio/heard", ToDto(item));
    }

    public async ValueTask DisposeAsync()
    {
        await Voice.DisposeAsync();
        await Listening.DisposeAsync();
    }

    private AudioStateDto State()
    {
        var (status, problem) = Listening.Models;
        return new AudioStateDto(
            Listening.Settings,
            ToDto(Listening.Status(AudioSource.Microphone)),
            ToDto(Listening.Status(AudioSource.Game)),
            (status?.Models ?? []).Select(m => new AudioModelDto(m.Name, m.Description, m.Bytes, m.Downloaded, m.Downloading, m.DownloadedBytes, m.Error, m.Loaded, m.Recommended)).ToList(),
            problem,
            ToDto(Voice.Status));
    }

    private AudioConsumer? Consumer()
    {
        var host = _manual ?? _runtime.AgentHost;
        return host is { IsRunning: true }
            ? new AudioConsumer(host.Session.Id, host.ListensTo(EventTypes.PlayerVoice), host.ListensTo(EventTypes.HearingSpeech))
            : null;
    }

    private static string Name(AudioSource source) => source == AudioSource.Microphone ? "microphone" : "game";

    private static AudioSourceDto ToDto(AudioSourceStatus s) => new(s.State.ToString().ToLowerInvariant(), s.Reason, s.Device, s.Testing);

    private static AudioVoiceDto ToDto(CompanionVoiceStatus v) => new(v.State.ToString().ToLowerInvariant(), v.Reason, v.Voice, v.Model, v.Online, v.Emotions);

    // O que o microfone entendeu vai também para o Console: é onde se olha quando a resposta não veio. Barulho não.
    private void LogHeard(AudioHistoryItem h)
    {
        if (h.Source == AudioSource.Microphone && h.ConsoleLine is { } line)
        {
            _runtime.WriteLog(h.Heard || h.Reason != "error" ? ScriptLogLevel.Info : ScriptLogLevel.Warning, "microfone", line);
        }
    }

    private static AudioHistoryDto ToDto(AudioHistoryItem h) => new(
        h.Id, h.At.ToUnixTimeMilliseconds(), Name(h.Source), h.Heard, h.Text, h.Reason, h.DurationMs, h.Db, h.Speech, h.Confidence, h.ElapsedMs, h.Testing);

    // O selo dos ajustes: a proteção de dados do Windows, só deste usuário.
    private static readonly byte[] s_entropy = "ModBridge.Audio"u8.ToArray();

    private static byte[] Seal(byte[] digest) => ProtectedData.Protect(digest, s_entropy, DataProtectionScope.CurrentUser);

    private static byte[]? Unseal(byte[] seal)
    {
        try
        {
            return ProtectedData.Unprotect(seal, s_entropy, DataProtectionScope.CurrentUser);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}
