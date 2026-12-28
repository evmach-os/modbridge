// CyberpunkScenes — o que é só do CYBERPUNK 2077 no corpo do parceiro: a aparência, sair de cena nas partes da história e
// voltar depois.
//
// O jogo diz no jogador (extra["in_scene"]) quando uma cena está com ele. O parceiro não é da história: com a opção
// "cyberpunkCenas" ligada, ele some nela e volta quando ela acaba, sem se apresentar de novo. A memória, o nome e o modo
// ficam, porque são dele e não do corpo.

public static class CyberpunkScenes
{
    public const string LookKey = "cyberpunkAparencia";
    public const string LeaveKey = "cyberpunkCenas";
    public const string FightKey = "cyberpunkCombate";

    /// <summary>A aparência de fábrica.</summary>
    public const string DefaultLook = "moradora";

    // Entre uma fala e outra da mesma cena o jogo solta o jogador por um instante: não é o fim dela.
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(4);

    private static readonly object Gate = new();
    private static bool _away;
    private static DateTimeOffset? _clearSince;

    /// <summary>Saiu por causa de uma cena e ainda não voltou?</summary>
    public static bool Away
    {
        get
        {
            lock (Gate)
            {
                return _away;
            }
        }
    }

    /// <summary>A aparência pedida ao jogo.</summary>
    public static string Look(ScriptContext ctx) =>
        ctx.Options.Get(LookKey, DefaultLook)?.Trim() is { Length: > 0 } look ? look : DefaultLook;

    /// <summary>Entra nas lutas do dono?</summary>
    public static bool Fights(ScriptContext ctx) => !PartnerGame.IsCyberpunk || ctx.Options.Get(FightKey, true);

    /// <summary>Uma cena da história está com o jogador?</summary>
    public static bool InScene(EntityState player) =>
        player.Extra.TryGetValue("in_scene", out var scene) && scene.AsBool() == true;

    /// <summary>Uma cena começou: sai dela, se a opção pede. Verdadeiro = saiu.</summary>
    public static async Task<bool> LeaveAsync(ScriptContext ctx, string id, CancellationToken ct)
    {
        if (!PartnerGame.IsCyberpunk || PartnerControl.Cause != "scene" || !ctx.Options.Get(LeaveKey, true))
        {
            return false;
        }

        await ctx.Session.Companions.DespawnAsync(id, ct);
        Partner.Lost();
        Partner.RetryLater(TimeSpan.Zero); // saiu porque quis: não é um sumiço, que faria o próximo chamado esperar
        lock (Gate)
        {
            _away = true;
            _clearSince = null;
        }

        ctx.Log.Info($"{Partner.Name} saiu de cena: é uma parte da história. Volta quando ela acabar.");
        return true;
    }

    /// <summary>Pode chamar o parceiro agora? Fora do Cyberpunk, sempre.</summary>
    public static async Task<bool> MayReturnAsync(ScriptContext ctx, CancellationToken ct)
    {
        if (!Away)
        {
            return true;
        }

        var player = await ctx.Session.Player.GetLocalAsync(ct);
        return Clear(InScene(player), DateTimeOffset.UtcNow);
    }

    /// <summary>A cena acabou mesmo? Só depois de uns segundos seguidos sem ela.</summary>
    public static bool Clear(bool inScene, DateTimeOffset now)
    {
        lock (Gate)
        {
            _clearSince = inScene ? null : _clearSince ?? now;
            return _clearSince is { } since && now - since >= Settle;
        }
    }

    /// <summary>Chegou: a cena ficou para trás.</summary>
    public static void Returned()
    {
        lock (Gate)
        {
            _away = false;
            _clearSince = null;
            PartnerControl.Restore();
        }
    }
}
