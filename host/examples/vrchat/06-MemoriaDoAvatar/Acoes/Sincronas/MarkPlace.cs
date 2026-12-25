// MarkPlace — ação síncrona "marcar-lugar": guarda um lugar na memória DESTE MUNDO (argumentos "nome" e "nota").
//
// O OSC não dá a posição do avatar nem o nome do mundo: o "lugar" é o que você descrever — ex.:
// {"nome": "Mesa do DJ", "nota": "no Clube Noturno, perto do palco"}. Vira uma lembrança (tipo "lugar", sobre o
// nome, importância 0,8) e entra na lista do fato "lugares". No VRChat a memória "deste mundo" é sempre a
// "vrchat-padrao", então vale pôr o nome do mundo na nota. Sem "nome", só lista os lugares marcados.

[Action("marcar-lugar", Description = "Guarda um lugar na memória deste mundo (argumentos \"nome\" e \"nota\"). Sem nome, lista os lugares.")]
public sealed class MarkPlace : ISyncAction
{
    public void Run(ScriptContext ctx, ActionArgs args)
    {
        var name = args.Get("nome", string.Empty).Trim();
        if (name.Length == 0)
        {
            var world = Memories.World(ctx);
            var places = world.GetFact<List<string>>(Fact.Places) ?? new List<string>();
            ctx.Log.Info(places.Count == 0
                ? $"nenhum lugar marcado em \"{world.World}\": rode marcar-lugar com {{\"nome\": \"Mesa do DJ\", \"nota\": \"no Clube Noturno\"}}."
                : $"lugares em \"{world.World}\": {string.Join(", ", places)}.");
            return;
        }

        var count = Diary.MarkPlace(ctx, name, args.Get("nota", string.Empty).Trim());
        ctx.Log.Info($"lugar \"{name}\" guardado ({count} neste mundo).");
        Chatbox.Say($"Lugar \"{name}\" guardado!");
    }
}
