using System.Text.Json.Nodes;
using ModBridge.Mcp.Rpc;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Mcp;

/// <summary>Uma sessão de jogo emprestada para uma chamada (o cliente é descartado no fim, se foi aberto para ela).</summary>
internal sealed class GameLease : IAsyncDisposable
{
    private readonly ModBridgeClient? _owned;

    public GameLease(GameSession session, string origin, ModBridgeClient? owned)
    {
        Session = session;
        Origin = origin;
        _owned = owned;
    }

    public GameSession Session { get; }

    /// <summary>De onde veio a sessão (para a IA saber se é o jogo simulado).</summary>
    public string Origin { get; }

    public ValueTask DisposeAsync() => _owned?.DisposeAsync() ?? ValueTask.CompletedTask;
}

/// <summary>Conexão com o bridge e escolha da sessão de jogo.</summary>
internal static class GameAccess
{
    /// <summary>
    /// A sessão para olhar/agir no jogo: a da execução do próprio MCP (se houver, inclusive no jogo simulado); senão a
    /// do bridge do ModBridge (o que o app sobe). Com <paramref name="required"/> falso, devolve nulo se não houver.
    /// </summary>
    /// <param name="context">O projeto do servidor MCP.</param>
    /// <param name="runner">A execução do próprio MCP (se houver).</param>
    /// <param name="game">Jogo pedido (ex.: <c>minecraft</c>); nulo = qualquer.</param>
    /// <param name="required">Falso = devolve nulo em vez de erro quando não houver sessão.</param>
    /// <param name="ct">Cancelamento.</param>
    public static async Task<GameLease?> AcquireAsync(
        McpProjectContext context,
        ProjectRunner runner,
        string? game,
        bool required,
        CancellationToken ct)
    {
        if (runner.Active is { } run && (game is null || string.Equals(run.Session.Game, game, StringComparison.OrdinalIgnoreCase)))
        {
            return new GameLease(
                run.Session,
                run.Mock ? "execução do MCP no jogo simulado (mock)" : "execução do MCP no jogo",
                owned: null);
        }

        ModBridgeClient client;
        try
        {
            client = await ModBridgeClient.ConnectAsync(
                    new ModBridgeClientOptions
                    {
                        Address = context.ResolveControlAddress(),
                        ConnectTimeout = TimeSpan.FromSeconds(2),
                        PipeConnectTimeout = TimeSpan.FromMilliseconds(750),
                        DefaultCallTimeout = TimeSpan.FromSeconds(5),
                        AutoRefreshCapabilities = false,
                    },
                    ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ModBridgeException or FormatException)
        {
            if (!required)
            {
                return null;
            }

            throw BridgeDown(ex);
        }

        try
        {
            var sessions = await client.ListSessionsAsync(ct).ConfigureAwait(false);
            var info = Pick(sessions, sessionId: null, game, out var reason);
            if (info is null)
            {
                await client.DisposeAsync().ConfigureAwait(false);
                if (!required)
                {
                    return null;
                }

                throw new McpToolException(reason, new JsonObject { ["sessoes"] = Describe(sessions) });
            }

            var session = await client.GetSessionAsync(info.Id, ct).ConfigureAwait(false);
            return new GameLease(session, "bridge do ModBridge", client);
        }
        catch (Exception ex) when (ex is not McpToolException)
        {
            await client.DisposeAsync().ConfigureAwait(false);
            if (ex is OperationCanceledException)
            {
                throw;
            }

            if (!required)
            {
                return null;
            }

            throw new McpToolException("O bridge respondeu com erro: " + ex.Message);
        }
    }

    /// <summary>Erro "bridge fora do ar", com o que fazer.</summary>
    public static McpToolException BridgeDown(Exception ex) => new(
        "O bridge do ModBridge não está respondendo: abra o ModBridge (o app sobe o bridge sozinho) e o jogo com o mod. " +
        "Para testar sem o jogo, use rodar_projeto com mock=true.",
        new JsonObject { ["detalhe"] = ex.Message });

    /// <summary>
    /// Escolhe a sessão: a pedida (<paramref name="sessionId"/>), senão a do <paramref name="game"/>, senão a única, senão
    /// a única que não é o jogo simulado, senão a primeira. Nulo (com o motivo) se não há sessão que sirva.
    /// </summary>
    public static SessionInfo? Pick(IReadOnlyList<SessionInfo> sessions, string? sessionId, string? game, out string reason)
    {
        reason = string.Empty;
        if (sessions.Count == 0)
        {
            reason = "Nenhum jogo conectado ao bridge: abra o jogo com o mod do ModBridge (no Minecraft, entre num mundo). " +
                     "Para testar sem o jogo, use rodar_projeto com mock=true.";
            return null;
        }

        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            var exact = sessions.FirstOrDefault(s => string.Equals(s.Id, sessionId, StringComparison.Ordinal));
            if (exact is null)
            {
                reason = $"Sessão '{sessionId}' não está conectada. Conectadas: {string.Join(", ", sessions.Select(Label))}.";
            }

            return exact;
        }

        var candidates = sessions.ToList();
        if (!string.IsNullOrWhiteSpace(game))
        {
            candidates = sessions.Where(s => string.Equals(s.Game, game, StringComparison.OrdinalIgnoreCase)).ToList();
            if (candidates.Count == 0)
            {
                reason = $"Nenhuma sessão do jogo '{game}'. Conectadas: {string.Join(", ", sessions.Select(Label))}.";
                return null;
            }
        }

        if (candidates.Count == 1)
        {
            return candidates[0];
        }

        var real = candidates.Where(s => !string.Equals(s.Game, "mock", StringComparison.OrdinalIgnoreCase)).ToList();
        return real.Count >= 1 ? real[0] : candidates[0];
    }

    /// <summary>Sessões em texto curto.</summary>
    public static JsonArray Describe(IEnumerable<SessionInfo> sessions)
    {
        var array = new JsonArray();
        foreach (var s in sessions)
        {
            array.Add(Label(s));
        }

        return array;
    }

    /// <summary>A sessão em JSON curto.</summary>
    public static JsonObject SessionJson(GameSession session) => new()
    {
        ["id"] = session.Id,
        ["jogo"] = session.Game,
        ["versao"] = session.GameVersion,
    };

    private static string Label(SessionInfo s) => $"{s.Id} ({s.Game} {s.GameVersion})".Replace(" )", ")", StringComparison.Ordinal);
}
