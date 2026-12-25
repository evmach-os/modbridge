// Skills — as habilidades do Player IA (ctx.Plans.RegisterSkill) e as condições das receitas (RegisterCondition).
//
// Habilidade = uma coisa simples que o corpo sabe fazer; o PLANO (receita em Planos/*.json, ou composto pela IA) é a
// sequência. O runner dos planos chama a habilidade com os argumentos do passo e um token (cancelado no prazo do passo,
// ao trocar de plano ou ao parar), e espera um SkillResult: deu certo / falhou + o motivo (o motivo vai para o
// histórico do plano, para a aba Planos do Studio e para o nível 4). As descrições abaixo vão para a IA compor planos.
//
//   andar      passos curtos pelo OSC, conferindo entre eles a visão (parede? gente na frente?) e a velocidade do
//              avatar (saiu do lugar?) — sem posição, é andar "às cegas" com esses dois sentidos;
//   virar      giro relativo, em graus ou "para onde parece interessante"/"para a gente" (pela visão);
//   pular      pula;
//   falar      chatbox, com os limites do VRChat e o cuidado contra spam (Chatbox.cs); "gerar" cria a frase pela IA;
//   gesto      emote (VRCEmote) ou um parâmetro do avatar por alguns segundos;
//   esperar    tempo, ou até a pessoa responder / até aparecer gente (falha se não acontecer: é o gatilho do nível 4
//              para "está me ignorando — dar espaço" e "a pessoa saiu");
//   descansar  fica parado e quieto (o "AFK" dele: o AFK do VRChat não dá para ligar pelo OSC); acorda se alguém falar.
// Toda habilidade informa o andamento (Report) pelo menos a cada ~4 s: sem isso, o runner acha que o passo "parou" (15 s)
// e chama o nível 4 à toa. Erro do jogo (ModBridgeException) vira falha com o motivo; nada de exceção para o runner.
//
// Condições (pular_se / pronto_quando nas receitas; "!" na frente nega):
//   gente_perto, sozinho, pessoa_na_frente, parede_na_frente, falei_ha_pouco[:segundos], perto:<pessoa>,
//   respondeu:<pessoa> (a pessoa, com nome, falou com ele no último minuto), cansado, visao.

public static class Skills
{
    private static readonly object Sync = new();
    private static bool _registered;

