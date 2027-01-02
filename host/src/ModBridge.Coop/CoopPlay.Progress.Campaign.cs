using ModBridge.Coop.Rules;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Coop;

// O que o progresso ganhou com as seis formas (§26.8): a campanha guardada em disco, a comparação ao entrar, os valores somados e os grupos.
public sealed partial class CoopPlay
{
    private const int MaxTurns = 64;
    private const int MaxStand = 16_384;

    private readonly CampaignFile _campaigns;
    private readonly ValueBook _values;
    private readonly HashSet<string> _topicsOff;
    private readonly HashSet<uint> _greet = [];                 // host: ainda não receberam o mundo, os totais e os grupos daqui
    private readonly List<ProgressMark> _stand = [];            // convidado: o mundo do host, chegando em partes
    private string _campaign = "";
    private bool _standWhole;
    private CampaignComparison? _comparison;
    private (long, long, int, string) _keptAt;

    /// <summary>Muda os assuntos que você não divide (<see cref="CoopProgressTopics"/>). Vale daqui para a frente.</summary>
    public void SetTopicsOff(IEnumerable<string> topics)
    {
        var all = topics.ToList();
        Post(_ =>
        {
            _topicsOff.Clear();
            _topicsOff.UnionWith(all);
            SharingChanged();
            return Task.CompletedTask;
        });
    }

    /// <summary>Grava de novo o que a sala já tinha feito e o save carregado, de antes, não tem.</summary>
    public void RecoverProgress() => Post(_ =>
    {
        _progress.Recover();
        Refresh();
        return Task.CompletedTask;
    });

    private static string TopicOf(CoopProgressInfo info) => info.Topic.Length > 0 ? info.Topic
        : info.Kind == CoopProgressKinds.World ? CoopProgressTopics.World
        : info.Kind == CoopProgressKinds.Loot ? CoopProgressTopics.Items : CoopProgressTopics.Main;

    // ------------------------------------------------------------ o registro

    // O host sabe de que campanha é o save dele. O convidado só depois que o host diz.
    private void OpenCampaign()
    {
        if (IsHost)
        {
            var old = _campaigns.Hosted;
            _campaign = old?.Id ?? ValueBook.NewId();
            Recall(old);
        }
    }

    private void Recall(Campaign? old)
    {
        if (old is null)
        {
            return;
        }

        _progress.Recall(old.Marks, old.Order);
        _values.Recall(old.Source, old.Flights, old.Values);
        foreach (var (who, order) in old.Since)
        {
            _since[who] = order;
        }
    }

    private void SaveCampaign()
    {
        var now = (_progress.Changes, _values.Changes, _since.Count, _campaign);
        if (_campaign.Length == 0 || now == _keptAt)
        {
            return;
        }

        try
        {
            var (source, flights, values) = _values.Keep();
            _campaigns.Save(new Campaign(_campaign, Now, _progress.Order, _progress.Keep(), new Dictionary<string, long>(_since), source, flights, values), IsHost);
            _keptAt = now;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (Due("registro da campanha", 60))
            {
                Log?.Invoke($"registro da campanha: {ex.Message}");
            }
        }
    }

    // ------------------------------------------------------------ ao entrar

    private async Task CampaignAsync(CoopNote note, CancellationToken ct)
    {
        if (!_game.About.Support.Progress)
        {
            return;
        }

        switch (note)
        {
            case CampaignNote { Id: { Length: 32 } id } when id.All(char.IsAsciiHexDigit):
                if (_campaign != id)
                {
                    _campaign = id;
                    Recall(_campaigns.Find(id));
                }

                (_standWhole, _comparison) = (false, null);
                _stand.Clear();
                await SendProgressAsync(CoopKeys.Host, _progress.Mine(), ct).ConfigureAwait(false); // o que ficou por mandar
                await SendValuesAsync(ct).ConfigureAwait(false);
                break;
            case StandNote { Marks: { Count: <= MarksPerNote } marks } n when _stand.Count + marks.Count <= MaxStand:
                _stand.AddRange(marks.OfType<ProgressMark>());
                _standWhole = n.Last;
                Compare();
                break;
            case TotalNote n when _values.Told(n):
                await WriteValuesAsync(ct).ConfigureAwait(false);
                break;
            case ValueNote n when _progress.InfoOf(n.Key) is { Shape: CoopProgressShapes.Value } info && Shares(info):
                _values.Arrived(n);
                await TellTotalAsync(n.Key, ct).ConfigureAwait(false); // também a repetida: ele ainda espera a confirmação
                await WriteValuesAsync(ct).ConfigureAwait(false);
                break;
        }

        Refresh();
    }

    private void Compare()
    {
        if (_standWhole && _progress.Ready)
        {
            _comparison = _progress.CompareWith(_stand);
            _standWhole = false;
            _stand.Clear();
        }
    }

