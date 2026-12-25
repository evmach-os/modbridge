// OnCommand — ação de evento "player.chat": os comandos da Brisa.
//   !segue           → volta a seguir você;
//   !espera          → fica parada aqui até outra ordem (wait);
//   !acampa [raio]   → passeia à toa por perto e usa os móveis (wait com sandbox; raio em metros, 0 = o do jogo).

[OnEvent("player.chat")]
public sealed class OnCommand : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var text = (e.GetString("message") ?? string.Empty).Trim();
        var parts = text.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || Brisa.Id is null)
        {
            return;
        }

        switch (parts[0].ToLowerInvariant())
        {
            case "!segue" or "!seguir":
                await WaitAndCamp.ApplyAsync(ctx, "seguir", 0);
                await Brisa.SayAsync(ctx, "Vamos.");
                break;

            case "!espera" or "!esperar":
                await WaitAndCamp.ApplyAsync(ctx, "esperar", 0);
                await Brisa.SayAsync(ctx, "Espero aqui.");
                break;

            case "!acampa" or "!acampar":
                var radius = parts.Length > 1 && double.TryParse(parts[1], out var r) ? Math.Clamp(r, 0, 32) : 0;
                await WaitAndCamp.ApplyAsync(ctx, "acampar", radius);
                await Brisa.SayAsync(ctx, radius > 0 ? $"Vou ficar por aqui, num raio de {radius:0} m." : "Vou ficar por aqui.");
                break;
        }
    }
}
