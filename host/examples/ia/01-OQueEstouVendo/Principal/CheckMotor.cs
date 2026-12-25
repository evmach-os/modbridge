// CheckMotor — ao iniciar, diz no log se a IA local está pronta e qual modelo o perfil padrão usa.
//
// A IA é opcional: sem o motor-llm (o app EvMachMotorLLM.exe) aberto, o projeto roda igual e a ação
// "descrever-tela" só avisa. ctx.Ai() usa o perfil padrão do manifesto ("visao", seção "ai").

public sealed class CheckMotor : ModScript
{
    public override async Task OnStart(ScriptContext ctx)
    {
        var ai = ctx.Ai();
        if (await ai.IsAvailableAsync(ctx.CancellationToken))
        {
            ctx.Log.Info($"IA local pronta: perfil \"{ai.Profile.Name}\" → {ai.Profile.Model}. Rode a ação descrever-tela.");
        }
        else
        {
            ctx.Log.Warn("motor-llm fechado: abra o EvMachMotorLLM.exe para a ação descrever-tela responder.");
        }

        if (!ctx.Session.Capabilities.Has(CapabilityNames.MediaScreen))
        {
            ctx.Log.Info("sem media.screen nesta sessão: a IA vai responder só pelo contexto do jogo (sem print).");
        }
    }
}
