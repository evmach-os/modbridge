// Recall — ação síncrona "lembrar" (argumento opcional "sobre": uma palavra; vazio = as mais importantes): as
// lembranças deste personagem no log e na fala.

[Action("lembrar", Description = "A Brisa conta o que lembra deste personagem (sobre = uma palavra; vazio = o mais importante).")]
public sealed class Recall : ISyncAction
{
    public void Run(ScriptContext ctx, ActionArgs args)
    {
        var about = args.Get("sobre", string.Empty);
        var found = Chronicle.Memory(ctx).Recall(query: string.IsNullOrWhiteSpace(about) ? null : about, max: 3);
        var line = found.Count == 0 ? "Não lembro de nada disso." : string.Join(" ", found.Select(f => f.Text));
        ctx.Fire(() => Companion.SayAsync(ctx, line), "lembrar");
    }
}
