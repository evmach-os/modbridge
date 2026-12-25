// PartnerTalk — falas e animações do parceiro, e chamadas "seguras" (um "não" do jogo vira log, não erro).
//
// Animações do companheiro no Minecraft (entidade modbridge:companion): idle, walk, wave, attack, pickup, give,
// talk, sit, dance e celebrate. Nome desconhecido → INVALID_ARGUMENT com a lista. O mock aceita qualquer nome.
// As falas aparecem no chat dos jogadores por perto com o nome em cima dele: "<Nova> texto" (ou "<Nova (Pedro)> texto"
// com mais jogadores no mundo — Compartilhado/PartnerNames.cs).

public static class PartnerTalk
{
    /// <summary>Gestos do modo ocioso. Ocioso ele não fala: frase periódica só para mostrar que está ativo enche o chat.</summary>
    public static readonly string[] IdleAnimations = ["wave", "dance", "sit", "celebrate"];

    public static readonly string[] DefendLines =
    [
        "Deixa comigo!",
        "Fica atrás de mim!",
        "Ninguém mexe com o meu parceiro!",
    ];

    public static readonly string[] VictoryLines =
    [
        "Esse não volta mais!",
        "Mais um!",
        "Tranquilo, tranquilo.",
    ];

    /// <summary>Uma opção ao acaso.</summary>
    public static string Pick(string[] options) => options[Random.Shared.Next(options.Length)];

    /// <summary>O que o parceiro diz ao trocar de modo.</summary>
    public static string ModeLine(PartnerState mode) => mode switch
    {
        PartnerState.Follow => "Certo, vou com você!",
        PartnerState.Collect => "Vou catar o que tiver pelo chão e te entregar.",
        PartnerState.Idle => "Vou ficar por aqui, de boa.",
        _ => "Entendido!",
    };

    /// <summary>Fala; se o jogo recusar, só registra no log (serve para ctx.Fire).</summary>
    public static async Task SayAsync(ScriptContext ctx, string companionId, string text, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(companionId))
        {
            return;
        }

        try
        {
            await ctx.Session.Companions.SayAsync(companionId, text, ct: ct);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"o parceiro não conseguiu falar: {ex.Message}");
        }
    }

    /// <summary>Toca uma animação; se o jogo recusar, só registra no log.</summary>
    public static async Task AnimateAsync(ScriptContext ctx, string companionId, string animation, TimeSpan duration, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(companionId))
        {
            return;
        }

        try
        {
            await ctx.Session.Companions.PlayAnimationAsync(companionId, animation, duration: duration, ct: ct);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"animação \"{animation}\" recusada: {ex.Message}");
        }
    }
}
