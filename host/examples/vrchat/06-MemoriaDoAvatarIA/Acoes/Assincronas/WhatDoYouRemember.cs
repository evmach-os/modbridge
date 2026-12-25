// WhatDoYouRemember — ação assíncrona "o-que-voce-lembra": a IA conta no chatbox o que lembra de você.
//
// Um pedido avulso (ctx.Ai(), sem cérebro), numa linha só:
//   .WithMemory(memoria, sobre)  a seção "Memória de Assistente" (Describe: resumo, fatos, a relação com o "dono" e
//                                as lembranças que combinam com a pergunta);
//   .WithContext(rótulo, texto)  a memória deste mundo, como um bloco com rótulo;
//   .WithGameTools(...)          só a ferramenta de memória "lembrar": a IA pode procurar mais, mas aqui não escreve.
// Argumento opcional "busca" ({"busca": "clube"}): a pergunta vira "o que você lembra sobre clube?".
// Sem o motor-llm, AskOrDefaultAsync devolve o resumo pronto (Greetings.Summary, o mesmo da versão sem IA).
// Também roda pelo avatar (toggle MB_Lembrar). Concurrency = Skip: um resumo de cada vez.

[Action("o-que-voce-lembra", Description = "A IA conta no chatbox o que lembra de você (argumento opcional \"busca\": um assunto).", Concurrency = ActionConcurrency.Skip)]
public sealed class WhatDoYouRemember : IAsyncAction
{
    private const string Role =
        "Você é o assistente pessoal (com memória) do dono deste avatar no VRChat. Fale em português do Brasil, em até "
        + "duas frases curtas (o chatbox tem 144 caracteres), sem emojis e sem aspas. Use só o que está na memória; se não "
        + "lembrar de algo, diga que não lembra.";

    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        var owner = Memories.Owner(ctx);
        var world = Memories.World(ctx);
        var topic = args.Get("busca", string.Empty).Trim();
        var question = topic.Length > 0
            ? $"O que você lembra sobre \"{topic}\"? Se precisar, procure com a ferramenta lembrar."
            : "Conte ao dono o que você lembra dele.";
        var canned = string.Join("\n", Greetings.Summary(owner, world));

        var text = await ctx.Ai()
            .Prompt(question)
            .WithSystem(Role)
            .WithMemory(owner, Memories.OwnerKey)
            .WithContext($"Memória deste mundo ({world.World})", world.Describe(query: topic.Length > 0 ? topic : null, maxEpisodes: 4))
            .WithGameTools(GameToolset.Empty(ctx.Session).WithMemory(owner).Only("lembrar"))
            .AskOrDefaultAsync(canned, ct);

        text = text.Trim();
        if (text.Length == 0)
        {
            text = canned;
        }

        ctx.Log.Info($"o que lembro: {text.ReplaceLineEndings(" ")}");
        Chatbox.Say(text);
    }
}
