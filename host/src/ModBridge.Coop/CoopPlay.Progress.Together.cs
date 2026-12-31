using ModBridge.Coop.Rules;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Coop;

// "Todos prontos" (§26.8): o jogo de quem chega a uma cena a segura e avisa; o host espera os outros, e todos a soltam juntos. Quem não veio a
// tempo a recebe depois, como qualquer marca.
public sealed partial class CoopPlay
{
    private readonly Gathering _gathering = new();              // host
    private readonly HashSet<string> _holding = new(StringComparer.Ordinal);   // as cenas que o jogo daqui segura
    private readonly HashSet<string> _begin = new(StringComparer.Ordinal);     // o host já deixou começar, e o jogo daqui ainda não começou

    /// <summary>O jogo daqui segurou uma cena, ou deixou de segurar.</summary>
    private async Task HoldAsync(string key, bool on, CancellationToken ct)
    {
        if (key.Length is 0 or > 128 || !(on ? _holding.Add(key) : _holding.Remove(key)))
        {
            return;
        }

        if (!on)
        {
            _begin.Remove(key);
        }

        await ToHostAsync(new ReadyNote(key, on), ct).ConfigureAwait(false);
    }

    /// <summary>Host: alguém chegou, saiu de perto, ou não vai chegar.</summary>
    private async Task ReadyAsync(ReadyNote note, CancellationToken ct)
    {
        if (note.Key is not { Length: > 0 and <= 128 })
        {
            return;
        }

        _gathering.At(_progress.Round);
        if (note.Never)
        {
            _gathering.Excuse(note.Key, note.From);
        }
        else if (note.On && _gathering.HasBegun(note.Key))
        {
            await ToPeerAsync(note.From, new BeginNote(note.Key), ct).ConfigureAwait(false);
        }
        else if (_gathering.Told(note.Key, note.From, note.On, Now) is not null)
        {
            await ToAllAsync(new GatherNote(note.Key, NameOf(note.From)), ct).ConfigureAwait(false);
        }

        await BeginScenesAsync(ct).ConfigureAwait(false);
        Refresh();
    }

    /// <summary>De quem hospeda: uma cena espera por todos.</summary>
    private async Task GatherAsync(GatherNote note, CancellationToken ct)
    {
        if (note.Key is null || _holding.Contains(note.Key))
        {
            return;
        }

        var info = _progress.InfoOf(note.Key);
        // Quem já a viu não a vê de novo. Um conector que não segura cenas também não chegaria nunca.
        if (info is { Together: false } or { State: > 0 } || (info is null && !_progress.Known.Any(i => i.Together)))
        {
            await ToHostAsync(new ReadyNote(note.Key, false, Never: true), ct).ConfigureAwait(false);
            return;
        }

        await SayAsync($"{Clean(note.Who)} chegou a uma cena da história e espera por você: vá até lá. Em um minuto ela começa.", ct).ConfigureAwait(false);
    }

    private async Task BeginAsync(BeginNote note, CancellationToken ct)
    {
        if (note.Key is not null && _holding.Contains(note.Key) && _begin.Add(note.Key))
        {
            await ReleaseAsync(ct).ConfigureAwait(false);
        }
    }

    // Até o jogo dizer que começou: ele pode estar ocupado. O que ela muda na história chega depois, como novidade.
    private async Task ReleaseAsync(CancellationToken ct)
    {
        if (_begin.Count == 0)
        {
            return;
        }

        var apply = new CoopProgressApply();
        apply.Marks.AddRange(_begin.Select(key => new CoopProgressMark { Key = key, State = 1 }));
        var result = CoopProgressResult.Read(await DoAsync(new CoopRequest { ProgressApply = apply }, ct).ConfigureAwait(false));
        foreach (var key in result.Applied.Concat(result.Refused))
        {
            _begin.Remove(key);
            _holding.Remove(key);
        }

        // Ela já vale aqui: a novidade de um amigo que chegar antes da do jogo daqui não a grava outra vez.
        var began = result.Applied.Select(key => _progress.InfoOf(key) is { } info ? _progress.Happened(key, 1, NameOf(Self), Shares(info), Now, _progress.Round) : null).OfType<ProgressMark>().ToList();
        if (began.Count > 0)
        {
            await SendProgressAsync(IsHost ? 0 : CoopKeys.Host, began, ct).ConfigureAwait(false);
            Refresh();
        }
    }

    private async Task TogetherCycleAsync(CancellationToken ct)
    {
        await ReleaseAsync(ct).ConfigureAwait(false);
        if (_holding.Count > 0 && Due("cenas", 5))
        {
            foreach (var key in _holding.Except(_begin).ToList())
            {
                await ToHostAsync(new ReadyNote(key, true), ct).ConfigureAwait(false); // o aviso pode ter se perdido
            }
        }

        if (IsHost)
        {
            _gathering.At(_progress.Round);
            await BeginScenesAsync(ct).ConfigureAwait(false);
        }
    }

    private async Task BeginScenesAsync(CancellationToken ct)
    {
        foreach (var scene in _gathering.Begin(CanArrive, Now))
        {
            await ToAllAsync(new BeginNote(scene.Key), ct).ConfigureAwait(false);
        }
    }

    // Host: quem está caído não anda até lá, e quem morreu só volta quando a sala deixar. De volta, conta de novo.
    private IReadOnlyCollection<uint> CanArrive =>
        [.. Players.Where(p => _where.GetValueOrDefault(p) is not { Downed: true } && !_respawn.Fallen.Contains(p))];

    private IReadOnlyList<CoopTogetherView> TogetherViews() => !IsHost ? [] :
        [.. _gathering.Waiting.Select(s => new CoopTogetherView(s.Key, NameOf(s.By), [.. s.Missing(CanArrive).Select(NameOf)], s.Until))];
}