    /// <summary>Registra tudo (uma vez por versão; o principal e o cérebro chamam, quem vier primeiro registra).</summary>
    public static void Register(ScriptContext ctx)
    {
        lock (Sync)
        {
            if (_registered)
            {
                return;
            }

            _registered = true;
        }

        var plans = ctx.Plans;
        plans.RegisterSkill(
            "andar",
            "Anda para a frente em passos curtos (sem posição: às cegas, conferindo a visão e se saiu do lugar). Args: passos "
            + "(1 a 8, padrão 2), checar (olha pela visão antes; padrão true), correr (padrão false). Falha com parede ou "
            + "obstáculo à frente, ou se não sair do lugar; para sozinho se houver gente bem na frente.",
            Guard("andar", WalkAsync));
        plans.RegisterSkill(
            "virar",
            "Gira no lugar. Args: graus (+ direita, - esquerda; padrão 90) ou para (interessante | gente | esquerda | "
            + "direita | atras); interessante e gente usam a visão.",
            Guard("virar", TurnAsync));
        plans.RegisterSkill("pular", "Pula. Args: vezes (1 a 3, padrão 1).", Guard("pular", JumpAsync));
        plans.RegisterSkill(
            "falar",
            "Fala no chatbox (uma mensagem de até 144 caracteres; não repete e não fala por iniciativa própria se falou há "
            + "menos de 20 s). Args: texto (a frase) ou gerar (cumprimento | assunto | despedida: a IA cria a frase com a "
            + "memória da pessoa), pessoa (para quem), assunto (dica para gerar). Falha se o anti-spam segurou a fala.",
            Guard("falar", SpeakAsync));
        plans.RegisterSkill(
            "gesto",
            "Gesto do avatar por alguns segundos. Args: nome (acenar | aplaudir | apontar | comemorar | dançar) ou numero "
            + "(VRCEmote), ou parametro + valor (um parâmetro do avatar); segundos (padrão 3).",
            Guard("gesto", GestureAsync));
        plans.RegisterSkill(
            "esperar",
            "Espera. Args: segundos (padrão 5, até 180), ate (resposta = até a pessoa falar com ele; gente = até aparecer "
            + "alguém), pessoa. Com ate=resposta, falha se a pessoa não responder no tempo (sem resposta) ou se sair.",
            Guard("esperar", WaitAsync));
        plans.RegisterSkill(
            "descansar",
            "Descansa parado e quieto por um tempo (o AFK dele). Args: segundos (padrão 60, de 10 a 900). Acorda se alguém "
            + "falar com ele.",
            Guard("descansar", RestAsync));

        plans.RegisterCondition("gente_perto", (_, _) => Social.AnyoneAvailable(DateTimeOffset.UtcNow));
        plans.RegisterCondition("sozinho", (_, _) => !Social.AnyonePresent(DateTimeOffset.UtcNow));
        plans.RegisterCondition("pessoa_na_frente", (_, _) =>
            Vision.Recent(Settings.Current.VisionInterval * 2) is { } seen && seen.Sight.Pessoas > 0
            && (seen.Sight.GentePerto || seen.Sight.OndeGente == Lado.Frente));
        plans.RegisterCondition("parede_na_frente", (_, _) =>
            Vision.Recent(Settings.Current.VisionInterval * 2) is { Sight.Obstaculo: true });
        plans.RegisterCondition("falei_ha_pouco", (_, arg) =>
            Chatbox.SpokeWithin(TimeSpan.FromSeconds(Seconds(arg, 20))));
        plans.RegisterCondition("perto", (_, arg) => Social.IsPresent(Person(arg), DateTimeOffset.UtcNow));
        plans.RegisterCondition("respondeu", (_, arg) =>
            !Social.IsSomeone(Person(arg)) // "alguém" (sem nome) nunca falou: quem fala tem nome
            && Social.HeardSince(Person(arg), DateTimeOffset.UtcNow - TimeSpan.FromSeconds(60)));
        plans.RegisterCondition("cansado", (_, _) => Utility.RestUrgency(Director.ActiveMinutes) >= 0.7);
        plans.RegisterCondition("visao", (c, _) => Vision.Enabled(c));
        ctx.Log.Info($"planos: {plans.Skills.Count} habilidades registradas; receitas: "
            + $"{string.Join(", ", plans.Recipes.Select(r => r.Error is null ? r.Name : $"{r.Name} (INVÁLIDA: {r.Error})"))}.");
    }

    // ─── habilidades ────────────────────────────────────────────────────────────────────────────

    private static async Task<SkillResult> WalkAsync(ISkillContext s, ActionArgs args, CancellationToken ct)
    {
        var ctx = s.Ctx;
        if (!Body.CanWalk(ctx))
        {
            return SkillResult.Fail("este jogo não deixa andar (sem player.movement)");
        }

        var steps = Arg.Int(args, "passos", 2, 1, 8);
        var check = Arg.Bool(args, "checar", true);
        var run = Arg.Bool(args, "correr", false);
        var walked = 0;
        var blocked = 0;
        var blind = true;
        try
        {
            for (var i = 0; i < steps; i++)
            {
                if (check && i % 2 == 0)
                {
                    var seen = await WithHeartbeatAsync(s, "olhando antes de andar", () => Vision.LookAsync(ctx, "andar", false, ct), ct);
                    if (seen is not null)
                    {
                        blind = false;
                        if (seen.Sight.Obstaculo)
                        {
                            return walked == 0
                                ? SkillResult.Fail("parede ou obstáculo à frente (visão)")
                                : SkillResult.Ok($"andou {walked} passo(s) e parou: obstáculo à frente", Walked(walked));
                        }

                        if (seen.Sight.GentePerto && seen.Sight.OndeGente == Lado.Frente)
                        {
                            return SkillResult.Ok($"andou {walked} passo(s) e parou: gente bem na frente", Walked(walked));
                        }
                    }
                }

                s.Report($"andando: passo {i + 1} de {steps}", (double)i / steps);
                var outcome = await Body.StepAsync(ctx, run, ct);
                walked++;
                blocked = outcome == StepOutcome.Blocked ? blocked + 1 : 0;
                if (blocked >= 2)
                {
                    return SkillResult.Fail($"não sai do lugar (velocidade perto de 0 em {blocked} passos): parede ou obstáculo", Walked(walked));
                }
            }
        }
        finally
        {
            await Body.StopAsync(ctx);
        }

        return SkillResult.Ok($"andou {walked} passo(s){(blind ? " às cegas" : string.Empty)}", Walked(walked));
    }

