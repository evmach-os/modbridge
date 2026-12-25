// Diary — o "diário" do assistente: abre e fecha sessões, soma o tempo jogado e anota emotes, humor, momentos,
// lugares e rotinas nas duas memórias (Memories.cs).
//
// Sessão = do momento em que o projeto conecta ao jogo até ele parar (ou o jogo fechar). A sessão em andamento fica
// guardada na própria memória global (fatos "sessaoAtual.*"), e o "sinal de vida" é o fato "ultimaVez", atualizado a
// cada pulso de 15 s. Por isso:
// - hot reload e quedas rápidas (menos de 2 min sem sinal) CONTINUAM a mesma sessão;
// - se o ModBridge fechou sem encerrar a sessão (travou, faltou luz...), a próxima abertura fecha a antiga com a hora
//   do último sinal e começa outra — nada se perde além de uns segundos.
// Ao fechar, a sessão vira um resumo ("25 min, 4 emotes (mais: dançar), humor feliz"): fato "ultimaSessao" e um
// episódio "sessao" na memória global, um episódio "visita" na deste mundo, e a afinidade com o dono sobe um pouco.
//
// Tempo jogado: a cada pulso, o tempo desde o pulso anterior entra em "segundosJogados" (global e deste mundo), na
// sessão e no humor atual — menos quando o avatar está AFK.
//
// Tudo que lê-soma-grava fica dentro de lock (Memories.Sync): o principal, o evento e as ações rodam em filas
// diferentes. Os campos estáticos (AFK, último pulso) se perdem num hot reload; o que importa está na memória.

using ModBridge.Memory;

/// <summary>Uma sessão que acabou de começar (para as boas-vindas).</summary>
/// <param name="Number">Nº da sessão, contando todas (em todos os mundos).</param>
/// <param name="Today">Quantas sessões hoje, contando esta.</param>
/// <param name="PreviousSeen">Quando o assistente viu o dono pela última vez antes desta (nulo = nunca).</param>
/// <param name="WorldVisits">Visitas a este mundo, contando esta.</param>
public sealed record SessionStart(long Number, long Today, DateTimeOffset? PreviousSeen, long WorldVisits);

public static class Diary
{
    /// <summary>Sem sinal por mais que isso, a sessão aberta é dada como encerrada.</summary>
    public static readonly TimeSpan ContinueWindow = TimeSpan.FromMinutes(2);

    private static DateTimeOffset? _lastPulse;
    private static bool _afk;
    private static DateTimeOffset? _afkSince;

    /// <summary>O avatar está AFK agora?</summary>
    public static bool IsAfk
    {
        get
        {
            lock (Memories.Sync)
            {
                return _afk;
            }
        }
    }

    /// <summary>
    /// Abre uma sessão: conta (total, hoje, neste mundo), registra o período do dia e o encontro com o dono. Nulo = já
    /// havia uma aberta e com sinal recente (hot reload ou o jogo voltou rápido): ela continua.
    /// </summary>
    public static SessionStart? BeginSession(ScriptContext ctx)
    {
        var owner = Memories.Owner(ctx);
        var world = Memories.World(ctx);
        lock (Memories.Sync)
        {
            var now = DateTimeOffset.Now;
            var lastSeen = owner.GetFact<DateTimeOffset?>(Fact.LastSeen);
            if (owner.HasFact(Fact.CurrentStart))
            {
                if (lastSeen is { } seen && now - seen < ContinueWindow)
                {
                    owner.SetFact(Fact.LastSeen, now);
                    return null;
                }

                // Ficou aberta (o ModBridge fechou sem encerrar): fecha com a hora do último sinal.
                CloseSession(owner, world, lastSeen ?? now, "encerrada sem aviso");
            }

            var number = Memories.Add(owner, Fact.Sessions);
            var date = now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            var today = owner.GetFact<string>(Fact.TodayDate) == date ? owner.GetFact<long>(Fact.TodaySessions) + 1 : 1;
            owner.SetFact(Fact.TodayDate, date);
            owner.SetFact(Fact.TodaySessions, today);
            if (!owner.HasFact(Fact.FirstSeen))
            {
                owner.SetFact(Fact.FirstSeen, now);
            }

            Memories.AddTo(owner, Fact.DayPeriods, Memories.PeriodWord(now));
            owner.SetFact(Fact.CurrentStart, now);
            owner.SetFact(Fact.CurrentNumber, number);
            owner.SetFact(Fact.LastSeen, now);
            owner.Met(Memories.OwnerKey);

            var visits = Memories.Add(world, Fact.Visits);
            world.SetFact(Fact.LastVisit, now);
            _lastPulse = now;
            return new SessionStart(number, today, lastSeen, visits);
        }
    }

