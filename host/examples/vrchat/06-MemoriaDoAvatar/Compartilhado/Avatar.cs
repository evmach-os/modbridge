// Avatar — os parâmetros do avatar que o assistente acompanha, os nomes dos emotes e dos humores, e o emote que o
// próprio assistente toca.
//
// Parâmetros (capacidade entity.parameters; as mudanças chegam no evento entity.parameters_changed):
// - "AFK" (bool, do VRChat, só leitura): o tempo ausente não conta como tempo jogado;
// - "VRCEmote" (int, do VRChat): os emotes que VOCÊ toca pelo Menu de Ação entram no histórico. Nos avatares
//   padrão: 1 acenar, 2 aplaudir, 3 apontar, 4 comemorar, 5 dançar (outros avatares podem ter outra lista);
// - "MB_Humor" (int, SEU): o humor do avatar, de 0 a 4 = neutro, feliz, triste, cansado, animado. Crie no avatar
//   (Expression Parameters + um submenu com cinco botões) ou troque MoodParameter por um parâmetro que já exista;
// - "MB_Marcar" (bool, SEU): toggle "lembre deste momento" (ligar marca; desligar não faz nada);
// - "MB_Lembrar" (bool, SEU): toggle "o que você lembra de mim?" (ligar = o resumo no chatbox).
// Sem os parâmetros seus, o resto funciona (sessões, tempo, emotes, nome, preferências, lugares pelo Studio).
//
// O emote do próprio assistente (o aceno das boas-vindas) volta pelo mesmo evento: PlayEmoteAsync marca o número por
// alguns segundos (IsOwnEmote), para ele não entrar no SEU histórico.

public static class Avatar
{
    public const string AfkParameter = "AFK";
    public const string EmoteParameter = "VRCEmote";
    public const string MoodParameter = "MB_Humor";
    public const string MarkParameter = "MB_Marcar";
    public const string RecallParameter = "MB_Lembrar";

    public const int WaveEmote = 1;

    private static readonly string[] EmoteNames = ["", "acenar", "aplaudir", "apontar", "comemorar", "dançar"];
    private static readonly string[] MoodNames = ["neutro", "feliz", "triste", "cansado", "animado"];
    private static readonly TimeSpan EmoteDuration = TimeSpan.FromSeconds(3);

    private static readonly object Sync = new();
    private static int _ownEmote;
    private static DateTimeOffset _ownEmoteUntil = DateTimeOffset.MinValue;

    /// <summary>"dançar" para 5; "emote 9" para números fora da lista.</summary>
    public static string EmoteName(int emote) =>
        emote > 0 && emote < EmoteNames.Length ? EmoteNames[emote] : $"emote {emote}";

    /// <summary>"feliz" para 1; "humor 7" para valores fora da lista.</summary>
    public static string MoodName(int mood) =>
        mood >= 0 && mood < MoodNames.Length ? MoodNames[mood] : $"humor {mood}";

    /// <summary>Número do emote pelo nome ("dançar", "dancar") ou pelo número ("5"); nulo se não reconhecer.</summary>
    public static int? ParseEmote(string? text)
    {
        var value = (text ?? string.Empty).Trim();
        if (int.TryParse(value, out var number))
        {
            return number is > 0 and < 256 ? number : null;
        }

        var compare = System.Globalization.CultureInfo.InvariantCulture.CompareInfo;
        const System.Globalization.CompareOptions loose =
            System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace;
        var index = Array.FindIndex(EmoteNames, name => name.Length > 0 && compare.Compare(name, value, loose) == 0);
        return index > 0 ? index : null;
    }

    /// <summary>Esse VRCEmote foi o próprio assistente que tocou, há poucos segundos?</summary>
    public static bool IsOwnEmote(int emote)
    {
        lock (Sync)
        {
            return emote == _ownEmote && DateTimeOffset.UtcNow < _ownEmoteUntil;
        }
    }

    /// <summary>AFK/Seated e outros só de leitura podem vir em parameters ou em extra (no VRChat, em extra).</summary>
    public static bool? ReadFlag(EntityState entity, string name)
    {
        if (entity.TryGetParameter<bool>(name, out var value))
        {
            return value;
        }

        return entity.Extra.TryGetValue(name, out var raw) ? raw.AsBool() : null;
    }

    /// <summary>
    /// Toca um emote: VRCEmote = n, espera, volta a 0 (mesmo se cancelado). Sem entity.parameters, não faz nada.
    /// </summary>
    public static async Task PlayEmoteAsync(ScriptContext ctx, int emote, CancellationToken ct)
    {
        if (emote <= 0 || !ctx.Session.Capabilities.Has(CapabilityNames.EntityParameters))
        {
            return;
        }

        lock (Sync)
        {
            _ownEmote = emote;
            _ownEmoteUntil = DateTimeOffset.UtcNow + EmoteDuration + TimeSpan.FromSeconds(2);
        }

        try
        {
            await ctx.Session.World.SetEntityParameterAsync(EmoteParameter, emote, ct: ct);
            await Task.Delay(EmoteDuration, ct);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"o emote {EmoteName(emote)} não tocou: {ex.Message}");
        }
        finally
        {
            // Token próprio e curto: o do script pode já estar cancelado (projeto parando).
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try
            {
                await ctx.Session.World.SetEntityParameterAsync(EmoteParameter, 0, ct: timeout.Token);
            }
            catch (Exception ex) when (ex is ModBridgeException or OperationCanceledException or ObjectDisposedException)
            {
                // O VRChat solta o emote sozinho quando ele acaba.
            }
        }
    }
}