    private static async Task<SkillResult> TurnAsync(ISkillContext s, ActionArgs args, CancellationToken ct)
    {
        var ctx = s.Ctx;
        if (!Body.CanTurn(ctx))
        {
            return SkillResult.Ok("este jogo não deixa virar (sem player.look): segue como está");
        }

        var target = Arg.Text(args, "para")?.ToLowerInvariant();
        double degrees;
        string why;
        switch (target)
        {
            case "interessante" or "gente" or "pessoa":
                var lookingFor = target == "interessante" ? "um lugar interessante" : "gente";
                var seen = await WithHeartbeatAsync(s, $"olhando, procurando {lookingFor}", () => Vision.LookAsync(ctx, "virar", false, ct), ct);
                if (seen is null && target != "interessante")
                {
                    // Sem visão não dá para saber onde a pessoa está: girar a esmo seria dar as costas a ela.
                    return SkillResult.Ok("sem visão: não sei onde está a pessoa; fica como está");
                }

                var side = seen is null ? Lado.Nenhum : target == "interessante" ? seen.Sight.Interessante : seen.Sight.OndeGente;
                if (seen is not null && target != "interessante" && seen.Sight.Pessoas == 0)
                {
                    // Ninguém à vista: dá uma olhada para um lado (o próximo olhar confere).
                    side = Random.Shared.Next(2) == 0 ? Lado.Esquerda : Lado.Direita;
                }

                if (side == Lado.Frente)
                {
                    return SkillResult.Ok(target == "interessante" ? "o interessante está à frente" : "a gente está à frente");
                }

                degrees = side switch
                {
                    Lado.Esquerda => -60,
                    Lado.Direita => 60,
                    Lado.Atras => 180,
                    _ => (Random.Shared.Next(2) == 0 ? -1 : 1) * Random.Shared.Next(45, 136), // sem visão: um lado qualquer
                };
                why = seen is null ? "sem visão: um lado qualquer" : $"{Vision.Side(side)} ({lookingFor})";
                break;
            case "esquerda":
                degrees = -90;
                why = "para a esquerda";
                break;
            case "direita":
                degrees = 90;
                why = "para a direita";
                break;
            case "atras" or "atrás":
                degrees = 180;
                why = "para trás";
                break;
            default:
                degrees = Math.Clamp(Arg.Number(args, "graus", 90), -180, 180);
                why = $"{degrees:0}°";
                break;
        }

        s.Report($"virando {why}");
        var turned = await Body.TurnAsync(ctx, degrees, ct);
        return SkillResult.Ok(turned ? $"virou {why}" : "não virou (o jogo recusou o giro)");
    }