    /// <summary>Fecha a sessão aberta (se houver) e devolve o resumo dela (nulo se não havia sessão).</summary>
    public static string? EndSession(ScriptContext ctx, string reason)
    {
        var owner = Memories.Owner(ctx);
        var world = Memories.World(ctx);
        lock (Memories.Sync)
        {
            return owner.HasFact(Fact.CurrentStart) ? CloseSession(owner, world, DateTimeOffset.Now, reason) : null;
        }
    }

    /// <summary>Marca "visto agora" (antes de um hot reload: a versão nova continua a mesma sessão).</summary>
    public static void Touch(ScriptContext ctx)
    {
        var owner = Memories.Owner(ctx);
        lock (Memories.Sync)
        {
            if (owner.HasFact(Fact.CurrentStart))
            {
                owner.SetFact(Fact.LastSeen, DateTimeOffset.Now);
            }
        }
    }

    /// <summary>
    /// O pulso (a cada 15 s, do script principal): lê AFK e humor do jogador (player.query), soma o tempo desde o pulso
    /// anterior e marca "visto agora".
    /// </summary>
    public static async Task PulseAsync(ScriptContext ctx)
    {
        await ReadPlayerAsync(ctx);

        var owner = Memories.Owner(ctx);
        var world = Memories.World(ctx);
        lock (Memories.Sync)
        {
            var now = DateTimeOffset.Now;

            // Depois de um hot reload o campo está vazio: o último sinal gravado na memória serve de ponto de partida.
            var from = _lastPulse ?? owner.GetFact<DateTimeOffset?>(Fact.LastSeen);
            _lastPulse = now;
            if (!owner.HasFact(Fact.CurrentStart))
            {
                return; // ainda sem sessão (o pulso pode chegar antes da conexão)
            }

            owner.SetFact(Fact.LastSeen, now);
            if (_afk || from is not { } since || now <= since || now - since > ContinueWindow)
            {
                return;
            }

            var seconds = (long)Math.Round((now - since).TotalSeconds);
            var mood = owner.GetFact<string>(Fact.Mood) ?? Avatar.MoodName(0);
            Memories.Add(owner, Fact.PlayedSeconds, seconds);
            Memories.Add(owner, Fact.CurrentSeconds, seconds);
            Memories.Add(world, Fact.PlayedSeconds, seconds);
            Memories.AddTo(owner, Fact.MoodSeconds, mood, seconds);
            Memories.AddTo(owner, Fact.CurrentMoods, mood, seconds);
        }
    }

    /// <summary>Liga/desliga o AFK. Ao voltar, devolve quanto tempo ficou fora; nos outros casos, nulo.</summary>
    public static TimeSpan? SetAfk(bool afk)
    {
        lock (Memories.Sync)
        {
            if (_afk == afk)
            {
                return null; // o VRChat às vezes repete o valor (ex.: ao trocar de avatar)
            }

            _afk = afk;
            var now = DateTimeOffset.Now;
            if (afk)
            {
                _afkSince = now;
                return null;
            }

            var away = _afkSince is { } since ? now - since : TimeSpan.Zero;
            _afkSince = null;
            _lastPulse = now; // o tempo AFK não entra no próximo pulso
            return away;
        }
    }

    /// <summary>Conta um emote SEU (VRCEmote). Devolve quantas vezes você já fez esse emote, em todas as sessões.</summary>
    public static long RecordEmote(ScriptContext ctx, int emote)
    {
        var owner = Memories.Owner(ctx);
        var name = Avatar.EmoteName(emote);
        lock (Memories.Sync)
        {
            if (owner.HasFact(Fact.CurrentStart))
            {
                Memories.AddTo(owner, Fact.CurrentEmotes, name);
            }

            return Memories.AddTo(owner, Fact.Emotes, name);
        }
    }

    /// <summary>
    /// Anota o humor (MB_Humor): fato "humor" e, quando muda, um episódio "humor: feliz → cansado". Devolve o nome
    /// novo se mudou; nulo se já era esse.
    /// </summary>
    public static string? RecordMood(ScriptContext ctx, int value)
    {
        var owner = Memories.Owner(ctx);
        var mood = Avatar.MoodName(value);
        lock (Memories.Sync)
        {
            var previous = owner.GetFact<string>(Fact.Mood);
            if (string.Equals(previous, mood, StringComparison.Ordinal))
            {
                return null;
            }

            owner.SetFact(Fact.Mood, mood);
            if (previous is not null)
            {
                owner.Remember(
                    $"Humor do dono: {previous} → {mood}.",
                    kind: "humor",
                    about: [Memories.OwnerKey, mood],
                    importance: 0.25,
                    source: Avatar.MoodParameter);
            }

            return mood;
        }
    }

