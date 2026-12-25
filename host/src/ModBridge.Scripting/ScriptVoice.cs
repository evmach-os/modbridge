using ModBridge.Sdk;

namespace ModBridge.Scripting;

/// <summary>Como a fala é interpretada.</summary>
public enum VoiceEmotion
{
    /// <summary>Sem emoção marcada (o padrão).</summary>
    Neutral,

    /// <summary>Alegre.</summary>
    Happy,

    /// <summary>Sussurro.</summary>
    Whisper,

    /// <summary>Raiva.</summary>
    Angry,

    /// <summary>Medo.</summary>
    Afraid,

    /// <summary>Triste.</summary>
    Sad,

    /// <summary>Surpresa.</summary>
    Surprised,
}

/// <summary>Uma fala em voz alta.</summary>
/// <param name="Text">O texto.</param>
/// <param name="Emotion">A emoção.</param>
/// <param name="Intensity">0 a 1.</param>
/// <param name="Urgent">Corta a fala atual e descarta as que esperam.</param>
public sealed record VoiceLine(string Text, VoiceEmotion Emotion = VoiceEmotion.Neutral, double Intensity = ScriptVoice.DefaultIntensity, bool Urgent = false)
{
    /// <summary>Quem fala no mundo (nulo = ninguém em especial: a voz sai do centro).</summary>
    public IVoiceSource? Source { get; init; }

    /// <summary>Qual voz do motor-llm: vazio = a padrão; o nome dela (<c>Lucy</c>); ou <c>masculino</c>, <c>feminino</c>, <c>outros</c>.</summary>
    public string Voice { get; init; } = "";
}

/// <summary>Quem toca as falas (o Studio, quando o usuário ligou "A companheira fala"). Nada aqui liga a voz.</summary>
public interface IVoiceOutput
{
    /// <summary>Uma fala pedida agora seria tocada.</summary>
    bool Available { get; }

    /// <summary>Põe a fala na fila e volta na hora. Falso = não vai ser dita.</summary>
    bool Speak(VoiceLine line);

    /// <summary>Corta a fala atual e esvazia a fila.</summary>
    void Stop();

    /// <summary>A última vez que o usuário falou por cima e calou a companheira (nulo = nenhuma).</summary>
    VoiceCut? LastCut => null;
}

/// <summary>Uma fala interrompida pelo usuário.</summary>
/// <param name="Spoken">O que ela já tinha dito (aproximado, pelo tempo).</param>
/// <param name="Left">O que faltou dizer.</param>
/// <param name="At">Quando.</param>
public sealed record VoiceCut(string Spoken, string Left, DateTimeOffset At);

/// <summary>
/// A voz em voz alta para os scripts: <c>ctx.Voice.Speak("Cuidado!", VoiceEmotion.Afraid, urgent: true)</c>. É sempre um extra:
/// volta na hora, nunca lança e não faz nada quando a voz está desligada (o padrão), sem voz no motor-llm ou fora do Studio.
/// Só o usuário liga, na tela Áudio do Studio. O texto no jogo continua com <c>Companions.SayAsync</c>.
/// </summary>
public sealed class ScriptVoice
{
    /// <summary>A intensidade padrão: contida.</summary>
    public const double DefaultIntensity = 0.4;

    private readonly Func<IVoiceOutput?> _output;

    private readonly Func<GameSession>? _session;

    internal ScriptVoice(Func<IVoiceOutput?> output, Func<GameSession>? session = null) => (_output, _session) = (output, session);

    /// <summary>Uma fala pedida agora seria tocada.</summary>
    public bool Available => _output()?.Available == true;

    /// <summary>Fala em voz alta. Falso = não vai ser dita (voz desligada ou indisponível, texto vazio).</summary>
    /// <param name="text">O texto (acima de 600 letras, só o começo, até o fim de uma frase).</param>
    /// <param name="emotion">A emoção.</param>
    /// <param name="intensity">0 a 1. O padrão é contido; perto de 1 só quando a cena pede.</param>
    /// <param name="urgent">Corta a fala atual e descarta as que esperam.</param>
    /// <param name="companionId">Quem fala: a voz vem de onde a companheira está e, se o jogo souber tocá-la, quem joga junto também ouve. Nulo = sem posição, só neste computador.</param>
    /// <param name="voice">Qual voz: o nome de uma do motor-llm (<c>"Lucy"</c>) ou um perfil (<c>"masculino"</c>, <c>"feminino"</c>, <c>"outros"</c>, <c>"feminino jovem"</c>). Vazio = a padrão, que também vale se nenhuma servir.</param>
    public bool Speak(
        string text, VoiceEmotion emotion = VoiceEmotion.Neutral, double intensity = DefaultIntensity, bool urgent = false, string? companionId = null,
        string? voice = null)
    {
        if (string.IsNullOrWhiteSpace(text) || _output() is not { } output)
        {
            return false;
        }

        return output.Speak(new VoiceLine(text, emotion, double.IsFinite(intensity) ? Math.Clamp(intensity, 0.05, 1) : DefaultIntensity, urgent)
        {
            Source = string.IsNullOrEmpty(companionId) || _session is null ? null : new CompanionVoiceSource(_session(), companionId),
            Voice = voice?.Trim() ?? "",
        });
    }

    /// <summary>A última fala que o usuário interrompeu falando por cima: o que saiu e o que faltou. Nulo = nenhuma.</summary>
    public VoiceCut? LastCut => _output()?.LastCut;

    /// <summary>Corta a fala atual e esvazia a fila.</summary>
    public void Stop() => _output()?.Stop();
}