    private static async Task<SkillResult> JumpAsync(ISkillContext s, ActionArgs args, CancellationToken ct)
    {
        var ctx = s.Ctx;
        if (!Body.CanJump(ctx))
        {
            return SkillResult.Ok("este jogo não deixa pular (sem player.jump)");
        }

        var times = Arg.Int(args, "vezes", 1, 1, 3);
        for (var i = 0; i < times; i++)
        {
            s.Report($"pulando ({i + 1}/{times})");
            await Body.JumpAsync(ctx, ct);
            await Task.Delay(TimeSpan.FromMilliseconds(700), ct);
        }

        return SkillResult.Ok($"pulou {times}×");
    }

    private static async Task<SkillResult> SpeakAsync(ISkillContext s, ActionArgs args, CancellationToken ct)
    {
        var ctx = s.Ctx;
        var person = Arg.Text(args, "pessoa");
        var text = Arg.Text(args, "texto");
        var kind = SpeechKind.Proactive;
        if (text is null)
        {
            var generate = Arg.Text(args, "gerar")?.ToLowerInvariant() ?? Lines.Topic;
            if (generate == "resposta")
            {
                kind = SpeechKind.Reply;
                generate = Lines.Topic;
            }

            text = await WithHeartbeatAsync(
                s,
                "pensando no que dizer",
                () => Lines.ComposeAsync(ctx, generate, person, Arg.Text(args, "assunto"), ct),
                ct);
        }

        var sent = await WithHeartbeatAsync(s, "esperando a vez no chatbox", () => Chatbox.SayAsync(text, kind, ct), ct);
        if (!sent)
        {
            return SkillResult.Fail("o anti-spam segurou a fala (falou há pouco, repetida ou o chatbox está cheio)");
        }

        var now = DateTimeOffset.UtcNow;
        Social.SpokeTo(person, now, greeting: true);
        People.Said(ctx, person, text);
        return SkillResult.Ok($"disse: {text}");
    }

    private static async Task<SkillResult> GestureAsync(ISkillContext s, ActionArgs args, CancellationToken ct)
    {
        var ctx = s.Ctx;
        if (!Body.CanGesture(ctx))
        {
            return SkillResult.Ok("sem entity.parameters: gesto pulado");
        }

        var seconds = TimeSpan.FromSeconds(Math.Clamp(Arg.Number(args, "segundos", 3), 1, 10));
        if (Arg.Text(args, "parametro") is { } parameter)
        {
            if (!Avatar.HasParameter(parameter))
            {
                return SkillResult.Fail($"o avatar não tem o parâmetro gravável \"{parameter}\"");
            }

            var value = Arg.ParameterValue(Arg.Text(args, "valor"));
            s.Report($"{parameter} = {value}");
            await Body.PulseParameterAsync(ctx, parameter, value, seconds, ct);
            return SkillResult.Ok($"{parameter} = {value} por {seconds.TotalSeconds:0} s");
        }

        var emote = Body.ParseEmote(Arg.Text(args, "nome")) ?? Body.ParseEmote(Arg.Text(args, "numero")) ?? 1;
        s.Report($"gesto: {Body.EmoteName(emote)}");
        await Body.EmoteAsync(ctx, emote, seconds, ct);
        return SkillResult.Ok($"gesto: {Body.EmoteName(emote)}");
    }

    private static async Task<SkillResult> WaitAsync(ISkillContext s, ActionArgs args, CancellationToken ct)
    {
        var total = TimeSpan.FromSeconds(Math.Clamp(Arg.Number(args, "segundos", 5), 1, 180));
        var until = Arg.Text(args, "ate")?.ToLowerInvariant() ?? string.Empty;
        var person = Arg.Text(args, "pessoa");
        var who = People.IsReal(person) ? Social.Clean(person) : "ninguém";
        var started = DateTimeOffset.UtcNow;
        while (true)
        {
            var now = DateTimeOffset.UtcNow;
            var elapsed = now - started;
            if (until == "resposta")
            {
                if (Social.HeardSince(person, started))
                {
                    return SkillResult.Ok($"{(People.IsReal(person) ? who : "alguém")} respondeu");
                }

                if (People.IsReal(person) && !Social.IsPresent(person, now))
                {
                    return SkillResult.Fail($"{who} saiu (não está mais por perto)");
                }
            }
            else if (until == "gente" && Social.AnyoneAvailable(now))
            {
                return SkillResult.Ok("chegou gente");
            }

            if (elapsed >= total)
            {
                break;
            }

            s.Report($"esperando{(until.Length > 0 ? $" ({until})" : string.Empty)}: {elapsed.TotalSeconds:0}/{total.TotalSeconds:0} s", elapsed / total);
            await Task.Delay(TimeSpan.FromSeconds(1), ct);
        }

        return until switch
        {
            "resposta" => SkillResult.Fail($"sem resposta de {(People.IsReal(person) ? who : "ninguém")} em {total.TotalSeconds:0} s (está ignorando? dar espaço)"),
            "gente" => SkillResult.Fail($"ninguém apareceu em {total.TotalSeconds:0} s"),
            _ => SkillResult.Ok($"esperou {total.TotalSeconds:0} s"),
        };
    }

