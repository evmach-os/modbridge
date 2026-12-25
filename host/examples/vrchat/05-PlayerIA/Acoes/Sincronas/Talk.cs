// Talk — ação síncrona "conversar": alguém fala com o anfitrião (argumentos "de" = quem e "mensagem").
//
// No VRChat, o que as pessoas digitam no chatbox não sai do jogo (o OSC só deixa ESCREVER no chatbox), então a
// conversa entra por aqui, como no exemplo 06 com IA: Studio → Executar ação → conversar,
// {"de": "Ana", "mensagem": "oi! de onde você é?"}. Quem está no PC repassa o que as pessoas dizem (ou o que ouviu
// no microfone). Não é uma ordem: é a fala de uma pessoa, e ele responde no chatbox como responderia a qualquer um.
// A pessoa passa a estar "por perto" (3 min depois da última fala), a fala vira lembrança dela, explorar/descansar
// param e o cérebro acorda. Várias mensagens seguidas recebem uma resposta só.

[Action("conversar", Description = "Alguém fala com o anfitrião (argumentos \"de\" = quem e \"mensagem\"); ele responde no chatbox lembrando da pessoa.")]
public sealed class Talk : ISyncAction
{
    public void Run(ScriptContext ctx, ActionArgs args)
    {
        var from = args.Get("de", "Visitante") ?? "Visitante";
        var message = args.Get("mensagem", "Oi! Tudo bem?") ?? string.Empty;
        Inbox.Receive(ctx, from, message, "conversar");
    }
}