    /// <summary>Host, com o jogo já lido: a quem entrou, o mundo daqui para comparar, os totais e os grupos. Convidado: compara.</summary>
    private async Task GreetAsync(CancellationToken ct)
    {
        Compare();
        if (!IsHost || !_progress.Ready)
        {
            return;
        }

        foreach (var peer in _greet.Where(Players.Contains).ToList())
        {
            _greet.Remove(peer);
            var parts = _progress.World(NameOf(Self)).Where(m => Shares(_progress.InfoOf(m.Key)))
                .Select(m => new ProgressMark(m.Key, m.State) { Round = m.Round, Choice = m.Choice }).Chunk(MarksPerNote).ToList();
            for (var i = 0; i < Math.Max(1, parts.Count); i++)
            {
                await ToPeerAsync(peer, new StandNote(parts.Count > 0 ? parts[i] : [], i >= parts.Count - 1), ct).ConfigureAwait(false);
            }

            foreach (var total in Shared(CoopProgressShapes.Value).Select(i => _values.Tell(i.Key)).OfType<TotalNote>().ToList())
            {
                await ToPeerAsync(peer, total, ct).ConfigureAwait(false);
            }

            await SendProgressAsync(peer, _progress.Groups(), ct).ConfigureAwait(false);
        }
    }

    private IEnumerable<CoopProgressInfo> Shared(string shape) => _progress.Known.Where(i => i.Shape == shape && Shares(i));

    // ------------------------------------------------------------ valores e grupos

    private async Task GatherAsync(CancellationToken ct)
    {
        if (!IsHost)
        {
            return;
        }

        var news = Shared(CoopProgressShapes.Group).ToList().Select(i => _progress.Gathered(i.Key, i.Members, NameOf(Self), true, Now)).OfType<ProgressMark>().ToList();
        if (news.Count > 0)
        {
            await SendProgressAsync(0, news, ct).ConfigureAwait(false);
        }
    }

    // Um inteiro grande não cabe num double sem perder.
    private static long Whole(IDictionary<string, Value> data, string name) =>
        !data.TryGetValue(name, out var v) ? 0 : v.KindCase == Value.KindOneofCase.IntValue ? v.IntValue : v.AsDouble() is > -1e15 and < 1e15 and var n ? (long)n : 0;

    private async Task ValueHappenedAsync(CoopProgressInfo info, long delta, CancellationToken ct)
    {
        if (!Shares(info))
        {
            return;
        }

        if (_values.Happened(info.Key, delta) is { } note)
        {
            await ToHostAsync(note, ct).ConfigureAwait(false);
        }
        else if (IsHost)
        {
            await TellTotalAsync(info.Key, ct).ConfigureAwait(false);
        }

        Refresh();
    }

    private Task TellTotalAsync(string key, CancellationToken ct) =>
        _room.Peers.Count > 1 && _values.Tell(key) is { } total ? SendAsync(0, total with { From = Self }, ct) : Task.CompletedTask;

    private async Task SendValuesAsync(CancellationToken ct)
    {
        foreach (var note in _values.Unconfirmed().Take(MarksPerNote))
        {
            await ToHostAsync(note, ct).ConfigureAwait(false);
        }
    }

    private async Task ValuesCycleAsync(CancellationToken ct)
    {
        foreach (var info in _progress.Known.Where(i => i.Shape == CoopProgressShapes.Value))
        {
            if (!Shares(info))
            {
                _values.Leave(info.Key);
            }
            else if (IsHost)
            {
                _values.Join(info.Key);
            }
            else if (HelpsHost)
            {
                _values.Skip(info.Key);
            }
        }

        if (!IsHost && Due("valores por confirmar", 3))
        {
            await SendValuesAsync(ct).ConfigureAwait(false);
        }

        if (IsHost && Due("totais da sala", 30))
        {
            foreach (var info in Shared(CoopProgressShapes.Value).ToList())
            {
                await TellTotalAsync(info.Key, ct).ConfigureAwait(false);
            }
        }

        await WriteValuesAsync(ct).ConfigureAwait(false);
    }

    private async Task WriteValuesAsync(CancellationToken ct)
    {
        if (!_begun || !_progress.Ready || (!IsHost && HelpsHost))
        {
            return;
        }

        if (Shared(CoopProgressShapes.Value).Any(i => _values.IsBehind(i.Key)))
        {
            await LearnAsync(ct).ConfigureAwait(false); // quanto é agora, para saber depois se a gravação valeu
        }

        var todo = Shared(CoopProgressShapes.Value).Where(i => i.Apply != CoopProgressApplies.Never)
            .Select(i => (Info: i, Flight: _values.Due(i.Key, i.Value, i.Low, i.High))).Where(x => x.Flight is not null).ToList();
        if (todo.Count == 0 || !await SameSaveAsync(ct).ConfigureAwait(false) || !await CopySaveAsync(ct).ConfigureAwait(false))
        {
            return;
        }

        SaveCampaign(); // o pedido fica no disco antes de ir: se tudo fechar no meio, dá para saber se valeu
        foreach (var part in todo.Chunk(MarksPerNote))
        {
            var apply = new CoopProgressApply();
            apply.Marks.AddRange(part.Select(x => new CoopProgressMark { Key = x.Info.Key, State = 1, Delta = x.Flight!.Delta, Once = x.Flight.Once }));
            var result = CoopProgressResult.Read(await DoAsync(new CoopRequest { ProgressApply = apply }, ct).ConfigureAwait(false));
            foreach (var (info, _) in part.Where(x => result.Applied.Contains(x.Info.Key)))
            {
                _values.Landed(info.Key);
            }
        }

        Refresh();
    }

