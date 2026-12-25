// WhatDoYouRemember — ação síncrona "o-que-voce-lembra": o assistente conta no chatbox o que lembra de você.
//
// Sem argumento: o resumo (Greetings.Summary) — sessões, tempo, desde quando, emote favorito, humor mais comum,
// preferências e os lugares e momentos deste mundo — e, no log, o texto completo de Describe() das duas memórias:
// resumo, fatos, a relação com o dono e as lembranças recentes (é esse texto que a versão com IA entrega ao modelo).
// Com "busca" ({"busca": "clube"}): Recall nas duas memórias (pelas palavras, sem acento, mais a recência e a
// importância) e as três lembranças mais novas entre as achadas.
// Também roda pelo avatar: toggle MB_Lembrar.

[Action("o-que-voce-lembra", Description = "O assistente conta no chatbox o que lembra de você (argumento opcional \"busca\": procura nas lembranças).")]
public sealed class WhatDoYouRemember : ISyncAction
{
    public void Run(ScriptContext ctx, ActionArgs args)
    {
        var owner = Memories.Owner(ctx);
        var world = Memories.World(ctx);
        var query = args.Get("busca", string.Empty).Trim();
        if (query.Length > 0)
        {
            var found = owner.Recall(query: query, max: 3)
                .Concat(world.Recall(query: query, max: 3))
                .OrderByDescending(e => e.Time)
                .Take(3)
                .ToList();
            if (found.Count == 0)
            {
                Chatbox.Say($"Não lembro nada sobre \"{query}\".");
                return;
            }

            foreach (var episode in found)
            {
                Chatbox.Say($"{episode.Time.ToLocalTime():dd/MM}: {episode.Text}");
            }

            return;
        }

        foreach (var line in Greetings.Summary(owner, world))
        {
            Chatbox.Say(line);
        }

        ctx.Log.Info($"memória global:{Environment.NewLine}{owner.Describe(about: Memories.OwnerKey)}");
        ctx.Log.Info($"memória deste mundo (\"{world.World}\"):{Environment.NewLine}{world.Describe()}");
    }
}
