// AskCouncil — ação assíncrona "consultar-conselho": a pergunta do piloto, votada às claras no log.
//
// VoteAsync<T>(perfis): o pedido (contexto e prompt montados uma vez) vai a todos os perfis em paralelo. Volta o
// vencedor (maioria pela resposta; empate = a ordem da lista), cada voto (perfil, valor, erro, tempo) e o acordo
// (de 0 a 1). Esta ação não age: só mostra como o conselho pensa. Sem o motor-llm, todos os votos falham e o
// VoteAsync lança — a ação avisa e segue.

[Action("consultar-conselho", Description = "Pergunta aos perfis visao e rapido qual a próxima ação do jogador e mostra os votos.")]
public sealed class AskCouncil : IAsyncAction
{
    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        try
        {
            var vote = await ctx.Ai()
                .Prompt("Qual a próxima ação do jogador?")
                .AppendSystem(Piloto.Rules)
                .WithContext(GameContext.Player | GameContext.World | GameContext.Nearby)
                .VoteAsync<Piloto.Plano>(["visao", "rapido"], ct);

            foreach (var ballot in vote.Ballots)
            {
                ctx.Log.Info(ballot.Ok
                    ? $"voto de {ballot.Profile}: {ballot.Value?.Acao} ({ballot.Value?.Direcao}) em {ballot.Elapsed.TotalMilliseconds:0} ms"
                    : $"voto de {ballot.Profile}: falhou ({ballot.Error})");
            }

            ctx.Log.Info($"o conselho decidiu: {vote.Winner.Acao} ({vote.Winner.Direcao}), acordo de {vote.Agreement * 100:0} %.");
        }
        catch (Exception ex) when (ex is AiException or LlmException)
        {
            ctx.Log.Warn($"o conselho não respondeu: {ex.Message}");
        }
    }
}
