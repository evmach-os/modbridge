// PersonNearby — ação síncrona "pessoa-por-perto": diz ao anfitrião quem chegou ou saiu (argumentos "nome" e "perto").
//
// O VRChat não diz pelo OSC quem está na instância. A visão vê gente (e às vezes lê o nome acima da cabeça), mas pode
// estar desligada ou sem captura de tela; por aqui, quem está no PC conta: {"nome": "Ana"} (chegou; vale 15 min) ou
// {"nome": "Ana", "perto": false} (saiu). Também serve para testar no mock, que não tem outras pessoas.
// Não é uma ordem: é percepção. O que ele faz com isso (cumprimentar, esperar, dar espaço) é a utilidade que decide.

[Action("pessoa-por-perto", Description = "Diz ao anfitrião quem chegou (\"nome\") ou saiu (\"perto\": false) — o VRChat não conta pelo OSC.")]
public sealed class PersonNearby : ISyncAction
{
    public void Run(ScriptContext ctx, ActionArgs args)
    {
        var name = Social.Clean(args.Get("nome", "Visitante"));
        if (name.Length == 0)
        {
            name = "Visitante";
        }

        var near = Arg.Bool(args, "perto", true);
        Social.FromStudio(name, near, DateTimeOffset.UtcNow);
        ctx.Log.Info(near ? $"{name} está por perto (pelo Studio)." : $"{name} saiu (pelo Studio).");
    }
}