    /// <summary>Os grupos do jogo, e o aliado que a sala já segue (CoopPlay.Ally): o estado dele é o de agora, e não o da última leitura.</summary>
    private IReadOnlyList<CoopGroupView> GroupViews()
    {
        var host = NameOf(CoopKeys.Host);
        var allies = _allyStates.Values.Select(a => (Info: IsHost ? _enemies.Values.FirstOrDefault(e => e.Key == a.Key)?.Info : _enemyInfo.GetValueOrDefault(a.Key), State: StateOf(a)))
            .Where(a => a.Info is { Name.Length: > 0 }).Select(a => new CoopMember(a.Info!.Base, a.Info.Name, a.State, host)).ToList();
        CoopMember Live(CoopMember m) => allies.FirstOrDefault(a => a.Id == m.Id || a.Name == m.Name) is { } live ? m with { State = live.State } : m;
        var groups = _progress.Entries.Where(e => e.Info.Shape == CoopProgressShapes.Group).OrderBy(e => e.Info.Key, StringComparer.Ordinal)
            .Select(e => new CoopGroupView(e.Info.Key, e.Info.Name, [.. e.Members.Select(Live)])).ToList();
        var alone = allies.Where(a => !groups.SelectMany(g => g.Members).Any(m => m.Id == a.Id || m.Name == a.Name)).ToList();
        return alone.Count == 0 ? groups : [.. groups, new CoopGroupView(AllyIs, "", alone)];
    }

    // ------------------------------------------------------------ com palavras

    private ProgressResult? ResultOf(string key) => _progress.Entries.FirstOrDefault(e => e.Info.Key == key)?.Result;

    private static CoopProgressMark ToGame(ProgressBook.Entry e)
    {
        var mark = new CoopProgressMark { Key = e.Info.Key, State = e.Step, Old = e.Old, Round = e.Round, Choice = e.Choice };
        mark.Members.AddRange(e.Members.Select(m => new CoopProgressMember { Id = m.Id, Name = m.Name, State = m.State, Owner = m.Owner }));
        return mark;
    }

    private static bool IsLater(CoopProgressInfo info) => info.Apply is CoopProgressApplies.There or CoopProgressApplies.Reload;

    private string ShownName(CoopProgressInfo info) => _progress.IsSpoiler(info) ? "Uma parte da história que você ainda não viu" : info.Name;

    private static string PathName(ProgressBook.Entry e) => e.Info.Paths.FirstOrDefault(p => p.Id == e.Choice)?.Name ?? e.Choice;

    private Task TellAsync(ProgressBook.Entry entry, bool later, CancellationToken ct)
    {
        var text = Words(entry, later);
        return DeedWords.Matters(entry.Info) ? SayAsync(text, ct) : InformAsync(text, ct);
    }

    private string Words(ProgressBook.Entry entry, bool later)
    {
        var info = entry.Info;
        var when = info.Apply == CoopProgressApplies.Reload ? "Vale no seu save depois do próximo carregamento."
            : later ? "No seu mundo, acontece quando você chegar lá." : "Vale no seu save também.";
        if (_progress.IsSpoiler(info))
        {
            return $"{entry.Who} avançou numa parte da história que você ainda não viu. {when}";
        }

        return info.Shape switch
        {
            CoopProgressShapes.Choice => $"{info.Name}: {entry.Who} escolheu {PathName(entry)}. {when}",
            CoopProgressShapes.Stage when info.Act.Length == 0 => $"{entry.Who} avançou em {info.Name}. {when}",
            _ => DeedWords.Tell(entry.Who, info, later),
        };
    }

    // Uma escolha que fecha outro caminho é dita antes de ser gravada.
    private async Task WarnAsync(IReadOnlyList<ProgressBook.Entry> todo, CancellationToken ct)
    {
        foreach (var e in todo.Where(e => e is { Warned: false, Info: { Shape: CoopProgressShapes.Choice, Closes.Count: > 0 } }))
        {
            e.Warned = true;
            var closed = e.Info.Closes.Select(_progress.NameOf).Where(n => n.Length > 0).ToList();
            if (!_progress.IsSpoiler(e.Info) && closed.Count > 0)
            {
                await SayAsync($"{e.Who} escolheu {PathName(e)}. Isto fecha: {string.Join(", ", closed)}.", ct).ConfigureAwait(false);
            }
        }
    }

    private Task TellDifferentAsync(string key, CancellationToken ct)
    {
        var entry = _progress.Entries.First(e => e.Info.Key == key);
        return _progress.IsSpoiler(entry.Info) ? Task.CompletedTask
            : SayAsync($"{entry.Info.Name}: na sala vale a escolha de {entry.Who}, {PathName(entry)}. No seu save fica a sua, e o que depende dela só avança no mundo do host.", ct);
    }
}
