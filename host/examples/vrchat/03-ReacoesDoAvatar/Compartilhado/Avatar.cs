// Avatar — nomes de parâmetros do avatar e ajudantes (chatbox com limite e emotes).
//
// Parâmetros de avatar (protocolo 1.2, capacidade entity.parameters) chegam no evento entity.parameters_changed
// e são ajustados com World.SetEntityParametersAsync. No VRChat:
// - "AFK" (bool, só leitura): o VRChat liga quando você fica ausente (menu aberto no desktop, headset tirado...);
// - "VRCEmote" (int): os emotes padrão (1 = acenar, 2 = aplaudir, 3 = apontar, 4 = comemorar, 5 = dançar...;
//   a lista exata depende do avatar). Põe o número, espera, volta a 0;
// - "MB_Acenar" (bool): um parâmetro SEU — crie no avatar (Expression Parameters + um toggle no Expression Menu)
//   com esse nome, ou troque a constante ToggleParameter pelo nome de um toggle que o avatar já tenha.

public static class Avatar
{
    public const string AfkParameter = "AFK";
    public const string EmoteParameter = "VRCEmote";
    public const string ToggleParameter = "MB_Acenar";

    public const int WaveEmote = 1;
    public const int CheerEmote = 4;

    public static readonly TimeSpan EmoteDuration = TimeSpan.FromSeconds(3);

    /// <summary>Intervalo mínimo entre mensagens do chatbox (limite do VRChat).</summary>
    public static readonly TimeSpan ChatInterval = TimeSpan.FromSeconds(1.5);

    private static readonly SemaphoreSlim ChatGate = new(1, 1);
    private static DateTimeOffset _lastChat = DateTimeOffset.MinValue;

    /// <summary>
    /// Escreve no chatbox respeitando o limite: se a última mensagem saiu há menos de 1,5 s, espera o resto.
    /// Sem player.chat, só registra no log.
    /// </summary>
    public static async Task SayAsync(ScriptContext ctx, string text, CancellationToken ct)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerChat))
        {
            ctx.Log.Info($"(sem player.chat) {text}");
            return;
        }

        await ChatGate.WaitAsync(ct);
        try
        {
            var wait = _lastChat + ChatInterval - DateTimeOffset.UtcNow;
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, ct);
            }

            await ctx.Session.Player.ChatAsync(text, ct: ct);
            _lastChat = DateTimeOffset.UtcNow;
            ctx.Log.Info($"chatbox ← {text}");
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"o chatbox recusou \"{text}\": {ex.Message}");
        }
        finally
        {
            ChatGate.Release();
        }
    }

    /// <summary>
    /// Toca um emote: VRCEmote = número, espera <paramref name="duration"/> e volta a 0 (mesmo se cancelado).
    /// Sem entity.parameters, tenta Npcs.PlayAnimationAsync no próprio jogador com "emote:número" (o adaptador do
    /// VRChat entende); sem nenhum dos dois, só avisa.
    /// </summary>
    public static async Task PlayEmoteAsync(ScriptContext ctx, int emote, TimeSpan duration, CancellationToken ct)
    {
        var caps = ctx.Session.Capabilities;
        if (!caps.Has(CapabilityNames.EntityParameters))
        {
            await PlayAnimationFallbackAsync(ctx, emote, duration, ct);
            return;
        }

        try
        {
            await ctx.Session.World.SetEntityParameterAsync(EmoteParameter, emote, ct: ct);
            ctx.Log.Info($"emote {emote} ({EmoteParameter} = {emote}).");
            await Task.Delay(duration, ct);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"o emote {emote} não tocou: {ex.Message}");
        }
        finally
        {
            await ResetEmoteAsync(ctx);
        }
    }

    private static async Task ResetEmoteAsync(ScriptContext ctx)
    {
        // Token próprio e curto: o do script pode já estar cancelado (projeto parando).
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await ctx.Session.World.SetEntityParameterAsync(EmoteParameter, 0, ct: timeout.Token);
        }
        catch (Exception ex) when (ex is ModBridgeException or OperationCanceledException or ObjectDisposedException)
        {
            // Sem jeito de voltar o emote agora: o VRChat volta sozinho quando o emote acaba.
        }
    }

    private static async Task PlayAnimationFallbackAsync(ScriptContext ctx, int emote, TimeSpan duration, CancellationToken ct)
    {
        var caps = ctx.Session.Capabilities;
        if (!caps.HasAll(CapabilityNames.NpcAnimation, CapabilityNames.PlayerQuery))
        {
            ctx.Log.Info($"sem entity.parameters nem npc.animation: o emote {emote} fica só no log.");
            return;
        }

        try
        {
            var me = await ctx.Session.Player.GetLocalAsync(ct);
            await ctx.Session.Npcs.PlayAnimationAsync(me.Id, $"emote:{emote}", duration: duration, ct: ct);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Info($"o jogo não tem o emote {emote} para o jogador: {ex.Message}");
        }
    }
}
