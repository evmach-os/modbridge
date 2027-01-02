using ModBridge.Coop.Rules;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Coop;

// O progresso dividido (§26.8): cada um no próprio mundo e save; portas, atalhos e chefes feitos com a sala aberta valem para todos.
public sealed partial class CoopPlay
{
    private const int MarksPerNote = 256;
    private const int MaxHeld = 64;
    private const int MaxUnknown = 1024;

    private readonly ProgressBook _progress;
    private readonly List<ProgressNote> _held = [];                    // chegou antes de o jogo dizer o que divide
    private readonly Dictionary<string, (uint From, ProgressMark Mark)> _unknown = new(StringComparer.Ordinal);   // o jogo daqui ainda não as mostrou
    private readonly Dictionary<string, long> _since = new(StringComparer.Ordinal);   // host: em que ponto cada pessoa entrou
    private readonly HashSet<uint> _newcomers = [];                    // host: entraram antes de o jogo daqui dizer como está o mundo
    private readonly HashSet<(string Key, uint State)> _worldSeen = [];   // host: o que o mundo daqui já mostrou feito
    private readonly ICoopSaves? _saves;
    private bool _shareWorld;
    private bool _shareMilestones;
    private string? _progressSave;
    private CoopSaveSource? _saveSource;
    private string? _saveCopy;
    private string? _progressProblem;

    /// <summary>Muda o que você divide. Vale daqui para a frente, para o que manda e para o que recebe.</summary>
    public void SetSharing(bool world, bool milestones) => Post(_ =>
    {
        (_shareWorld, _shareMilestones) = (world, milestones);
        SharingChanged();
        return Task.CompletedTask;
    });

    private void SharingChanged()
    {
        _progress.Drop(info => !Shares(info));
        _progressProblem = _progress.ToWrite().Count == 0 && _progressProblem != OtherSave ? null : _progressProblem;
        Refresh();
    }

    /// <summary>Só o save do host avança. Não vale onde todos precisam do mundo igual ao dele: o convidado ficaria diante de uma porta que aqui está fechada.</summary>
    private bool HelpsHost => _options.Advance == CoopAdvance.HelpHost && !_game.About.Support.HostBase;

    private bool Shares(CoopProgressInfo? info) => info is not null && !_topicsOff.Contains(TopicOf(info)) && info.Topic switch
    {
        // Karma e reputação são de cada um; juntar é uma regra da sala, igual para todos.
        CoopProgressTopics.Karma => _options.ShareKarma && !HelpsHost,
        CoopProgressTopics.Reputation => _options.ShareReputation && !HelpsHost,
        _ => info.Kind switch
        {
            CoopProgressKinds.World or CoopProgressKinds.Loot => _shareWorld,
            CoopProgressKinds.Milestone => _shareMilestones,
            _ => false,
        },
    };

    private async Task ProgressCycleAsync(CancellationToken ct)
    {
        _progress.HelpsHost = !IsHost && HelpsHost;
        // Depois da primeira leitura, só relê se há algo de fora que um save anterior possa ter perdido.
        var read = !_progress.Ready || _progress.HasChecks(Now) || (_unknown.Count > 0 && Due("progresso, o que falta conhecer", 5)) || (_progress.Entries.Any(e => e.Result != ProgressResult.Sent) && Due("progresso, reler", 15))
            || (IsHost && _game.About.Support.HostBase && _room.Peers.Count > 1 && Due("mundo do host", 5))
            || (IsHost && _game.About.Support.HostBase && Due("capítulos", 15)); // a que capítulos já dá para voltar
        if (read && !await TryAsync("progresso", () => LearnAsync(ct)).ConfigureAwait(false))
        {
            return;
        }

        await TryAsync("progresso", () => WriteProgressAsync(ct)).ConfigureAwait(false);
        await TryAsync("progresso", () => ValuesCycleAsync(ct)).ConfigureAwait(false);
        await TryAsync("cenas", () => TogetherCycleAsync(ct)).ConfigureAwait(false);
        SaveCampaign();
    }

