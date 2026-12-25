// SetPreference — ação síncrona "preferencia": guarda uma preferência sua (argumentos "chave" e "valor").
//
// Vira o fato "pref.<chave>" da memória GLOBAL: {"chave": "musica", "valor": "lo-fi"} → pref.musica = "lo-fi".
// Valor vazio apaga a preferência (RemoveFact). Sem argumentos, lista as que ele lembra.
// Uma delas o próprio assistente usa: "cumprimento" = o emote das boas-vindas ("acenar", "aplaudir", "apontar",
// "comemorar", "dançar" ou o número do VRCEmote) — {"chave": "cumprimento", "valor": "dançar"}.

[Action("preferencia", Description = "Guarda uma preferência (argumentos \"chave\" e \"valor\"; valor vazio apaga). Sem argumentos, lista as preferências.")]
public sealed class SetPreference : ISyncAction
{
    public void Run(ScriptContext ctx, ActionArgs args)
    {
        var owner = Memories.Owner(ctx);
        var key = args.Get("chave", string.Empty).Trim().ToLowerInvariant();
        if (key.Length == 0)
        {
            var all = Memories.Preferences(owner);
            ctx.Log.Info(all.Count == 0
                ? "nenhuma preferência ainda: rode preferencia com {\"chave\": \"cumprimento\", \"valor\": \"dançar\"}."
                : "preferências: " + string.Join(", ", all.Select(p => $"{p.Key} = {p.Value}")));
            return;
        }

        var factKey = Fact.PreferencePrefix + key;
        var value = args.Get("valor", string.Empty).Trim();
        if (value.Length == 0)
        {
            ctx.Log.Info(owner.RemoveFact(factKey) ? $"preferência \"{key}\" esquecida." : $"não havia preferência \"{key}\".");
            return;
        }

        if (factKey == Fact.GreetingEmote && Avatar.ParseEmote(value) is null)
        {
            ctx.Log.Warn($"\"{value}\" não é um emote conhecido (acenar, aplaudir, apontar, comemorar, dançar ou um número): as boas-vindas continuam com o aceno.");
        }

        owner.SetFact(factKey, value);
        ctx.Log.Info($"preferência: {key} = {value}.");
        Chatbox.Say($"Anotado: {key} = {value}.");
    }
}
