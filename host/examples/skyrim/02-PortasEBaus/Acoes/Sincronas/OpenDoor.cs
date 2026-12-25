// OpenDoor — ação síncrona "abrir-porta" (sem argumentos): pede à Brisa para usar a porta do mundo simulado (no
// Skyrim, troque Objects.MockDoor pela referência da porta). Só dispara a ação "usar-objeto".

[Action("abrir-porta", Description = "A Brisa abre (ou fecha) a porta do exemplo.")]
public sealed class OpenDoor : ISyncAction
{
    public void Run(ScriptContext ctx, ActionArgs args) =>
        ctx.Actions.Run("usar-objeto", ActionArgs.Of(("alvo", Objects.MockDoor)));
}
