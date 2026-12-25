// NextPhrase — ação síncrona "proxima-frase": frases em rodízio no chatbox.
//
// Sem argumentos, mostra a próxima frase da lista (a posição fica no ctx.State desta ação). Com o argumento
// "frase" (ex.: pelo botão "Executar ação" do Studio), mostra esse texto no lugar — cortado para caber no
// chatbox (144 caracteres).

[Action("proxima-frase", Description = "Mostra a próxima frase do rodízio (ou o argumento \"frase\").")]
public sealed class NextPhrase : ISyncAction
{
    private static readonly string[] Phrases =
    [
        "Olá! Este chatbox é controlado por um script do ModBridge.",
        "Bebe água, viu?",
        "Explorando mundos novos hoje.",
        "Se eu sumir, é porque fui pegar um café.",
        "Dica: o OSC fica no Menu de Ação → Opções → OSC.",
    ];

    public void Run(ScriptContext ctx, ActionArgs args)
    {
        var custom = args.Get<string?>("frase", null);
        string text;
        if (!string.IsNullOrWhiteSpace(custom))
        {
            text = custom;
        }
        else
        {
            var index = ctx.State.Get("indice", 0L);
            text = Phrases[(int)(index % Phrases.Length)];
            ctx.State.Set("indice", (index + 1) % Phrases.Length);
        }

        var clean = Chatbox.Clean(text);
        if (clean.Length < text.Trim().Length)
        {
            ctx.Log.Info($"frase cortada para caber no chatbox ({Chatbox.MaxLength} caracteres).");
        }

        Chatbox.Post(clean);
        ctx.Log.Info($"chatbox ← {clean}");
    }
}
