// OnCommand — ação de evento "player.chat": as ordens da Brisa. Com o jogo segurando ela, as ordens que mexem no
// corpo só ficam no log (o jogo daria UNAVAILABLE).
//   !segue, !espera, !acampa      → o modo (Aventura.Mode);
//   !abrir [id], !bau [id]        → usar um objeto (vazio = a porta/baú do mock);
//   !revistar [id]                → revistar um corpo;
//   !curar                        → a cura em você;
//   !aparencia                    → a próxima aparência;
//   !saque on|off                 → revistar sozinha os corpos depois da luta;
//   !ajuda.

[OnEvent("player.chat")]
public sealed class OnCommand : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var parts = (e.GetString("message") ?? string.Empty).Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || !parts[0].StartsWith('!') || Aventura.Id is not { } id)
        {
            return;
        }

        var command = parts[0].ToLowerInvariant();
        var rest = parts.Length > 1 ? parts[1].Trim() : string.Empty;
        if (command == "!ajuda")
        {
            await Aventura.SayAsync(ctx, "!segue, !espera, !acampa, !abrir, !bau, !revistar, !curar, !aparencia, !saque on|off.");
            return;
        }

        if (Aventura.Held is { } held)
        {
            ctx.Log.Info($"o jogo está com a {Aventura.Name} ({held}): \"{command}\" fica sem resposta.");
            return;
        }

        switch (command)
        {
            case "!segue" or "!espera" or "!acampa":
                Aventura.Mode = command switch { "!espera" => "esperar", "!acampa" => "acampar", _ => "seguir" };
                await Aventura.ApplyModeAsync(ctx);
                await Aventura.SayAsync(ctx, Aventura.Mode switch { "esperar" => "Espero aqui.", "acampar" => "Vou ficar por aqui.", _ => "Vamos." });
                break;

            case "!abrir":
                ctx.Actions.Run("usar-objeto", ActionArgs.Of(("alvo", rest.Length == 0 ? "mock:door" : rest)));
                break;

            case "!bau":
                ctx.Actions.Run("usar-objeto", ActionArgs.Of(("alvo", rest.Length == 0 ? "mock:chest" : rest)));
                break;

            case "!revistar":
                ctx.Actions.Run("usar-objeto", ActionArgs.Of(("alvo", rest)));
                break;

            case "!curar":
                var heal = (ctx.Session.Capabilities.GetParam(CapabilityNames.CompanionAbilities, "list")?.AsStringList() ?? [])
                    .FirstOrDefault(a => a is "heal" or "healing" or "healing_hands");
                if (heal is null)
                {
                    await Aventura.SayAsync(ctx, "Não sei curar aqui.");
                    break;
                }

                try
                {
                    await ctx.Session.Companions.UseAbilityAsync(id, heal, e.SourceId, ct: ctx.CancellationToken);
                }
                catch (ModBridgeUnavailableException)
                {
                    Aventura.Held ??= "game";
                }

                break;

            case "!aparencia":
                ctx.Actions.Run("proxima-aparencia");
                break;

            case "!saque":
                ctx.State.Set("saquear", rest != "off");
                await Aventura.SayAsync(ctx, rest == "off" ? "Deixo os corpos em paz." : "Eu reviso os corpos depois da luta.");
                break;
        }
    }
}
