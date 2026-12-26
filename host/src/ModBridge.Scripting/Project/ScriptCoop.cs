using System.Text.Json;
using System.Text.Json.Nodes;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Scripting;

/// <summary>Um amigo na sala.</summary>
/// <param name="Id">Número na sala (1 = quem abriu).</param>
/// <param name="Name">Nome.</param>
/// <param name="Self">É este computador?</param>
/// <param name="Ready">Já entrou e está conectado?</param>
public sealed record ScriptCoopPlayer(uint Id, string Name, bool Self, bool Ready);

/// <summary>
/// Mensagens deste mod entre amigos que já estão na mesma sala de co-op (<c>ctx.Coop</c>). O outro lado recebe o evento
/// <c>coop.message</c>, só no mesmo projeto. Quem abre a sala, aceita pessoas e vê endereços é o Studio, nunca o mod.
/// </summary>
public sealed class ScriptCoop : IAsyncDisposable
{
    /// <summary>Tamanho máximo de uma mensagem, em bytes de JSON.</summary>
    public const int MaxBytes = 16 * 1024;

    /// <summary>Mensagens por segundo, em média (com folga para uma rajada de <see cref="Burst"/>).</summary>
    public const int PerSecond = 20;

    /// <summary>Rajada máxima.</summary>
    public const int Burst = 40;

    private const uint HostPeer = 1;
    private const int MaxName = 64;

    private readonly CoopApi? _coop;
    private readonly string _topic;
    private readonly IScriptLog? _log;
    private readonly Action<GameEvent>? _raise;
    private readonly Func<string>? _session;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _lock = new();
    private readonly Dictionary<uint, Bucket> _received = [];
    private readonly Bucket _sent = new();
    private CoopRoom _room = new();
    private Task? _watch;
    private long _dropped;

    internal ScriptCoop(CoopApi? coop, string project, IScriptLog? log, Action<GameEvent>? raise, Func<string>? session)
    {
        (_coop, _log, _raise, _session) = (coop, log, raise, session);
        _topic = "mod:" + project.Trim().ToLowerInvariant();
    }

    internal static ScriptCoop Empty { get; } = new(null, "", null, null, null);

    /// <summary>Está numa sala?</summary>
    public bool IsConnected => Room.Role != CoopRole.None;

    /// <summary>É quem abriu a sala?</summary>
    public bool IsHost => Room.Role == CoopRole.Host;

    /// <summary>Quem está na sala (vazia fora dela).</summary>
    public IReadOnlyList<ScriptCoopPlayer> Players => IsConnected ? [.. Room.Peers.Select(p => new ScriptCoopPlayer(p.Id, p.Name, p.Self, p.Ready))] : [];

    /// <summary>
    /// Manda uma mensagem para os amigos na sala (<paramref name="peer"/> 0 = todos). O conteúdo é dado (textos, números,
    /// listas, objetos), nunca código.
    /// </summary>
    /// <exception cref="InvalidOperationException">Fora de uma sala, amigo desconhecido ou mensagens demais.</exception>
    /// <exception cref="ArgumentException">Assunto vazio ou mensagem grande demais.</exception>
    public async Task SendAsync(string name, object? value = null, uint peer = 0, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.Length > MaxName)
        {
            throw new ArgumentException($"o assunto da mensagem tem no máximo {MaxName} letras", nameof(name));
        }

        if (_coop is null)
        {
            throw new InvalidOperationException("as mensagens de co-op só existem dentro de um projeto");
        }

        // A sala pode ter aberto agora: pergunta em vez de confiar só nas novidades.
        await RefreshAsync(ct).ConfigureAwait(false);
        Watch();
        var room = Room;
        if (room.Role == CoopRole.None)
        {
            throw new InvalidOperationException("você não está numa sala de co-op");
        }

        if (peer == room.SelfPeer || (peer != 0 && !room.Peers.Any(p => p.Id == peer && p.Ready)))
        {
            throw new InvalidOperationException($"o amigo {peer} não está na sala");
        }

        var data = JsonSerializer.SerializeToUtf8Bytes(new Envelope(name, ToNode(value), peer, 0));
        if (data.Length > MaxBytes)
        {
            throw new ArgumentException($"a mensagem tem {data.Length} bytes; o máximo é {MaxBytes}", nameof(value));
        }

        lock (_lock)
        {
            if (!_sent.Take())
            {
                throw new InvalidOperationException($"mensagens demais: o limite é {PerSecond} por segundo");
            }
        }

