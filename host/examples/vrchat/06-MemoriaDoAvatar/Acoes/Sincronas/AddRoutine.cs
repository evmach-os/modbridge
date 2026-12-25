// AddRoutine — ação síncrona "anotar-rotina": anota uma rotina sua na memória GLOBAL (argumento "texto").
//
// Ex.: {"texto": "karaokê no clube às sextas à noite"}. Vira uma lembrança (tipo "rotina", importância 0,8). Nas
// boas-vindas, o assistente procura (Recall) uma rotina que fale de hoje — o dia da semana ou, se ela não cita dia,
// o período ("manhã", "tarde", "noite", "madrugada") — e lembra: "Lembrete: karaokê no clube às sextas à noite".
// Sem argumento, lista as rotinas anotadas.

[Action("anotar-rotina", Description = "Anota uma rotina sua (argumento \"texto\", ex.: \"karaokê às sextas à noite\"); o assistente lembra no dia. Sem argumento, lista.")]
public sealed class AddRoutine : ISyncAction
{
    public void Run(ScriptContext ctx, ActionArgs args)
    {
        var text = args.Get("texto", string.Empty).Trim();
        if (text.Length == 0)
        {
            var routines = Memories.Owner(ctx)
                .Recall(query: "rotina", about: Memories.OwnerKey, max: 20)
                .Where(e => e.Kind == "rotina")
                .Select(e => e.Text)
                .ToList();
            ctx.Log.Info(routines.Count == 0
                ? "nenhuma rotina anotada: rode anotar-rotina com {\"texto\": \"karaokê às sextas à noite\"}."
                : $"rotinas: {string.Join(" | ", routines)}");
            return;
        }

        Diary.AddRoutine(ctx, text);
        ctx.Log.Info($"rotina anotada: {text}");
        Chatbox.Say("Rotina anotada! Eu te lembro no dia.");
    }
}
