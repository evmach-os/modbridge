// Talk — ação síncrona "conversar": você "fala" com o assistente (argumento "mensagem").
//
// No VRChat, o que você digita no chatbox não sai para apps externos (o OSC só deixa ESCREVER no chatbox), então a
// conversa entra por aqui: Studio → Executar ação → conversar, {"mensagem": "meu nome é Pedro e eu adoro dançar"}.
// A mensagem vira uma lembrança (tipo "conversa", importância baixa) — a IA decide se guarda algo mais forte com as
// ferramentas (guardar_fato, anotar) — e o cérebro acorda para responder no chatbox. Várias mensagens seguidas
// esperam juntas no Inbox e recebem uma resposta só.

[Action("conversar", Description = "Fala com o assistente (argumento \"mensagem\"); ele responde no chatbox com o que lembra de você.")]
public sealed class Talk : ISyncAction
{
    private const int MaxLength = 300;

    public void Run(ScriptContext ctx, ActionArgs args)
    {
        var message = args.Get("mensagem", "Oi! Você lembra de mim?").Trim();
        if (message.Length == 0)
        {
            return;
        }

        if (message.Length > MaxLength)
        {
            message = message[..MaxLength];
        }

        var owner = Memories.Owner(ctx);
        var name = Memories.OwnerName(owner);
        owner.Remember(
            $"{(name.Length > 0 ? name : "O dono")} disse: \"{message}\"",
            kind: "conversa",
            about: [Memories.OwnerKey],
            importance: 0.3,
            source: "conversar");
        Inbox.Post(message);

        if (!ctx.Brains.IsRunning(Assistente.BrainName))
        {
            ctx.Log.Warn("o cérebro do assistente está parado (Studio: painel IA → Cérebros → iniciar): a mensagem espera.");
            return;
        }

        ctx.Brains.Wake(Assistente.BrainName, "conversar");
    }
}