        if (room.Role == CoopRole.Guest)
        {
            // Convidado só fala com quem abriu a sala, que repassa.
            await _coop.SendAsync(HostPeer, _topic, data, ct).ConfigureAwait(false);
        }
        else
        {
            await _coop.SendAsync(peer, _topic, data, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Começa a receber (a primeira vez que o projeto usa o co-op).</summary>
    internal void Watch()
    {
        if (_coop is null)
        {
            return;
        }

        lock (_lock)
        {
            if (!_stop.IsCancellationRequested)
            {
                _watch ??= Task.Run(WatchAsync);
            }
        }
    }

    private CoopRoom Room => Volatile.Read(ref _room);

    private async Task RefreshAsync(CancellationToken ct) => Volatile.Write(ref _room, await _coop!.GetRoomAsync(ct).ConfigureAwait(false));

    private async Task WatchAsync()
    {
        var ct = _stop.Token;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await foreach (var update in _coop!.WatchAsync(ct).ConfigureAwait(false))
                {
                    switch (update.UpdateCase)
                    {
                        case CoopUpdate.UpdateOneofCase.Room:
                            Volatile.Write(ref _room, update.Room);
                            break;
                        case CoopUpdate.UpdateOneofCase.Closed:
                            Volatile.Write(ref _room, new CoopRoom());
                            break;
                        case CoopUpdate.UpdateOneofCase.Message when update.Message.Topic == _topic:
                            await ReceiveAsync(update.Message, ct).ConfigureAwait(false);
                            break;
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _log?.Debug($"co-op: {ex.Message}");
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    // O que chega vem de outro computador: tamanho, ritmo e formato são conferidos, e quem mandou é quem a rede diz.
    private async Task ReceiveAsync(CoopMessage message, CancellationToken ct)
    {
        var room = Room;
        bool allowed;
        lock (_lock)
        {
            if (!_received.TryGetValue(message.Peer, out var bucket))
            {
                _received[message.Peer] = bucket = new Bucket();
            }

            // O host repassa as mensagens dos outros convidados: a cota dele é a da sala.
            allowed = bucket.Take(room.Role == CoopRole.Guest ? Math.Max(1, room.Peers.Count - 1) : 1);
        }

        // O host acrescenta o número de quem mandou: uns bytes a mais.
        if (!allowed || message.Data.Length > MaxBytes + 64 || Read(message) is not { } note)
        {
            if (Interlocked.Increment(ref _dropped) == 1)
            {
                _log?.Warn("co-op: mensagens de um amigo foram ignoradas (grandes, rápidas demais ou estragadas).");
            }

            return;
        }

        var from = room.Role == CoopRole.Host || note.From == 0 ? message.Peer : note.From;
        if (room.Role == CoopRole.Host)
        {
            var data = JsonSerializer.SerializeToUtf8Bytes(note with { From = from });
            foreach (var p in room.Peers.Where(p => p.Ready && p.Id != from && p.Id != room.SelfPeer && (note.To == 0 || note.To == p.Id)))
            {
                try
                {
                    await _coop!.SendAsync(p.Id, _topic, data, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _log?.Debug($"co-op: {p.Name} não recebeu uma mensagem ({ex.Message})");
                }
            }
        }

        if (note.To != 0 && note.To != room.SelfPeer)
        {
            return;
        }

        var raw = new Event { Type = EventTypes.CoopMessage, Session = _session?.Invoke() ?? "", TimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
        raw.Data["name"] = Value.From(note.Name);
        raw.Data["value"] = Lang.LangJson.ReadDynamic(JsonSerializer.SerializeToElement(note.Value));
        raw.Data["peer"] = Value.From(from);
        raw.Data["player"] = Value.From(room.Peers.FirstOrDefault(p => p.Id == from)?.Name ?? "");
        _raise?.Invoke(new GameEvent(raw));
    }

    private static Envelope? Read(CoopMessage message)
    {
        try
        {
            return JsonSerializer.Deserialize<Envelope>(message.Data.Span) is { Name.Length: > 0 and <= MaxName } note ? note : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonNode? ToNode(object? value) => value switch
    {
        null => null,
        Value v => JsonSerializer.SerializeToNode(v.ToObject()),
        _ => JsonSerializer.SerializeToNode(value, value.GetType()),
    };

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_coop is null)
        {
            return;
        }

        await _stop.CancelAsync().ConfigureAwait(false);
        if (_watch is { } watch)
        {
            await watch.ConfigureAwait(false);
        }
    }

    private sealed record Envelope(string Name, JsonNode? Value, uint To, uint From);

    /// <summary>Balde de fichas: enche <see cref="PerSecond"/> por segundo até <see cref="Burst"/>.</summary>
    private sealed class Bucket
    {
        private double _tokens = -1;
        private long _at = Environment.TickCount64;

        public bool Take(int share = 1)
        {
            var now = Environment.TickCount64;
            _tokens = _tokens < 0 ? Burst * share : Math.Min(Burst * share, _tokens + ((now - _at) / 1000.0 * PerSecond * share));
            _at = now;
            if (_tokens < 1)
            {
                return false;
            }

            _tokens--;
            return true;
        }
    }
}