    private async Task LearnAsync(CancellationToken ct)
    {
        if (!await SameSaveAsync(ct).ConfigureAwait(false))
        {
            return;
        }

        var catalog = CoopProgressCatalog.Read(await DoAsync(new CoopRequest { ProgressWatch = new CoopProgressWatch { Enabled = true } }, ct).ConfigureAwait(false));
        var apart = _progress.Entries.Count(e => e.Result == ProgressResult.Quarantined);
        _progress.Learn(catalog.Marks, Shares, catalog.Open, Now);
        if (_progress.Entries.Count(e => e.Result == ProgressResult.Quarantined) > apart)
        {
            await SayAsync("O jogo não guardou uma parte do progresso dos amigos. Ela não será tentada de novo até o fim da sala.", ct).ConfigureAwait(false);
        }

        await GatherAsync(ct).ConfigureAwait(false);
        await GreetAsync(ct).ConfigureAwait(false);
        if (!_returns.SequenceEqual(catalog.Returns))
        {
            _returns = catalog.Returns;
            Refresh();
        }

        _saveSource = catalog.Saves.Length > 0 ? new CoopSaveSource(catalog.Saves, catalog.SavePattern.Length > 0 ? catalog.SavePattern : "*") : null;
        await TellMoreWorldAsync(ct).ConfigureAwait(false);
        if (_progress.Ready && _newcomers.Count > 0)
        {
            var peers = _newcomers.Where(Players.Contains).ToList();
            _newcomers.Clear();
            foreach (var peer in peers)
            {
                await SendWorldAsync(peer, ct).ConfigureAwait(false);
            }
        }

        // O lugar destas acaba de aparecer na lista do jogo daqui.
        foreach (var (key, (from, mark)) in _unknown.Where(u => _progress.InfoOf(u.Key) is not null).ToList())
        {
            _unknown.Remove(key);
            await ProgressAsync(new ProgressNote([mark]) { From = from }, ct).ConfigureAwait(false);
        }

        if (_progress.Ready && _held.Count > 0)
        {
            var held = _held.ToList();
            _held.Clear();
            foreach (var note in held)
            {
                await ProgressAsync(note, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>A sala vale para o save em que se entrou. Com outro personagem carregado, nada sai nem entra.</summary>
    private async Task<bool> SameSaveAsync(CancellationToken ct)
    {
        var save = (await _game.WorldAsync(ct).ConfigureAwait(false)).SaveId;
        if (save.Length == 0)
        {
            return true; // o jogo não informa
        }

        _progressSave ??= save;
        if (save == _progressSave)
        {
            _progressProblem = _progressProblem == OtherSave ? null : _progressProblem;
            return true;
        }

        _progressProblem = OtherSave;
        return false;
    }

    private const string OtherSave = "Outro save foi carregado: o progresso só é dividido no save em que você entrou na sala.";

    /// <summary>O jogo daqui: o jogador abriu, acendeu ou derrotou algo.</summary>
    private async Task ProgressHappenedAsync(GameEvent e, CancellationToken ct)
    {
        var key = Text(e.Data, "key");
        _progress.Meet(key, Text(e.Data, "kind"), Text(e.Data, "name"), Text(e.Data, "act"), Text(e.Data, "detail"));
        if (_progress.InfoOf(key) is not { } info || !await SameSaveAsync(ct).ConfigureAwait(false))
        {
            return;
        }

        if (info.Shape == CoopProgressShapes.Value)
        {
            await ValueHappenedAsync(info, Whole(e.Data, "delta"), ct).ConfigureAwait(false);
            return;
        }

        if (info.Shape == CoopProgressShapes.Group)
        {
            if (IsHost && e.Data.TryGetValue("members", out var members)
                && _progress.Gathered(key, CoopMember.Read(members), NameOf(Self), Shares(info), Now) is { } group)
            {
                await SendProgressAsync(0, [group], ct).ConfigureAwait(false);
                Refresh();
            }

            return;
        }

        var (round, choice, was) = (Number(e.Data, "round") is >= 0 and <= uint.MaxValue and var r ? (uint)r : 0, Text(e.Data, "choice"), ResultOf(key));
        var state = Number(e.Data, "state") is >= 1 and <= uint.MaxValue and var n ? (uint)n : 1;
        if (_progress.Happened(key, state, NameOf(Self), Shares(info), Now, round, choice) is { } mark)
        {
            await SendProgressAsync(IsHost ? 0 : CoopKeys.Host, [mark], ct).ConfigureAwait(false);
            Refresh();
        }
        else if (ResultOf(key) == ProgressResult.Different && was != ProgressResult.Different)
        {
            await TellDifferentAsync(key, ct).ConfigureAwait(false);
            Refresh();
        }
    }

    /// <summary>De outro jogador. No host, a novidade segue para os demais.</summary>
    private async Task ProgressAsync(ProgressNote note, CancellationToken ct)
    {
        if (!_game.About.Support.Progress || note.Marks is not { Count: > 0 and <= MarksPerNote })
        {
            return;
        }

        if (!_progress.Ready)
        {
            if (_held.Count < MaxHeld)
            {
                _held.Add(note);
            }

            return;
        }

        var marks = note.Marks.OfType<ProgressMark>().Select(m => m with { Who = IsHost ? NameOf(note.From) : Clean(m.Who) }).ToList();
        marks.ForEach(m => _progress.Meet(m.Key, m.Kind, m.Name, m.Act, m.Detail));
        KeepUnknown(note.From, marks);
        var news = marks.Where(m => _progress.Arrived(m, Shares(_progress.InfoOf(m.Key)), Now)).ToList();
        if (IsHost)
        {
            // Outro escolheu antes: quem mandou esta fica sabendo qual vale.
            var lost = marks.Where(m => m.Choice is { Length: > 0 }).Except(news).Select(m => (Mark: m, Winner: _progress.Winner(m.Key, NameOf(Self))))
                .Where(x => x.Winner is not null && x.Winner.Choice != x.Mark.Choice).Select(x => x.Winner!).ToList();
            if (lost.Count > 0)
            {
                await SendProgressAsync(note.From, lost, ct).ConfigureAwait(false);
            }
        }

        foreach (var m in news.Where(m => ResultOf(m.Key) == ProgressResult.Different))
        {
            await TellDifferentAsync(m.Key, ct).ConfigureAwait(false);
        }

        if (news.Count == 0)
        {
            return;
        }

        if (IsHost)
        {
            foreach (var peer in Players.Where(p => p != Self && p != note.From).ToList())
            {
                await SendProgressAsync(peer, news, ct).ConfigureAwait(false);
            }
        }

        await WriteProgressAsync(ct).ConfigureAwait(false);
        Refresh();
    }

    // Um jogo pelas formas novas pode mostrar uma área só depois de carregá-la: o que veio dela espera, em vez de se perder.
    private void KeepUnknown(uint from, List<ProgressMark> marks)
    {
        if (!_progress.Known.Any(i => i.Shaped))
        {
            return;
        }

        foreach (var m in marks.Where(m => m.Key is { Length: > 0 and <= 128 } && _progress.InfoOf(m.Key) is null))
        {
            var old = _unknown.TryGetValue(m.Key, out var u) ? u.Mark : null;
            if (old is null ? _unknown.Count < MaxUnknown : (m.Round, m.State).CompareTo((old.Round, old.State)) > 0)
            {
                _unknown[m.Key] = (from, m);
            }
        }
    }

    private async Task WriteProgressAsync(CancellationToken ct)
    {
        // Uma etapa por vez, e o que depende dela logo em seguida.
        for (var turn = 0; turn < MaxTurns && await WriteOnceAsync(ct).ConfigureAwait(false); turn++)
        {
        }
    }

    // Verdadeiro = algo foi gravado, e pode haver mais que só agora dá para gravar.
    private async Task<bool> WriteOnceAsync(CancellationToken ct)
    {
        var todo = _progress.ToWrite();
        if (todo.Count == 0 || !_begun || !await SameSaveAsync(ct).ConfigureAwait(false) || !await CopySaveAsync(ct).ConfigureAwait(false))
        {
            return false;
        }

        await WarnAsync(todo, ct).ConfigureAwait(false);
        var moved = false;
        var done = new List<ProgressBook.Entry>();
        var later = new List<ProgressBook.Entry>();
        foreach (var part in todo.Chunk(MarksPerNote))
        {
            var apply = new CoopProgressApply();
            apply.Marks.AddRange(part.Select(ToGame));
            var result = CoopProgressResult.Read(await DoAsync(new CoopRequest { ProgressApply = apply }, ct).ConfigureAwait(false));
            foreach (var entry in part)
            {
                var applied = result.Applied.Contains(entry.Info.Key);
                var ended = (applied || result.Refused.Contains(entry.Info.Key)) && _progress.Written(entry.Info.Key, applied, Now);
                moved |= applied && entry.Info.Shaped;
                if (applied && ended && entry.Info.Shape != CoopProgressShapes.Group)
                {
                    // Sem nome: acontece tanto (uma caixa quebrada) que não se avisa.
                    if (entry.Info.Name.Length > 0)
                    {
                        (result.Later.Contains(entry.Info.Key) || IsLater(entry.Info) ? later : done).Add(entry);
                    }
                }
            }
        }

        // Só diz que mudou o que mudou mesmo: a pessoa olharia, e estaria tudo igual.
        foreach (var entry in later)
        {
            await TellAsync(entry, later: true, ct).ConfigureAwait(false);
        }

        if (done.Count > 3)
        {
            var text = $"{done.Count} coisas feitas pelos amigos agora valem no seu mundo também.";
            await (done.Any(e => DeedWords.Matters(e.Info)) ? SayAsync(text, ct) : InformAsync(text, ct)).ConfigureAwait(false);
        }
        else
        {
            foreach (var entry in done)
            {
                await TellAsync(entry, later: false, ct).ConfigureAwait(false);
            }
        }

        Refresh();
        return moved;
    }

    /// <summary>Antes da primeira gravação da sala, uma cópia do save. Sem ela, nada é gravado.</summary>
    private async Task<bool> CopySaveAsync(CancellationToken ct)
    {
        if (_saveCopy is not null)
        {
            return true;
        }

        if (!Due("cópia do save", 30))
        {
            return false;
        }

        try
        {
            _saveCopy = await (_saves ?? throw new IOException("ninguém cuida das cópias aqui.")).CopyAsync(_saveSource, ct).ConfigureAwait(false);
            _progressProblem = null;
            Line("", "Cópia do seu save guardada antes de receber o progresso dos amigos.");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var first = _progressProblem is null;
            _progressProblem = $"O progresso dos amigos espera: não foi possível copiar o seu save. {ex.Message}";
            if (first)
            {
                await SayAsync(_progressProblem, ct).ConfigureAwait(false);
            }

            Refresh();
            return false;
        }
    }

    private async Task SendProgressAsync(uint peer, IReadOnlyList<ProgressMark> marks, CancellationToken ct)
    {
        if (peer == 0 && _room.Peers.Count < 2)
        {
            return;
        }

        foreach (var part in marks.Chunk(MarksPerNote))
        {
            await SendAsync(peer, new ProgressNote(part) { From = Self }, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Host: o que esta pessoa perdeu desde a primeira vez que entrou nesta sala. O que veio antes dela só vai nos jogos em que a
    /// base é o mundo do host.</summary>
    private async Task SyncProgressAsync(uint peer, CancellationToken ct)
    {
        if (!_tokens.ContainsKey(peer))
        {
            return;
        }

        await ToPeerAsync(peer, new CampaignNote(_campaign), ct).ConfigureAwait(false); // antes de tudo: o registro dele vem primeiro
        _greet.Add(peer);
        await GreetAsync(ct).ConfigureAwait(false);
        var first = _since.TryAdd(Campaign.Mask(TokenOf(peer)), _progress.Order);
        if (_game.About.Support.HostBase)
        {
            if (!_progress.Ready)
            {
                _newcomers.Add(peer);
                return;
            }

            await SendWorldAsync(peer, ct).ConfigureAwait(false);
        }

        if (!first)
        {
            await SendProgressAsync(peer, _progress.Since(_since[Campaign.Mask(TokenOf(peer))]), ct).ConfigureAwait(false);
        }
    }

    /// <summary>Host: há jogo que só conhece as portas de uma área depois de carregá-la. As que ele já tinha aberto antes da sala aparecem agora,
    /// e quem entrou antes também as recebe.</summary>
    private async Task TellMoreWorldAsync(CancellationToken ct)
    {
        if (!IsHost || !_game.About.Support.HostBase || !_progress.Ready)
        {
            return;
        }

        var first = _worldSeen.Count == 0;
        var done = _progress.Since(0).Select(m => m.Key).ToHashSet(StringComparer.Ordinal); // o que foi feito na sala já foi contado
        var more = _progress.World(NameOf(Self)).Where(m => _worldSeen.Add((m.Key, m.State)) && Shares(_progress.InfoOf(m.Key)) && !done.Contains(m.Key)).ToList();
        if (!first && more.Count > 0)
        {
            await SendProgressAsync(0, more, ct).ConfigureAwait(false);
        }
    }

    // Só o que a pessoa que hospeda escolheu dividir. O que foi feito com a sala aberta vai à parte, como novidade.
    private Task SendWorldAsync(uint peer, CancellationToken ct)
    {
        var since = _progress.Since(_since[Campaign.Mask(TokenOf(peer))]).Select(m => m.Key).ToHashSet(StringComparer.Ordinal);
        return SendProgressAsync(peer, [.. _progress.World(NameOf(Self)).Where(m => Shares(_progress.InfoOf(m.Key)) && !since.Contains(m.Key))], ct);
    }

    private CoopProgressView? ProgressView() => !_game.About.Support.Progress
        ? null
        : new CoopProgressView(
            _shareWorld, _shareMilestones,
            [.. _progress.Entries.Where(e => e.Info.Name.Length > 0 && e.Info.Shape != CoopProgressShapes.Group).Take(200).Select(e => new CoopProgressItem(e.Info.Key, ShownName(e.Info), e.Info.Kind, e.Who, e.Result == ProgressResult.Sent, e.State, e.Info.Max, e.Result, e.At))],
            _saveCopy, _progressProblem, _progress.Ready)
        {
            Returns = IsHost ? _returns : [],
            Topics = [.. _progress.Known.Where(i => i.Shaped).Select(TopicOf).Distinct().Order(StringComparer.Ordinal)],
            TopicsOff = [.. _topicsOff.Order(StringComparer.Ordinal)],
            Comparison = _comparison,
            Missing = _progress.Entries.Count(e => e.Result == ProgressResult.Missing),
            Values = [.. _progress.Known.Where(i => i.Shape == CoopProgressShapes.Value && Shares(i)).Select(i => new CoopValueView(i.Key, i.Name, TopicOf(i), i.Value, _values.Total(i.Key)))],
            Groups = GroupViews(),
            Together = TogetherViews(),
        };
}
