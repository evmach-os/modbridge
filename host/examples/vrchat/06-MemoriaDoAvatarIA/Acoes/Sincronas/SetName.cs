// SetName — ação síncrona "meu-nome": o assistente passa a lembrar o seu nome (argumento "nome").
//
// O OSC não diz o nome de quem joga, e o VRChat não manda o que você digita no chatbox para apps externos: o nome
// chega por aqui (Studio → Executar ação → meu-nome, argumentos {"nome": "Pedro"}). Fica no fato "dono" da memória
// GLOBAL — vale em todos os mundos — e vira também uma lembrança (importância alta). Sem argumento, só mostra o nome
// que ele lembra.

[Action("meu-nome", Description = "O assistente lembra o seu nome (argumento \"nome\"); sem argumento, diz qual nome lembra.")]
public sealed class SetName : ISyncAction
{
    private const int MaxLength = 32;

    public void Run(ScriptContext ctx, ActionArgs args)
    {
        var owner = Memories.Owner(ctx);
        var current = Memories.OwnerName(owner);
        var name = args.Get("nome", string.Empty).Trim();
        if (name.Length == 0)
        {
            if (current.Length == 0)
            {
                ctx.Log.Info("o assistente ainda não sabe o seu nome: rode meu-nome com {\"nome\": \"Seu nome\"}.");
                return;
            }

            ctx.Log.Info($"o assistente lembra: seu nome é {current}.");
            Chatbox.Say($"Você é {current}. Não esqueço!");
            return;
        }

        if (name.Length > MaxLength)
        {
            name = name[..MaxLength];
        }

        if (name == current)
        {
            Chatbox.Say($"Eu sei, {name}!");
            return;
        }

        owner.SetFact(Fact.Owner, name);
        owner.Remember(
            current.Length > 0 ? $"O dono pediu para ser chamado de {name} (antes: {current})." : $"O dono se apresentou: {name}.",
            kind: "dono",
            about: [Memories.OwnerKey],
            importance: 0.9,
            source: "meu-nome");
        ctx.Log.Info($"nome do dono: {name}.");
        Chatbox.Say($"Prazer, {name}! Vou lembrar.");
    }
}
