using ModBridge.Protocol.V1;

namespace ModBridge.Coop.Rules;

/// <summary>O host confere o golpe de um convidado antes de tirar a vida do inimigo.</summary>
public sealed class HitRules
{
    /// <summary>Corpo a corpo: o alcance da maior arma, mais o que dois andam durante o atraso da rede.</summary>
    public const double MeleeM = 7;

    /// <summary>Flecha e magia.</summary>
    public const double RangedM = 90;

    /// <summary>
    /// O jogo de quem bateu já conferiu o alcance e tirou a vida da cópia. O lugar do inimigo no jogo do host não serve para recusar: com o
    /// atraso, ele pode estar noutro ponto, e o golpe sumiria.
    /// </summary>
    public const string Landed = "hit";

    /// <summary>Um golpe só nunca vale mais que isto, ou que a vida inteira de quem o leva, quando ela é maior.</summary>
    public const double MaxAmount = 10_000;

    /// <summary>
    /// Golpes por segundo de um atacante num alvo: uma arma automática ou o fogo ferem quase a cada quadro, e um golpe recusado aqui faria
    /// a vida voltar no jogo de quem bateu.
    /// </summary>
    public const int MaxPerSecond = 120;

    /// <summary>E em todos: uma granada ou uma escopeta acerta muitos de uma vez.</summary>
    public const int MaxPerSecondInAll = 600;

    private readonly Dictionary<uint, Queue<(DateTimeOffset At, uint Target)>> _recent = [];

    /// <summary>
    /// O dano que vale; 0 = recusado. <paramref name="whole"/> = a vida inteira do alvo: um golpe que o matou no jogo de quem bateu o mata aqui também.
    /// <paramref name="key"/> = a chave do alvo.
    /// </summary>
    public double Judge(uint attacker, double amount, string cause, Vec3? from, Vec3? target, double scale, DateTimeOffset now, double whole = 0, uint key = 0)
    {
        if (!double.IsFinite(amount) || amount <= 0)
        {
            return 0;
        }

        var reach = cause is "attack" or "bash" ? MeleeM : RangedM;
        if (cause != Landed && (from is null || target is null || from.DistanceTo(target) > reach))
        {
            return 0;
        }

        var recent = _recent.TryGetValue(attacker, out var q) ? q : _recent[attacker] = new();
        while (recent.Count > 0 && now - recent.Peek().At > TimeSpan.FromSeconds(1))
        {
            recent.Dequeue();
        }

        if (recent.Count >= MaxPerSecondInAll || recent.Count(r => r.Target == key) >= MaxPerSecond)
        {
            return 0;
        }

        recent.Enqueue((now, key));
        return Math.Min(amount, Math.Max(MaxAmount, whole)) * scale;
    }

    /// <summary>Golpe entre jogadores (ou companheiras): só com fogo amigo, e nunca em si mesmo.</summary>
    public static bool Allowed(uint attacker, uint target, CoopOptions options) =>
        options.FriendlyFire && CoopKeys.PeerOf(attacker) != CoopKeys.PeerOf(target);
}