    private static async Task<SkillResult> RestAsync(ISkillContext s, ActionArgs args, CancellationToken ct)
    {
        var ctx = s.Ctx;
        var total = TimeSpan.FromSeconds(Math.Clamp(Arg.Number(args, "segundos", 60), 10, 900));
        var started = DateTimeOffset.UtcNow;
        Director.SetResting(true);
        await Body.StopAsync(ctx);
        try
        {
            while (DateTimeOffset.UtcNow - started < total)
            {
                if (Social.HeardSince(null, started))
                {
                    var rested = (DateTimeOffset.UtcNow - started).TotalSeconds;
                    Director.Rested(rested);
                    return SkillResult.Ok($"acordou depois de {rested:0} s: alguém falou comigo");
                }

                var elapsed = DateTimeOffset.UtcNow - started;
                s.Report($"descansando: {elapsed.TotalSeconds:0}/{total.TotalSeconds:0} s", elapsed / total);
                await Task.Delay(TimeSpan.FromSeconds(1), ct);
            }
        }
        finally
        {
            Director.SetResting(false);
        }

        Director.Rested(total.TotalSeconds);
        return SkillResult.Ok($"descansou {total.TotalSeconds:0} s");
    }

    // ─── ajudantes ──────────────────────────────────────────────────────────────────────────────

    /// <summary>Erro do jogo ou da IA vira falha com o motivo (o cancelamento passa: é o runner que cancela).</summary>
    private static Func<ISkillContext, ActionArgs, CancellationToken, Task<SkillResult>> Guard(
        string name,
        Func<ISkillContext, ActionArgs, CancellationToken, Task<SkillResult>> run) =>
        async (s, args, ct) =>
        {
            try
            {
                return await run(s, args, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (ex is not ModBridgeException and not AiException and not ObjectDisposedException)
                {
                    s.Ctx.Log.Warn($"habilidade {name}: {ex.GetType().Name}: {ex.Message}");
                }

                return SkillResult.Fail($"{name}: {ex.Message}");
            }
        };

    /// <summary>Espera um trabalho demorado (IA, visão, fila do chatbox) informando o andamento a cada 4 s.</summary>
    private static async Task<T> WithHeartbeatAsync<T>(ISkillContext s, string detail, Func<Task<T>> work, CancellationToken ct)
    {
        var task = work();
        while (!task.IsCompleted)
        {
            s.Report(detail);
            try
            {
                await task.WaitAsync(TimeSpan.FromSeconds(4), ct);
            }
            catch (TimeoutException)
            {
                // ainda trabalhando: informa de novo
            }
        }

        return await task;
    }

    private static IReadOnlyDictionary<string, object?> Walked(int steps) =>
        new Dictionary<string, object?>(StringComparer.Ordinal) { ["passos"] = steps };

    private static string? Person(string? arg) => Arg.IsPlaceholder(arg) ? null : arg;

    private static double Seconds(string? arg, double fallback) =>
        double.TryParse(arg, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value) && value > 0
            ? value
            : fallback;
}
