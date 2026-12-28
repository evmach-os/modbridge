using ModBridge.Coop.Rules;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Coop;

// O progresso dividido (§26.8): cada um no próprio mundo e save; portas, atalhos e chefes feitos com a sala aberta valem para todos.
public sealed partial class CoopPlay
{
    private const int MarksPerNote = 256;
    private const int MaxHeld = 64;

    private readonly ProgressBook _progress = new();
    private readonly List<ProgressNote> _held = [];                    // chegou antes de o jogo dizer o que divide
    private readonly Dictionary<string, long> _since = new(StringComparer.Ordinal);   // host: em que ponto cada pessoa entrou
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
        foreach (var kind in new[] { CoopProgressKinds.World, CoopProgressKinds.Milestone }.Where(k => !Shares(k)))
        {
            _progress.Drop(kind);
        }

        _progressProblem = _progress.ToWrite().Count == 0 && _progressProblem != OtherSave ? null : _progressProblem;

        Refresh();
        return Task.CompletedTask;
    });

    private bool Shares(string? kind) => kind switch
    {
        CoopProgressKinds.World => _shareWorld,
        CoopProgressKinds.Milestone => _shareMilestones,
        _ => false,
    };

    private async Task ProgressCycleAsync(CancellationToken ct)
    {
        // Depois da primeira leitura, só relê se há algo de fora que um save anterior possa ter perdido.
        var read = !_progress.Ready || (_progress.Entries.Any(e => e.Result != ProgressResult.Sent) && Due("progresso, reler", 15));
        if (read && !await TryAsync("progresso", () => LearnAsync(ct)).ConfigureAwait(false))
        {
            return;
        }

        await TryAsync("progresso", () => WriteProgressAsync(ct)).ConfigureAwait(false);
    }

    private async Task LearnAsync(CancellationToken ct)
    {
        if (!await SameSaveAsync(ct).ConfigureAwait(false))
        {
            return;
        }

        var catalog = CoopProgressCatalog.Read(await DoAsync(new CoopRequest { ProgressWatch = new CoopProgressWatch { Enabled = true } }, ct).ConfigureAwait(false));
        _progress.Learn(catalog.Marks, Shares, catalog.Open);
        _saveSource = catalog.Saves.Length > 0 ? new CoopSaveSource(catalog.Saves, catalog.SavePattern.Length > 0 ? catalog.SavePattern : "*") : null;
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
        _progress.Meet(key, Text(e.Data, "kind"), Text(e.Data, "name"));
        if (_progress.KindOf(key) is not { } kind || !await SameSaveAsync(ct).ConfigureAwait(false))
        {
            return;
        }

        var state = Number(e.Data, "state") is >= 1 and <= uint.MaxValue and var n ? (uint)n : 1;
        if (_progress.Happened(key, state, NameOf(Self), Shares(kind), Now) is { } mark)
        {
            await SendProgressAsync(IsHost ? 0 : CoopKeys.Host, [mark], ct).ConfigureAwait(false);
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
        marks.ForEach(m => _progress.Meet(m.Key, m.Kind, m.Name));
        var news = marks.Where(m => _progress.Arrived(m, Shares(_progress.KindOf(m.Key)), Now)).ToList();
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

    private async Task WriteProgressAsync(CancellationToken ct)
    {
        var todo = _progress.ToWrite();
        if (todo.Count == 0 || !_begun || !await SameSaveAsync(ct).ConfigureAwait(false) || !await CopySaveAsync(ct).ConfigureAwait(false))
        {
            return;
        }

        var done = new List<ProgressBook.Entry>();
        foreach (var part in todo.Chunk(MarksPerNote))
        {
            var apply = new CoopProgressApply();
            apply.Marks.AddRange(part.Select(e => new CoopProgressMark { Key = e.Info.Key, State = e.State }));
            var result = CoopProgressResult.Read(await DoAsync(new CoopRequest { ProgressApply = apply }, ct).ConfigureAwait(false));
            foreach (var entry in part)
            {
                var applied = result.Applied.Contains(entry.Info.Key);
                if (applied || result.Refused.Contains(entry.Info.Key))
                {
                    _progress.Written(entry.Info.Key, applied);
                }

                if (applied)
                {
                    done.Add(entry);
                }
            }
        }

        if (done.Count > 3)
        {
            await SayAsync($"{done.Count} coisas feitas pelos amigos agora valem no seu mundo também.", ct).ConfigureAwait(false);
        }
        else
        {
            foreach (var entry in done)
            {
                await SayAsync($"{entry.Who}: {entry.Info.Name}. Agora vale no seu mundo também.", ct).ConfigureAwait(false);
            }
        }

        Refresh();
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

    /// <summary>Host: o que esta pessoa perdeu desde a primeira vez que entrou nesta sala. O que veio antes dela não vai.</summary>
    private Task SyncProgressAsync(uint peer, CancellationToken ct) =>
        !_tokens.ContainsKey(peer) || _since.TryAdd(TokenOf(peer), _progress.Order) ? Task.CompletedTask : SendProgressAsync(peer, _progress.Since(_since[TokenOf(peer)]), ct);

    private CoopProgressView? ProgressView() => !_game.About.Support.Progress
        ? null
        : new CoopProgressView(
            _shareWorld, _shareMilestones,
            [.. _progress.Entries.Take(200).Select(e => new CoopProgressItem(e.Info.Key, e.Info.Name, e.Info.Kind, e.Who, e.Result == ProgressResult.Sent, e.State, e.Info.Max, e.Result, e.At))],
            _saveCopy, _progressProblem, _progress.Ready);
}
