using ModBridge.Protocol.V1;

namespace ModBridge.Coop.Rules;

/// <summary>O host confere o golpe de um convidado antes de tirar a vida do inimigo.</summary>
public sealed class HitRules
{
    /// <summary>Corpo a corpo: o alcance da maior arma, mais o que dois andam durante o atraso da rede.</summary>
    public const double MeleeM = 7;

    /// <summary>Flecha e magia.</summary>
    public const double RangedM = 90;

    /// <summary>Um golpe só nunca vale mais que isto.</summary>
    public const double MaxAmount = 10_000;

    /// <summary>Golpes por segundo de um atacante (magia contínua inclusive).</summary>
    public const int MaxPerSecond = 20;

    private readonly Dictionary<uint, Queue<DateTimeOffset>> _recent = [];

    /// <summary>O dano que vale; 0 = recusado.</summary>
    public double Judge(uint attacker, double amount, string cause, Vec3? from, Vec3? target, double scale, DateTimeOffset now)
    {
        if (!double.IsFinite(amount) || amount <= 0 || from is null || target is null)
        {
            return 0;
        }

        var reach = cause is "attack" or "bash" ? MeleeM : RangedM;
        if (from.DistanceTo(target) > reach)
        {
            return 0;
        }

        var recent = _recent.TryGetValue(attacker, out var q) ? q : _recent[attacker] = new();
        while (recent.Count > 0 && now - recent.Peek() > TimeSpan.FromSeconds(1))
        {
            recent.Dequeue();
        }

        if (recent.Count >= MaxPerSecond)
        {
            return 0;
        }

        recent.Enqueue(now);
        return Math.Min(amount, MaxAmount) * scale;
    }

    /// <summary>Golpe entre jogadores (ou companheiras): só com fogo amigo, e nunca em si mesmo.</summary>
    public static bool Allowed(uint attacker, uint target, CoopOptions options) =>
        options.FriendlyFire && CoopKeys.PeerOf(attacker) != CoopKeys.PeerOf(target);
}
