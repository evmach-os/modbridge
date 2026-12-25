// DescribeScreen — ação assíncrona "descrever-tela" (argumento opcional "pergunta").
//
// A IA local olha a tela do jogo e diz o que vê. O pedido inteiro cabe numa linha (veja abaixo):
//   Prompt(...)       o que perguntar;
//   WithScreen()      o print da janela do jogo desta sessão (JPEG pequeno, sem salvar arquivo);
//   WithSystem(...)   o papel da IA (substitui o "system" do perfil);
//   WithContext()     o contexto do jogo em texto: jogador, mundo, o que está por perto, eventos recentes.
// O ctx.Ai() cuida do resto: a conexão com o motor-llm, o modelo do perfil, a reserva e o rastro (painel IA).
//
// O resultado vai para o log e para o chat do jogo (se a sessão tiver player.chat). Sem o motor-llm (ou se ele não
// responder a tempo), AskOrDefaultAsync devolve o valor reserva ("") em vez de lançar: a ação só avisa no log.
// Sem media.screen (o mock dos testes, por exemplo), o pedido segue sem imagem, só com o contexto.

[Action("descrever-tela", Description = "A IA local olha a tela do jogo e descreve o que vê (log e chat).")]
public sealed class DescribeScreen : IAsyncAction
{
    private const string Role =
        "Você é um narrador de jogo. Responda em português, em uma ou duas frases curtas, sem emojis.";

    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        var question = args.Get("pergunta", "O que está acontecendo na tela agora?");

        // print + prompt + system + contexto, numa linha.
        var text = await ctx.Ai().Prompt(question).WithScreen().WithSystem(Role).WithContext().AskOrDefaultAsync(string.Empty, ct);

        if (string.IsNullOrWhiteSpace(text))
        {
            ctx.Log.Warn("a IA local não respondeu (o motor-llm está aberto? veja o painel IA do Studio).");
            return;
        }

        text = text.Trim();
        ctx.Log.Info($"IA: {text}");
        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerChat))
        {
            return;
        }

        try
        {
            await ctx.Session.Player.ChatAsync(ForChat(text), ct: ct);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"não deu para escrever no chat: {ex.Message}");
        }
    }

    /// <summary>Uma linha curta, marcada e sem "/" no começo (o jogo trataria como comando).</summary>
    private static string ForChat(string text)
    {
        var line = "[IA] " + text.ReplaceLineEndings(" ");
        return line.Length <= 200 ? line : line[..197] + "...";
    }
}