    /// <summary>Marca um momento (MB_Marcar) na memória DESTE MUNDO. Devolve o número do momento.</summary>
    public static long MarkMoment(ScriptContext ctx)
    {
        var owner = Memories.Owner(ctx);
        var world = Memories.World(ctx);
        lock (Memories.Sync)
        {
            var now = DateTimeOffset.Now;
            var mood = owner.GetFact<string>(Fact.Mood) ?? Avatar.MoodName(0);
            var number = Memories.Add(world, Fact.Moments);
            world.Remember(
                $"Momento {number} marcado em {now:dd/MM} às {now:HH:mm} (humor {mood}).",
                kind: "momento",
                about: ["momento", mood],
                importance: 0.7,
                source: Avatar.MarkParameter);
            return number;
        }
    }

    /// <summary>Guarda um lugar (ação marcar-lugar) na memória DESTE MUNDO. Devolve quantos lugares há aqui.</summary>
    public static int MarkPlace(ScriptContext ctx, string name, string note)
    {
        var world = Memories.World(ctx);
        lock (Memories.Sync)
        {
            var places = world.GetFact<List<string>>(Fact.Places) ?? new List<string>();
            if (!places.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                places.Add(name);
            }

            world.SetFact(Fact.Places, places);
            world.Remember(
                note.Length > 0 ? $"Lugar \"{name}\": {note}" : $"Lugar \"{name}\" marcado.",
                kind: "lugar",
                about: [name],
                importance: 0.8,
                source: "marcar-lugar");
            return places.Count;
        }
    }

    /// <summary>Anota uma rotina do dono (ação anotar-rotina) na memória GLOBAL.</summary>
    public static void AddRoutine(ScriptContext ctx, string text)
    {
        Memories.Owner(ctx).Remember(
            $"Rotina: {text}",
            kind: "rotina",
            about: [Memories.OwnerKey],
            importance: 0.8,
            source: "anotar-rotina");
    }

    /// <summary>Grava as duas memórias agora (normalmente a gravação é automática).</summary>
    public static async Task SaveAsync(ScriptContext ctx, CancellationToken ct)
    {
        await Memories.Owner(ctx).SaveAsync(ct);
        await Memories.World(ctx).SaveAsync(ct);
    }

    // Lê AFK e humor do jogador: cobre o começo (antes de qualquer evento) e eventos perdidos.
    private static async Task ReadPlayerAsync(ScriptContext ctx)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerQuery))
        {
            return;
        }

        EntityState me;
        try
        {
            me = await ctx.Session.Player.GetLocalAsync(ctx.CancellationToken);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"não deu para ler o jogador: {ex.Message}");
            return;
        }

        if (Avatar.ReadFlag(me, Avatar.AfkParameter) is bool afk)
        {
            SetAfk(afk);
        }

        if (me.TryGetParameter<int>(Avatar.MoodParameter, out var mood))
        {
            RecordMood(ctx, mood);
        }
    }

    // Fecha a sessão aberta. Chamado com o lock.
    private static string CloseSession(CharacterMemory owner, CharacterMemory world, DateTimeOffset end, string reason)
    {
        var number = owner.GetFact<long>(Fact.CurrentNumber);
        var start = owner.GetFact<DateTimeOffset?>(Fact.CurrentStart) ?? end;
        var played = TimeSpan.FromSeconds(owner.GetFact<long>(Fact.CurrentSeconds));
        var emotes = owner.GetFact<Dictionary<string, long>>(Fact.CurrentEmotes) ?? new Dictionary<string, long>();
        var moods = owner.GetFact<Dictionary<string, long>>(Fact.CurrentMoods) ?? new Dictionary<string, long>();

        var parts = new List<string> { Memories.Duration(played) };
        var emoteCount = emotes.Values.Sum();
        if (emoteCount > 0)
        {
            var favorite = emotes.MaxBy(kv => kv.Value).Key;
            parts.Add($"{Memories.Plural(emoteCount, "emote", "emotes")} (mais: {favorite})");
        }

        if (moods.Count > 0)
        {
            parts.Add($"humor {moods.MaxBy(kv => kv.Value).Key}");
        }

        var recap = string.Join(", ", parts);
        owner.SetFact(Fact.LastSession, recap);
        owner.Remember(
            $"Sessão {number} ({start.ToLocalTime():dd/MM HH:mm}): {recap}.",
            kind: "sessao",
            about: [Memories.OwnerKey],
            importance: 0.4,
            source: reason);
        world.Remember($"Visita: {recap}.", kind: "visita", importance: 0.3, source: reason);
        if (played >= TimeSpan.FromMinutes(1))
        {
            // Afinidade em [-1, 1]: até +0,1 por sessão, conforme o tempo junto (1 h ≈ +0,1).
            owner.Adjust(Memories.OwnerKey, Math.Min(0.1, played.TotalMinutes / 600), $"{Memories.Duration(played)} juntos");
        }

        foreach (var key in new[] { Fact.CurrentStart, Fact.CurrentNumber, Fact.CurrentSeconds, Fact.CurrentEmotes, Fact.CurrentMoods })
        {
            owner.RemoveFact(key);
        }

        return recap;
    }
}
