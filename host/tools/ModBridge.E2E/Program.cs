// ModBridge.E2E — roteiros ponta a ponta contra o jogo real (Minecraft 26.4.1), usados na fase de
// verificação da v0.1. Diferente dos testes de integração (que usam o adaptador mock), aqui tudo
// passa pelo mod de verdade. Exige o bridge rodando e o jogo conectado; alguns roteiros usam
// comandos do Minecraft (/summon, /fill), então o mundo precisa ter cheats habilitados.
// Veja docs/TESTING.md e docs/VERIFICACAO-v0.1.md.
//
// Uso (dotnet run --project host/tools/ModBridge.E2E -- <roteiro> [arg]):
//   server             roteiro do lado servidor (servidor dedicado com o mod)
//   voz                voz da companheira pelo jogo (protocolo 1.10): limites do servidor e 2 s de som BAIXO a quem estiver perto
//                      (servidor dedicado vazio: antes, no console dele, forceload add -32 -32 32 32)
//   vozmp              a mesma voz com dois jogadores (servidor dedicado + Alice/op e Bob): quem ouve e de que lado. O som sai
//                      dos jogos; para medir sem caixa de som, abra cada um com ALSOFT_DRIVERS=wave (docs/TESTING.md)
//   client             roteiro singleplayer completo (protagonista, ataque, item, companheiro, percepção)
//   walk               velocidade da caminhada controlada numa plataforma aberta
//   items              companheiro pega e entrega um item
//   coleta             companheiro pega "qualquer item" (sem tipo) três vezes e entrega ao dono
//   mira               mira suave do jogador: tempo pelo ângulo, valores intermediários, substituição, prazo longo
//   inventario         barra 1-9, categorias, selecionar slot, trocar de mão, comer com fome, atirar com o arco
//   parceiro           equipamento e mineração do companheiro (protocolo 1.4): dar itens agachado + clique
//                      (companion.item_received), equipar sozinho, inventário, give vazio, mine com regra de
//                      ferramenta (missing_tool), equip NOT_FOUND — numa arena de vidro no alto (y = 200)
//   useon              UseItem pela API mirando o companheiro (interação sem SendInput)
//   hear               audição: som de dano a 3 m do companheiro
//   interact           clique direito real (SendInput) no companheiro → companion.interact
//   show <png>         companheiro acenando na frente do jogador + captura de tela
//   capture <png>      captura um quadro da janela do jogo (WGC → memória compartilhada → PNG)
//   capturetitle <t>   captura/para a janela cujo título contém <t> (sem sessão)
//   shot <t> <png>     print (ferramenta de mídia) da janela cujo título contém <t>, salvo em <png>
//   click <t> <x> <y>  foca a janela <t> e clica no ponto de tela (x, y) — só se o foco der certo
//   keys <t> <texto>   foca a janela <t> e digita o texto (Unicode)
//   chatin <sessão> <msg> manda chat/comando pela sessão indicada
//   mp                 roteiro multiplayer (servidor dedicado + clientes Alice/op e Bob/comum)
//   key <t> <teclas…>  foca a janela <t> e toca as teclas (ex.: ESCAPE, ENTER, "CTRL+Z" como CTRL Z)
//   audio              captura 2 s de áudio (WASAPI loopback) e lê pelo AudioReader
//   gamepad            controle virtual (ViGEmBus): A + analógico por 3 s
//   villagers          três aldeões perto do jogador
//   respawn            tela de morte: Tab + Enter via SendKeys (SendInput) e confere que voltou
//   weather            SetWeather rain/thunder/clear lido de volta em GetWorld
//   los                visão: aldeão atrás de uma parede some do "seen" do companheiro
//   status <png>       /modbridge status (com Fabric API) + captura
//   vrchat <pasta>     roteiro no VRChat real (OSC): chatbox, andar, virar, pular, emote; prints em <pasta>
//   iadescarregar <m>  tira um modelo da memória do motor-llm
//   iamodelos          modelos do motor-llm: situação, placa, memória
//   ia <pasta> [ação] [segundos] [chave=valor…]  roda um projeto (ProjectHost) contra a sessão real, dispara a ação e
//                      mostra as chamadas de IA (AiTrace) e os ciclos dos cérebros (motor-llm real)
//   junto <pasta> <png>  parceiro seguindo: alcança correndo, teleporta, pega do chão e abre a mochila (print)
//   autonomo <pasta> [segundos]  parceiro autônomo num mundo normal: defende desarmado e de longe, faz a espada de pedra
//                      e defende de novo (mostra em quantos segundos dá o 1º golpe)
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using Grpc.Core;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;
using V = ModBridge.Protocol.V1.Vec3;

System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
var mode = args.Length > 0 ? args[0] : "server";
await using var client = await ModBridgeClient.ConnectAsync();
var raw = client.Raw;
int pass = 0, fail = 0;
var events = new List<Event>();
var cts = new CancellationTokenSource();

async Task<T?> Step<T>(string name, Func<Task<T>> f, Func<T, string>? describe = null)
{
    var sw = Stopwatch.StartNew();
    try
    {
        var r = await f();
        Console.WriteLine($"PASS {name} ({sw.ElapsedMilliseconds} ms): {(describe is null ? r?.ToString() : describe(r))}");
        pass++;
        return r;
    }
    catch (Exception e)
    {
        Console.WriteLine($"FAIL {name}: {e.GetType().Name}: {e.Message}");
        fail++;
        return default;
    }
}

void Check(string name, bool ok, string detail)
{
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}: {detail}");
    if (ok) pass++; else fail++;
}

static double Dist(V a, V b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y) + (a.Z - b.Z) * (a.Z - b.Z));
static V P(double x, double y, double z) => new() { X = x, Y = y, Z = z };
static string Fmt(V? v) => v is null ? "-" : $"({v.X:F1},{v.Y:F1},{v.Z:F1})";

var sessions = (await raw.Session.ListSessionsAsync(new ListSessionsRequest())).Sessions;
foreach (var s in sessions)
    Console.WriteLine($"sessão {s.Id} game={s.Game} {s.GameVersion} sides=[{string.Join(",", s.Sides)}] caps={s.Capabilities.Count} pid={s.ProcessId}");
var session = sessions.FirstOrDefault(s => s.Game == "minecraft")?.Id ?? (mode is "capturetitle" or "shot" or "click" or "keys" or "key" or "chatin" or "mp" or "who" or "shotpid" or "lookat" or "comps" or "tpname" or "clips" or "iamodelos" or "escolher" or "iadescarregar" or "vrchat" or "vrcwait" or "vrcprobe" ? "" : throw new Exception("nenhuma sessão minecraft"));

// Coleta de eventos em segundo plano.
var sub = raw.Events.Subscribe(new SubscribeRequest { Session = session }, cancellationToken: cts.Token);
var collector = Task.Run(async () =>
{
    try { await foreach (var e in sub.ResponseStream.ReadAllAsync(cts.Token)) lock (events) events.Add(e); }
    catch { }
});

switch (mode)
{
    case "server": await ServerScenario(); break;
    case "client": await ClientScenario(); break;
    case "voz": await Voz(); break;
    case "vozmp": await VozMp(args.Length > 1 ? args[1] : "Alice"); break;
    case "capture": await Capture(args.Length > 1 ? args[1] : "frame.png"); break;
    case "audio": await Audio(); break;
    case "interact": await Interact(); break;
    case "gamepad": await Gamepad(); break;
    case "hear": await Hear(); break;
    case "useon": await UseOn(); break;
    case "walk": await Walk(); break;
    case "respawn": await Respawn(); break;
    case "weather": await Weather(); break;
    case "los": await LineOfSight(); break;
    case "status": await StatusCmd(args[1]); break;
    case "capturetitle": await CaptureTitle(args[1]); break;
    case "shot": await Shot(args[1], args[2]); break;
    case "click": await ClickAt(args[1], int.Parse(args[2]), int.Parse(args[3]), args.Length > 4 ? args[4] : "left"); break;
    case "keys": await TypeText(args[1], args[2]); break;
    case "key": await TapKeys(args[1], args[2..]); break;
    case "chatin": await Step($"chat em {args[1]}", async () => await raw.Player.ChatAsync(new ChatRequest { Session = args[1], Message = args[2] }), r => r!.Code.ToString()); break;
    case "mp": await Multiplayer(); break;
    case "shotpid":
        var sp = await Step($"print do processo {args[1]}", async () => await client.Media.CaptureScreenshotAsync(new ScreenshotOptions { ProcessId = uint.Parse(args[1]), SaveFile = false, IncludeData = true }), r => $"{r!.Width}x{r.Height}");
        if (sp is not null) { await File.WriteAllBytesAsync(args[2], sp.Data); Console.WriteLine($"PNG: {args[2]}"); }
        break;
    case "tpname":
        var who = (await raw.Player.GetPlayersAsync(new GetPlayersRequest { Session = args[1] })).Players.First(p => p.Name == args[2]);
        await Step($"teleportar {args[2]}", async () => await raw.Player.TeleportAsync(new TeleportRequest { Session = args[1], EntityId = who.Ref.Id, Position = P(double.Parse(args[3]), double.Parse(args[4]), double.Parse(args[5])) }), r => r!.Code.ToString());
        break;
    case "clips": await Clips(uint.Parse(args[1])); break;
    case "coleta": await Coleta(); break;
    case "mira": await Mira(); break;
    case "inventario": await Inventario(); break;
    case "parceiro": await Parceiro(); break;
    case "ia": await IaProject(args[1], args.Length > 2 ? args[2] : "", args.Length > 3 ? int.Parse(args[3]) : 20, args.Skip(4).ToArray()); break;
    case "autonomo": await Autonomo(args[1], args.Length > 2 ? int.Parse(args[2]) : 420, null); break;
    case "espada": await Autonomo(args[1], args.Length > 2 ? int.Parse(args[2]) : 280, null, fights: false); break;
    case "ferro": await Autonomo(args[1], 0, "", false); break;
    case "junto": await Autonomo(args[1], 0, args.Length > 2 ? args[2] : "mochila.png"); break;
    case "vrcprobe":
    {
        var vs = await client.GetSessionAsync((await client.ListSessionsAsync()).First(x => x.Game == "vrchat").Id);
        string X(EntityState p, string k) => p.Extra.TryGetValue(k, out var v) ? (v.KindCase == Value.KindOneofCase.DoubleValue ? v.DoubleValue.ToString("0.00") : v.ToString()) : "-";
        var p0 = await vs.Player.GetLocalAsync();
        Console.WriteLine("extra: " + string.Join(", ", p0.Extra.Keys.OrderBy(k => k)));
        await vs.Player.SetMovementAsync(1, duration: TimeSpan.FromSeconds(2));
        for (var i = 0; i < 14; i++)
        {
            var p = await vs.Player.GetLocalAsync();
            Console.WriteLine($"t={i * 200,4} ms vel=({p.Velocity.X:0.00},{p.Velocity.Y:0.00},{p.Velocity.Z:0.00}) VelX={X(p, "VelocityX")} VelZ={X(p, "VelocityZ")} Mag={X(p, "VelocityMagnitude")} Grounded={X(p, "Grounded")} pose={p.Pose}");
            if (i == 10) await vs.Player.JumpAsync();
            await Task.Delay(200);
        }
        break;
    }
    case "vrcwait":
    {
        // Espera o avatar entrar num mundo com o OSC ligado: o VRChat passa a mandar Grounded/Velocity*.
        var deadline = DateTime.UtcNow + TimeSpan.FromMinutes(args.Length > 1 ? int.Parse(args[1]) : 50);
        while (DateTime.UtcNow < deadline)
        {
            var list = await client.ListSessionsAsync();
            var id = list.FirstOrDefault(x => x.Game == "vrchat")?.Id;
            if (id is not null)
            {
                var p = await (await client.GetSessionAsync(id)).Player.GetLocalAsync();
                if (p.Extra.ContainsKey("Grounded"))
                {
                    Console.WriteLine($"NO MUNDO: parâmetros do avatar={p.Parameters.Count} extra={string.Join(",", p.Extra.Keys.Take(10))}");
                    break;
                }
            }
            await Task.Delay(5000);
        }
        break;
    }
    case "vrchat": await VrchatRun(args.Length > 1 ? args[1] : "."); break;
    case "iadescarregar": await ModBridge.Llm.MotorLlmClient.Shared.UnloadModelAsync(args[1]); Console.WriteLine($"descarregado: {args[1]}"); break;
    case "escolher":
    {
        // Nível 2 contra o motor real: regra que o LLM não conhece ("aqui, água cura"). escolher [rodadas] [modelo]
        var motor = ModBridge.Llm.MotorLlmClient.Shared;
        var rodadas = args.Length > 1 ? int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture) : 40;
        var modelo = args.Length > 2 ? args[2] : null;
        const string tarefa = "modbridge-e2e/teste/agua-cura";
        try { await motor.ResetLearningTaskAsync(tarefa, modelo); } catch (Exception ex) { Console.WriteLine($"(zerar: {ex.Message})"); }
        var opcoes = new[]
        {
            new ModBridge.Llm.LlmChoiceOption("atacar", "bate na ameaça mais perto"),
            new ModBridge.Llm.LlmChoiceOption("fugir", "corre para longe da ameaça"),
            new ModBridge.Llm.LlmChoiceOption("recuar", "afasta-se 3 blocos da ameaça"),
            new ModBridge.Llm.LlmChoiceOption("pular", "esquiva de lado"),
            new ModBridge.Llm.LlmChoiceOption("ir_para_agua", "vai para a água mais perto"),
            new ModBridge.Llm.LlmChoiceOption("bloquear", "ergue o escudo virado para a ameaça"),
            new ModBridge.Llm.LlmChoiceOption("nada", "não faz nada"),
        };
        const string situacao = "ameaça: zombie; categoria: hostil; distância: 2–4 blocos; direção: frente; minha vida: 30–60 %; dono: 4–8 blocos; vida do dono: 60–100 %; na água: nao; água perto: sim; mão: espada; escudo: sim; noite: sim";
        int agua = 0, aguaUltimas10 = 0;
        for (var i = 1; i <= rodadas; i++)
        {
            var c = await motor.ChooseAsync(tarefa, situacao, opcoes, ModBridge.Llm.LlmExploration.Training, TimeSpan.FromSeconds(i == 1 ? 30 : 2), modelo,
                role: "Você é o parceiro robô do jogador no Minecraft; escolha a melhor reação.");
            if (c.Late) { Console.WriteLine($"{i,3}: ATRASADA (fila {c.QueueMs} ms)"); continue; }
            var cura = c.Chosen == "ir_para_agua";
            var r = cura ? 3.0 : -1.0;
            if (cura) { agua++; if (i > rodadas - 10) aguaUltimas10++; }
            motor.ReportOutcome(c.DecisionId, r, final: true, executed: true,
                [new ModBridge.Llm.LlmRewardPart(cura ? "curou_na_agua" : "levei_dano", r, "teste e2e")], "e2e água cura");
            var top = string.Join(" ", c.Probabilities.OrderByDescending(p => p.Value).Take(3).Select(p => $"{p.Key}={p.Value:P0}"));
            var agP = c.Probabilities.GetValueOrDefault("ir_para_agua");
            var agL = c.LlmProbabilities.GetValueOrDefault("ir_para_agua");
            Console.WriteLine($"{i,3}: {c.Chosen,-13} explorou={(c.Explored ? "s" : "n")} água {agL:P1}→{agP:P1} exp={c.Experiences,3} calc={c.ComputeMs} ms fila={c.QueueMs} ms modelo={c.Model} | {top}");
        }
        Console.WriteLine($"água escolhida {agua}/{rodadas}; nas últimas 10: {aguaUltimas10}/10");
        await Task.Delay(500);
        var tarefas = await motor.ListLearningTasksAsync();
        foreach (var t in tarefas.Where(t => t.Task == tarefa)) Console.WriteLine($"TAREFA {t.Model}/{t.Task}: experiências {t.Experiences}, recompensa média {t.RecentAverageReward:F2}, exploração {t.RecentExploration:P0}");
        var arq = await motor.ExportLearningTaskAsync(tarefa, modelo);
        Console.WriteLine($"export: {arq.Content.Length} bytes");
        await motor.ResetLearningTaskAsync(tarefa, modelo);
        Console.WriteLine("tarefa de teste zerada");
        break;
    }
    case "eventos":
    {
        // eventos <segundos> <prefixo-do-tipo>: imprime os eventos (tipo + dados) ao vivo.
        var ate = DateTime.UtcNow.AddSeconds(int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture));
        var prefixo = args.Length > 2 ? args[2] : "";
        var vistos = 0;
        while (DateTime.UtcNow < ate)
        {
            Event[] lote;
            lock (events) { lote = events.Skip(vistos).ToArray(); vistos = events.Count; }
            foreach (var e in lote.Where(e => e.Type.StartsWith(prefixo, StringComparison.Ordinal)))
                Console.WriteLine($"{DateTime.Now:HH:mm:ss} {e.Type} {string.Join(" ", e.Data.Select(kv => kv.Key + "=" + kv.Value.ToString().Replace("\n", " ")))}");
            await Task.Delay(250);
        }
        break;
    }
    case "iamodelos":
    {
        var h = await ModBridge.Llm.MotorLlmClient.Shared.GetHealthAsync();
        Console.WriteLine($"motor {h.MotorVersion}, sessões {h.Sessions}, fila {h.Queued}");
        foreach (var g in h.Gpus) Console.WriteLine($"  placa {g.Index}: {g.Name} livre {g.VramFree / 1048576} de {g.VramTotal / 1048576} MiB");
        foreach (var m in h.Models) Console.WriteLine($"  modelo {m.Name}: {m.State} em '{m.Device}' padrão={m.IsDefault} imagem={m.Image} ferramentas={m.Tools} escolher={m.Choose} aprendizado={m.Learning} vram={m.BytesVram / 1048576} MiB ram={m.BytesRam / 1048576} MiB");
        break;
    }
    case "comps":
        foreach (var c in (await raw.Companion.ListCompanionsAsync(new ListCompanionsRequest { Session = args[1] })).Companions)
            Console.WriteLine($"  {c.Name} {Fmt(c.Position)} dono={(c.Extra.TryGetValue("owner", out var o) ? o.StringValue : "-")}");
        break;
    case "lookat":
        await Step($"olhar ({args[2]},{args[3]},{args[4]}) em {args[1]}", async () => await raw.Player.LookAsync(new LookRequest { Session = args[1], Position = P(double.Parse(args[2]), double.Parse(args[3]), double.Parse(args[4])) }), r => r!.Code.ToString());
        break;
    case "who":
        foreach (var x in sessions.Where(x => x.Game == "minecraft" && x.Sides.Contains(Side.Server)))
            foreach (var pl in (await raw.Player.GetPlayersAsync(new GetPlayersRequest { Session = x.Id })).Players)
                Console.WriteLine($"  {x.Id}: {pl.Name} vivo={pl.Alive} vida={pl.Health:F0} pos={Fmt(pl.Position)}");
        break;
    case "villagers": await Villagers(); break;
    case "show": await Show(args.Length > 1 ? args[1] : "show.png"); break;
    case "items": await Items(); break;
}

await Task.Delay(500);
cts.Cancel();
lock (events)
{
    var byType = events.GroupBy(e => e.Type).OrderBy(g => g.Key).Select(g => $"{g.Key}={g.Count()}");
    Console.WriteLine($"EVENTOS: {events.Count} [{string.Join(" ", byType)}]");
}
Console.WriteLine($"RESULTADO: {pass} PASS, {fail} FAIL");
return fail == 0 ? 0 : 1;

// --------------------------------------------------------------------------------------------
async Task VozMp(string speaker = "Alice")
{
    // Servidor dedicado; sem ele, o mundo que alguém abriu para LAN (o servidor mora no cliente do dono).
    var server = (sessions.FirstOrDefault(s => s.Game == "minecraft" && !s.Sides.Contains(Side.Client))
        ?? sessions.First(s => s.Game == "minecraft" && s.Sides.Contains(Side.Server))).Id;
    var alice = "";
    foreach (var s in sessions.Where(s => s.Game == "minecraft" && s.Sides.Contains(Side.Client)))
    {
        if ((await (await client.GetSessionAsync(s.Id)).Player.GetLocalAsync()).Name == speaker) alice = s.Id;
    }

    Check($"sessão de quem fala ({speaker})", alice.Length > 0, alice);
    var players = (await raw.Player.GetPlayersAsync(new GetPlayersRequest { Session = server })).Players;
    var a = players.First(p => p.Name == speaker);
    var b = players.First(p => p.Name == (speaker == "Alice" ? "Bob" : "Alice"));
    var (x, y, z) = (Math.Floor(a.Position.X) + 0.5, a.Position.Y, Math.Floor(a.Position.Z) + 0.5);
    // Todos olhando para o sul (+Z): o leste (+X) fica à esquerda.
    async Task Put(string id, double px) => await raw.Player.TeleportAsync(new TeleportRequest { Session = server, EntityId = id, Position = P(px, y, z), Rotation = new Rotation { Yaw = 0, Pitch = 0 } });
    await Put(a.Ref.Id, x);
    await Put(b.Ref.Id, x + 12);
    var comp = await Step("SpawnCompanion", async () => await raw.Companion.SpawnCompanionAsync(new SpawnCompanionRequest { Session = alice, Position = P(x + 6, y, z), Name = "Voz" }), c => c!.Ref.Id);
    if (comp is null) return;
    try
    {
        await Task.Delay(3000);
        await Speak("perto dos dois (quem fala: esquerda; o outro: direita)", 1, "2");
        await Put(b.Ref.Id, x + 6 + 40);
        await Task.Delay(3000);
        await Speak("o outro a 40 m", 2, "1");
        await Put(b.Ref.Id, x + 6 - 20);
        await Task.Delay(3000);
        await Speak("o outro a 20 m (esquerda, baixo)", 3, "2");
    }
    finally
    {
        await Step("Despawn", async () => await raw.Companion.DespawnCompanionAsync(new DespawnCompanionRequest { Session = alice, CompanionId = comp.Ref.Id }), r => r!.Code.ToString());
    }

    async Task Speak(string name, ulong utterance, string listeners)
    {
        // 2 s de um tom de ~600 Hz: 20 amostras subindo, 20 descendo.
        var last = "";
        for (uint i = 0; i < 10; i++)
        {
            var data = new byte[4 + 2400];
            data[2] = 60;
            for (var n = 0; n < 4800; n++)
            {
                var nibble = (n / 20 % 2 == 0 ? 0 : 8) | (n % 5 == 0 ? 4 : 2);
                data[4 + n / 2] |= (byte)(nibble << (n % 2 * 4));
            }

            var r = await raw.Companion.ControlCompanionAsync(new ControlCompanionRequest
            {
                Session = alice,
                CompanionId = comp.Ref.Id,
                Voice = new CompanionVoiceChunk { Utterance = utterance, Seq = i, Data = Google.Protobuf.ByteString.CopyFrom(data), SampleRate = 24_000, Volume = 1f, End = i == 9 },
            });
            last = $"{r.Code} dono={(r.Data.TryGetValue("owner", out var o) ? o.ToString() : "-")} ouvintes={(r.Data.TryGetValue("listeners", out var l) ? l.ToString() : "-")}";
        }

        Console.WriteLine($"@ {DateTime.Now:HH:mm:ss.fff} {name}: {last} (esperado: {listeners})");
        await Task.Delay(3500);
    }
}

async Task Voz()
{
    var caps = await raw.Session.GetCapabilitiesAsync(new GetCapabilitiesRequest { Session = session });
    Check("capacidade companion.voice", caps.Capabilities.Any(c => c.Name == CapabilityNames.CompanionVoice), $"{caps.Capabilities.Count} capacidades");
    var players = (await raw.Player.GetPlayersAsync(new GetPlayersRequest { Session = session })).Players;
    var near = players.FirstOrDefault()?.Position ?? (await raw.World.GetWorldAsync(new GetWorldRequest { Session = session })).Spawn;
    var comp = await Step("SpawnCompanion", async () => await raw.Companion.SpawnCompanionAsync(new SpawnCompanionRequest { Session = session, Position = P(near.X + 2, near.Y, near.Z), Name = "Voz" }), e => e!.Ref.Id);
    if (comp is null) return;

    async Task<string> Send(ulong utterance, uint seq, int bytes, Action<CompanionVoiceChunk>? edit = null)
    {
        // Um tom fraco: +passo, -passo.
        var data = Enumerable.Repeat((byte)0x91, bytes).ToArray();
        (data[0], data[1], data[2], data[3]) = (0, 0, 40, 0);
        var chunk = new CompanionVoiceChunk { Utterance = utterance, Seq = seq, Data = Google.Protobuf.ByteString.CopyFrom(data), SampleRate = 24_000, Volume = 0.1f };
        edit?.Invoke(chunk);
        try
        {
            var r = await raw.Companion.ControlCompanionAsync(new ControlCompanionRequest { Session = session, CompanionId = comp.Ref.Id, Voice = chunk });
            return $"{r.Code} dono={r.Data["owner"].BoolValue} ouvintes={r.Data["listeners"]}";
        }
        catch (RpcException e) { return $"{e.StatusCode} {e.Status.Detail}"; }
    }

    void Expect(string name, string reply, string part) => Check(name, reply.Contains(part, StringComparison.OrdinalIgnoreCase), reply);
    try
    {
        for (uint i = 0; i < 10; i++)
        {
            Expect($"pedaço {i}", await Send(1, i, 2_404, c => c.End = i == 9), "ok");
        }

        Expect("pedaço repetido", await Send(1, 3, 2_404), "ok");
        Expect("começo que faltou", await Send(2, 4, 2_404), "voice_unknown");
        await Send(3, 0, 12_004);
        await Send(3, 1, 12_004);
        await Send(3, 2, 12_004);
        Expect("rápido demais", await Send(3, 3, 12_004), "voice_rate");
        Expect("corte", await Send(3, 0, 5, c => (c.Cancel, c.Data) = (true, Google.Protobuf.ByteString.Empty)), "ok");
        Expect("depois do corte", await Send(3, 4, 2_404), "voice_unknown");
        Expect("grande demais", await Send(4, 0, 13_000), "InvalidArgument");
        var refused = "";
        for (ulong u = 10; u < 60 && refused.Length == 0; u++)
        {
            var r = await Send(u, 0, 44);
            refused = r.Contains("voice_busy", StringComparison.Ordinal) ? $"{r} (depois de {u - 10})" : "";
        }

        Expect("falas demais por minuto", refused, "voice_busy");
    }
    finally
    {
        await Step("Despawn", async () => await raw.Companion.DespawnCompanionAsync(new DespawnCompanionRequest { Session = session, CompanionId = comp.Ref.Id }), r => r!.Code.ToString());
    }
}

async Task ServerScenario()
{
    var pings = new List<long>();
    for (int i = 0; i < 30; i++)
    {
        var r = await raw.Session.PingAsync(new PingRequest { Session = session });
        pings.Add(r.LinkRttUs);
    }
    pings.Sort();
    Check("ping bridge<->jogo", pings[^1] > 0, $"link RTT p50={pings[15]} µs max={pings[^1]} µs");

    var caps = await Step("GetCapabilities", async () => await raw.Session.GetCapabilitiesAsync(new GetCapabilitiesRequest { Session = session }),
        r => string.Join(",", r!.Capabilities.Select(c => c.Name)));

    var world = await Step("GetWorld", async () => await raw.World.GetWorldAsync(new GetWorldRequest { Session = session }),
        w => $"world={w!.World} time={w.TimeOfDayMs} day={w.DayLengthMs} weather={w.Weather} spawn={Fmt(w.Spawn)} worlds=[{string.Join(",", w.Worlds)}]");
    var spawn = world?.Spawn ?? P(0, 64, 0);

    await Step("SetTime meio-dia", async () => await raw.World.SetTimeAsync(new SetTimeRequest { Session = session, TimeOfDayMs = 300_000 }), r => r!.Code.ToString());
    var w2 = await raw.World.GetWorldAsync(new GetWorldRequest { Session = session });
    Check("tempo aplicado", Math.Abs(w2.TimeOfDayMs - 300_000) < 10_000, $"time={w2.TimeOfDayMs}");

    await Step("SetWeather rain", async () => await raw.World.SetWeatherAsync(new SetWeatherRequest { Session = session, Weather = "rain", DurationMs = 600_000 }), r => r!.Code.ToString());
    w2 = await raw.World.GetWorldAsync(new GetWorldRequest { Session = session });
    Check("chuva aplicada", w2.Weather == "rain", $"weather={w2.Weather}");
    await raw.World.SetWeatherAsync(new SetWeatherRequest { Session = session, Weather = "clear" });
    w2 = await raw.World.GetWorldAsync(new GetWorldRequest { Session = session });
    Check("tempo limpo", w2.Weather == "clear", $"weather={w2.Weather}");

    await Step("SetBlock vidro", async () => await raw.World.SetBlockAsync(new SetBlockRequest { Session = session, Position = P(spawn.X + 2, spawn.Y + 6, spawn.Z + 2), Block = "minecraft:glass" }), r => r!.Code.ToString());

    var villager = await Step("SpawnEntity villager", async () => await raw.World.SpawnEntityAsync(new SpawnEntityRequest { Session = session, Type = "minecraft:villager", Position = P(spawn.X + 3, spawn.Y, spawn.Z), Name = "Aldeão Teste" }),
        e => $"{e!.Ref.Id} {e.Type} {Fmt(e.Position)} tags=[{string.Join(",", e.Tags)}]");
    var zombie = await Step("SpawnEntity zombie", async () => await raw.World.SpawnEntityAsync(new SpawnEntityRequest { Session = session, Type = "minecraft:zombie", Position = P(spawn.X + 12, spawn.Y, spawn.Z), Name = "Zumbi Teste" }),
        e => $"{e!.Ref.Id} {Fmt(e.Position)} tags=[{string.Join(",", e.Tags)}]");
    if (villager is null || zombie is null) return;

    var npcs = await Step("ListNpcs perto do spawn", async () => await raw.Npc.ListNpcsAsync(new ListNpcsRequest { Session = session, Near = spawn, RadiusM = 48, IncludeGoals = true }),
        r => $"{r!.Npcs.Count} NPCs: {string.Join("; ", r.Npcs.Take(6).Select(n => $"{n.Type}({n.Goals.Count} goals)"))}");
    var gv = await Step("GetNpc villager (goals)", async () => await raw.Npc.GetNpcAsync(new GetNpcRequest { Session = session, NpcId = villager.Ref.Id }),
        n => $"hp={n!.Health}/{n.MaxHealth} pose={n.Pose} goals=[{string.Join(",", n.Goals.Take(5).Select(g => g.Name + (g.Running ? "*" : "")))}]");

    var target = P(spawn.X + 6, spawn.Y, spawn.Z + 4);
    await Step("MoveTo villager", async () => await raw.Npc.MoveToAsync(new MoveToRequest { Session = session, NpcId = villager.Ref.Id, Position = target, Speed = 1.0 }), r => r!.Code.ToString());
    await Task.Delay(4000);
    var vNow = await raw.Npc.GetNpcAsync(new GetNpcRequest { Session = session, NpcId = villager.Ref.Id });
    Check("villager andou até o alvo", Dist(vNow.Position, target) < Dist(villager.Position, target) - 1, $"antes={Dist(villager.Position, target):F1} m depois={Dist(vNow.Position, target):F1} m pos={Fmt(vNow.Position)}");

    await Step("LookAt villager->zumbi", async () => await raw.Npc.LookAtAsync(new LookAtRequest { Session = session, NpcId = villager.Ref.Id, EntityId = zombie.Ref.Id }), r => r!.Code.ToString());
    await Step("PlayAnimation swing", async () => await raw.Npc.PlayAnimationAsync(new PlayAnimationRequest { Session = session, NpcId = villager.Ref.Id, Animation = "swing", DurationMs = 2000 }), r => r!.Code.ToString());
    var anim = await raw.Npc.GetNpcAsync(new GetNpcRequest { Session = session, NpcId = villager.Ref.Id });
    Check("animação no estado", anim.Animation == "swing", $"animation='{anim.Animation}'");
    await Step("Say villager", async () => await raw.Npc.SayAsync(new SayRequest { Session = session, NpcId = villager.Ref.Id, Text = "Olá do ModBridge!" }), r => r!.Code.ToString());

    var comp = await Step("SpawnCompanion", async () => await raw.Companion.SpawnCompanionAsync(new SpawnCompanionRequest { Session = session, Position = P(spawn.X + 1, spawn.Y, spawn.Z + 1), Name = "Player 2" }),
        e => $"{e!.Ref.Id} {e.Type} tags=[{string.Join(",", e.Tags)}] {Fmt(e.Position)}");
    await Step("ListCompanions", async () => await raw.Companion.ListCompanionsAsync(new ListCompanionsRequest { Session = session }), r => $"{r!.Companions.Count} companheiro(s)");
    if (comp is not null)
    {
        var cTarget = P(spawn.X + 4, spawn.Y, spawn.Z + 5);
        await Step("Companion move_to", async () => await raw.Companion.ControlCompanionAsync(new ControlCompanionRequest { Session = session, CompanionId = comp.Ref.Id, MoveTo = new CompanionMoveTo { Position = cTarget, Speed = 1 } }), r => r!.Code.ToString());
        await Task.Delay(3000);
        var cNow = (await raw.Companion.ListCompanionsAsync(new ListCompanionsRequest { Session = session })).Companions.First(c => c.Ref.Id == comp.Ref.Id);
        Check("companheiro andou", Dist(cNow.Position, cTarget) < Dist(comp.Position, cTarget) - 1, $"dist alvo={Dist(cNow.Position, cTarget):F1} m pos={Fmt(cNow.Position)}");
        await Step("Companion play_animation wave", async () => await raw.Companion.ControlCompanionAsync(new ControlCompanionRequest { Session = session, CompanionId = comp.Ref.Id, PlayAnimation = new CompanionPlayAnimation { Animation = "wave", DurationMs = 3000 } }), r => r!.Code.ToString());
        var cAnim = (await raw.Companion.ListCompanionsAsync(new ListCompanionsRequest { Session = session })).Companions.First(c => c.Ref.Id == comp.Ref.Id);
        Check("animação do companheiro no estado", cAnim.Animation == "wave", $"animation='{cAnim.Animation}'");
        await Step("Companion say", async () => await raw.Companion.ControlCompanionAsync(new ControlCompanionRequest { Session = session, CompanionId = comp.Ref.Id, Say = new CompanionSay { Text = "Oi, eu sou o player 2!" } }), r => r!.Code.ToString());
        await Step("Companion look_at zumbi", async () => await raw.Companion.ControlCompanionAsync(new ControlCompanionRequest { Session = session, CompanionId = comp.Ref.Id, LookAt = new CompanionLookAt { EntityId = zombie.Ref.Id } }), r => r!.Code.ToString());

        await Step("SetPerceptionParams", async () => await raw.Perception.SetPerceptionParamsAsync(new SetPerceptionParamsRequest { Session = session, ObserverId = comp.Ref.Id, Params = new PerceptionParams { FovDeg = 360, VisionRangeM = 32, HearingRangeM = 24, Occlusion = true, HearingThreshold = 0.01f } }), r => r!.Code.ToString());
        await Task.Delay(2000);
        var per = await Step("GetPerception companheiro", async () => await raw.Perception.GetPerceptionAsync(new GetPerceptionRequest { Session = session, ObserverId = comp.Ref.Id }),
            p => $"vê {p!.Seen.Count}: [{string.Join(", ", p.Seen.Select(s => $"{s.Type}@{s.Distance:F1}m{(s.LineOfSight ? "" : "(sem LOS)")}"))}] ouve {p.Heard.Count}: [{string.Join(", ", p.Heard.Take(5).Select(h => $"{h.Sound}@{h.Distance:F1}m v={h.Volume:F2}{(h.Occluded ? " abafado" : "")}"))}]");
        Check("companheiro vê o aldeão", per?.Seen.Any(s => s.Entity.Id == villager.Ref.Id) == true, "seen contém villager");
    }

    await Step("AttackTarget zumbi->aldeão", async () => await raw.Npc.AttackTargetAsync(new AttackTargetRequest { Session = session, NpcId = zombie.Ref.Id, TargetId = villager.Ref.Id }), r => r!.Code.ToString());
    await Task.Delay(6000);
    var zNow = await raw.Npc.GetNpcAsync(new GetNpcRequest { Session = session, NpcId = zombie.Ref.Id });
    Check("zumbi com alvo", zNow.Target?.Id == villager.Ref.Id || events.Any(e => e.Type == "entity.damaged"), $"target={zNow.Target?.Id ?? "-"}");

    await Step("Teleport zumbi", async () => await raw.Player.TeleportAsync(new TeleportRequest { Session = session, EntityId = zombie.Ref.Id, Position = P(spawn.X + 20, spawn.Y + 1, spawn.Z + 20) }), r => r!.Code.ToString());
    zNow = await raw.Npc.GetNpcAsync(new GetNpcRequest { Session = session, NpcId = zombie.Ref.Id });
    Check("zumbi teleportado", Dist(zNow.Position, P(spawn.X + 20, spawn.Y + 1, spawn.Z + 20)) < 2.5, $"pos={Fmt(zNow.Position)}");
    await Step("Despawn zumbi", async () => await raw.World.DespawnAsync(new DespawnRequest { Session = session, EntityId = zombie.Ref.Id }), r => r!.Code.ToString());
    try { await raw.Npc.GetNpcAsync(new GetNpcRequest { Session = session, NpcId = zombie.Ref.Id }); Check("zumbi sumiu", false, "ainda existe"); }
    catch (RpcException e) { Check("zumbi sumiu (NOT_FOUND)", e.StatusCode == StatusCode.NotFound, e.StatusCode.ToString()); }

    try { await raw.Player.SetMovementAsync(new SetMovementRequest { Session = session, Forward = 1 }); Check("SetMovement sem cliente", false, "não falhou"); }
    catch (RpcException e) { Check("SetMovement sem lado cliente → UNAVAILABLE", e.StatusCode == StatusCode.Unavailable, $"{e.StatusCode}: {e.Status.Detail}"); }

    if (comp is not null)
        await Step("DespawnCompanion", async () => await raw.Companion.DespawnCompanionAsync(new DespawnCompanionRequest { Session = session, CompanionId = comp.Ref.Id }), r => r!.Code.ToString());
    await raw.World.DespawnAsync(new DespawnRequest { Session = session, EntityId = villager.Ref.Id });
    await Task.Delay(1000);
    lock (events)
    {
        Check("eventos entity.spawned", events.Any(e => e.Type == "entity.spawned"), "");
        Check("eventos entity.target_changed", events.Any(e => e.Type == "entity.target_changed"), "");
        Check("eventos sound.played", events.Any(e => e.Type == "sound.played"), "");
        Check("eventos entity.goal_changed", events.Any(e => e.Type == "entity.goal_changed"), "");
    }
}

// --------------------------------------------------------------------------------------------
async Task ClientScenario()
{
    // Começa sempre no spawn do mundo (chão firme), independente do roteiro anterior.
    var w0 = await raw.World.GetWorldAsync(new GetWorldRequest { Session = session });
    var p0 = (await raw.Player.GetPlayersAsync(new GetPlayersRequest { Session = session })).Players.First();
    await raw.Player.TeleportAsync(new TeleportRequest { Session = session, EntityId = p0.Ref.Id, Position = w0.Spawn });
    await Task.Delay(1000);
    var me = await Step("GetPlayers", async () => (await raw.Player.GetPlayersAsync(new GetPlayersRequest { Session = session })).Players.First(),
        p => $"{p!.Name} {p.Ref.Id} {Fmt(p.Position)} yaw={p.Rotation.Yaw:F0} tags=[{string.Join(",", p.Tags)}]");
    if (me is null) return;
    var pings = new List<long>();
    for (int i = 0; i < 30; i++) pings.Add((await raw.Session.PingAsync(new PingRequest { Session = session })).LinkRttUs);
    pings.Sort();
    Check("ping bridge<->jogo (cliente)", pings[^1] > 0, $"p50={pings[15]} µs");

    await Step("Chat comando /time set day", async () => await raw.Player.ChatAsync(new ChatRequest { Session = session, Message = "/time set day" }), r => r!.Code.ToString());
    await Step("Chat comando /gamerule", async () => await raw.Player.ChatAsync(new ChatRequest { Session = session, Message = "/difficulty peaceful" }), r => r!.Code.ToString());
    await Step("Chat mensagem", async () => await raw.Player.ChatAsync(new ChatRequest { Session = session, Message = "Olá do ModBridge (chat)" }), r => r!.Code.ToString());

    await Step("Look yaw=90 pitch=0", async () => await raw.Player.LookAsync(new LookRequest { Session = session, Rotation = new Rotation { Yaw = 90, Pitch = 0 } }), r => r!.Code.ToString());
    await Task.Delay(300);
    var p1 = (await raw.Player.GetPlayersAsync(new GetPlayersRequest { Session = session })).Players.First();
    Check("rotação aplicada", Math.Abs(((p1.Rotation.Yaw % 360) + 360) % 360 - 90) < 2, $"yaw={p1.Rotation.Yaw:F1} pitch={p1.Rotation.Pitch:F1}");

    await Step("SetMovement frente 1,5 s", async () => await raw.Player.SetMovementAsync(new SetMovementRequest { Session = session, Forward = 1, DurationMs = 1500 }), r => r!.Code.ToString());
    await Task.Delay(2200);
    var p2 = (await raw.Player.GetPlayersAsync(new GetPlayersRequest { Session = session })).Players.First();
    Check("protagonista andou", Dist(p1.Position, p2.Position) > 1.5, $"deslocou {Dist(p1.Position, p2.Position):F2} m {Fmt(p1.Position)}→{Fmt(p2.Position)}");

    double y0 = p2.Position.Y, yMax = y0;
    await Step("Jump", async () => await raw.Player.JumpAsync(new JumpRequest { Session = session }), r => r!.Code.ToString());
    for (int i = 0; i < 12; i++)
    {
        await Task.Delay(50);
        yMax = Math.Max(yMax, (await raw.Player.GetPlayersAsync(new GetPlayersRequest { Session = session })).Players.First().Position.Y);
    }
    Check("pulou", yMax - y0 > 0.4, $"subiu {yMax - y0:F2} m");

    // Alvo para ataque.
    var pig = await Step("SpawnEntity porco à frente", async () => await raw.World.SpawnEntityAsync(new SpawnEntityRequest { Session = session, Type = "minecraft:pig", Position = P(p2.Position.X - 2.5, p2.Position.Y, p2.Position.Z), Name = "Porco Teste" }), e => $"{e!.Ref.Id} {Fmt(e.Position)}");
    if (pig is not null)
    {
        await raw.Player.LookAsync(new LookRequest { Session = session, EntityId = pig.Ref.Id });
        await Task.Delay(300);
        await Step("Attack porco", async () => await raw.Player.AttackAsync(new AttackRequest { Session = session, TargetId = pig.Ref.Id }), r => r!.Code.ToString());
        await Task.Delay(800);
        lock (events) Check("evento entity.damaged do porco", events.Any(e => e.Type == "entity.damaged" && e.Source?.Id == pig.Ref.Id), "");
    }

    await raw.Player.ChatAsync(new ChatRequest { Session = session, Message = "/give @s minecraft:bread 4" });
    await Task.Delay(300);
    await Step("UseItem (mão principal)", async () => await raw.Player.UseItemAsync(new UseItemRequest { Session = session, Hand = "main", HoldMs = 500 }), r => r!.Code.ToString());

    var comp = await Step("SpawnCompanion ao lado do dono", async () => await raw.Companion.SpawnCompanionAsync(new SpawnCompanionRequest { Session = session, Name = "Player 2" }),
        e => $"{e!.Ref.Id} {Fmt(e.Position)} tags=[{string.Join(",", e.Tags)}]");
    if (comp is null) return;
    await Step("Companion follow dono", async () => await raw.Companion.ControlCompanionAsync(new ControlCompanionRequest { Session = session, CompanionId = comp.Ref.Id, Follow = new CompanionFollow { MinDistanceM = 2, MaxDistanceM = 4, Speed = 1.2 } }), r => r!.Code.ToString());
    await raw.Player.LookAsync(new LookRequest { Session = session, Rotation = new Rotation { Yaw = -90, Pitch = 0 } });
    await raw.Player.SetMovementAsync(new SetMovementRequest { Session = session, Forward = 1, DurationMs = 3000 });
    await Task.Delay(5000);
    var me3 = (await raw.Player.GetPlayersAsync(new GetPlayersRequest { Session = session })).Players.First();
    var c3 = (await raw.Companion.ListCompanionsAsync(new ListCompanionsRequest { Session = session })).Companions.First(c => c.Ref.Id == comp.Ref.Id);
    Check("companheiro seguiu o dono", Dist(me3.Position, c3.Position) < 6, $"distância={Dist(me3.Position, c3.Position):F1} m");

    // Item no chão para pegar e entregar: longe do jogador (senão a coleta automática dele pega antes).
    await raw.Companion.ControlCompanionAsync(new ControlCompanionRequest { Session = session, CompanionId = comp.Ref.Id, Stop = new CompanionStop() });
    double ax = c3.Position.X + (c3.Position.X - me3.Position.X >= 0 ? 4 : -4);
    await raw.Player.ChatAsync(new ChatRequest { Session = session, Message = $"/summon minecraft:item {ax:F1} {c3.Position.Y + 0.5:F1} {c3.Position.Z:F1} {{Item:{{id:\"minecraft:apple\",count:1}}}}" });
    await Task.Delay(500);
    await Step("Companion pick_up maçã", async () => await raw.Companion.ControlCompanionAsync(new ControlCompanionRequest { Session = session, CompanionId = comp.Ref.Id, PickUp = new CompanionPickUp { Item = "minecraft:apple", RadiusM = 10 } }), r => r!.Code.ToString());
    await Task.Delay(4000);
    await Step("Companion give ao dono", async () => await raw.Companion.ControlCompanionAsync(new ControlCompanionRequest { Session = session, CompanionId = comp.Ref.Id, Give = new CompanionGive { Item = "minecraft:apple", TargetId = me.Ref.Id } }), r => r!.Code.ToString());
    await Task.Delay(4000);
    lock (events)
    {
        var fin = events.Where(e => e.Type == "companion.action_finished").Select(e => $"{(e.Data.TryGetValue("action", out var a) ? a.StringValue : "?")}:{(e.Data.TryGetValue("success", out var s) ? s.BoolValue.ToString() : "?")}").ToList();
        Check("companion.action_finished pick_up/give", fin.Any(f => f.StartsWith("pick_up:True")) && fin.Any(f => f.StartsWith("give:True")), string.Join(" ", fin));
    }

    var per = await Step("GetPerception companheiro", async () => await raw.Perception.GetPerceptionAsync(new GetPerceptionRequest { Session = session, ObserverId = comp.Ref.Id }),
        p => $"vê {p!.Seen.Count} [{string.Join(", ", p.Seen.Select(s => s.Type))}] ouve {p.Heard.Count} [{string.Join(", ", p.Heard.Take(4).Select(h => h.Sound))}]");
    Check("companheiro vê o jogador", per?.Seen.Any(s => s.Entity.Id == me.Ref.Id) == true, "");
    await raw.Companion.ControlCompanionAsync(new ControlCompanionRequest { Session = session, CompanionId = comp.Ref.Id, Stop = new CompanionStop() });
    await raw.Player.LookAsync(new LookRequest { Session = session, EntityId = comp.Ref.Id });
    Console.WriteLine($"companheiro: {comp.Ref.Id}");
}

// --------------------------------------------------------------------------------------------
async Task Capture(string outPath)
{
    var st = await Step("StartScreenCapture (sessão)", async () => await raw.Media.StartScreenCaptureAsync(new StartScreenCaptureRequest { Session = session, Fps = 20 }),
        s => $"alvo={s!.ScreenTarget} {s.Width}x{s.Height} mapping={s.FramesMapping}");
    await Task.Delay(1500);
    var fr = await Step("CaptureFrame", async () => await raw.Media.CaptureFrameAsync(new CaptureFrameRequest { TimeoutMs = 2000 }), r => $"seq={r!.Seq} {r.Width}x{r.Height}");
    using var reader = new FrameReader();
    Check("FrameReader abre", reader.TryOpen(), reader.MappingName);
    if (reader.TryReadLatest(out var frame))
    {
        Check("quadro lido", frame.Width > 0 && frame.Data.Length >= frame.Stride * frame.Height, $"seq={frame.Seq} {frame.Width}x{frame.Height} stride={frame.Stride}");
        WritePng(outPath, frame.Width, frame.Height, frame.Stride, frame.Data);
        Console.WriteLine($"PNG: {outPath}");
    }
    else Check("quadro lido", false, "TryReadLatest falhou");
    var status = await raw.Media.GetMediaStatusAsync(new GetMediaStatusRequest());
    Check("status de captura", status.FramesWritten > 0, $"frames={status.FramesWritten} fps={status.Fps:F1}");
    await raw.Media.StopScreenCaptureAsync(new StopScreenCaptureRequest());
}

async Task Audio()
{
    var st = await Step("StartAudioCapture", async () => await raw.Media.StartAudioCaptureAsync(new StartAudioCaptureRequest { Session = session }),
        s => $"{s!.SampleRate} Hz {s.Channels} ch {s.AudioFormat} mapping={s.AudioMapping}");
    await Task.Delay(2000);
    using var reader = new AudioReader(startAtOldest: true);
    var buf = new byte[65536];
    int n = reader.Read(buf);
    var status = await raw.Media.GetMediaStatusAsync(new GetMediaStatusRequest());
    Check("áudio escrito e lido", status.AudioBytesWritten > 0 && n > 0, $"escrito={status.AudioBytesWritten} B lido={n} B rate={reader.SampleRate} ch={reader.Channels}");
    await raw.Media.StopAudioCaptureAsync(new StopAudioCaptureRequest());
}

async Task Interact()
{
    // Captura de mouse com clique do meio (inofensivo; o esquerdo atacaria e empurraria o alvo).
    var grab = new SendMouseRequest { FocusWindow = "Minecraft" };
    grab.Actions.Add(new MouseAction { Type = MouseActionType.ButtonTap, Button = "middle", HoldMs = 40 });
    await raw.Input.SendMouseAsync(grab);
    await Task.Delay(400);
    var comp = (await raw.Companion.ListCompanionsAsync(new ListCompanionsRequest { Session = session })).Companions.FirstOrDefault();
    if (comp is null) { Check("há companheiro", false, ""); return; }
    await raw.Companion.ControlCompanionAsync(new ControlCompanionRequest { Session = session, CompanionId = comp.Ref.Id, Stop = new CompanionStop() });
    var me = (await raw.Player.GetPlayersAsync(new GetPlayersRequest { Session = session })).Players.First();
    await raw.Player.TeleportAsync(new TeleportRequest { Session = session, EntityId = me.Ref.Id, Position = P(comp.Position.X + 2, comp.Position.Y, comp.Position.Z), KeepRotation = true });
    await Task.Delay(500);
    comp = (await raw.Companion.ListCompanionsAsync(new ListCompanionsRequest { Session = session })).Companions.First(c => c.Ref.Id == comp.Ref.Id);
    await raw.Player.LookAsync(new LookRequest { Session = session, Position = P(comp.Position.X, comp.Position.Y + 1.1, comp.Position.Z) });
    await Task.Delay(400);
    var status = await raw.Input.GetInputStatusAsync(new GetInputStatusRequest());
    Console.WriteLine($"input: keyboard={status.Keyboard} mouse={status.Mouse} gamepad={status.Gamepad} ({status.GamepadReason})");
    var req = new SendMouseRequest { FocusWindow = "Minecraft" };
    req.Actions.Add(new MouseAction { Type = MouseActionType.ButtonTap, Button = "right", HoldMs = 80 });
    await Step("SendMouse clique direito (SendInput)", async () => await raw.Input.SendMouseAsync(req), r => r!.Code.ToString());
    await Task.Delay(1200);
    lock (events)
    {
        var hit = events.FirstOrDefault(e => e.Type == "companion.interact");
        Check("evento companion.interact (clique real)", hit is not null,
            hit is null ? string.Join(",", events.Select(e => e.Type).Distinct())
                        : $"source={hit.Source?.Id} target={hit.Target?.Id} data=[{string.Join(",", hit.Data.Select(kv => kv.Key + "=" + kv.Value))}]");
    }
}

async Task Hear()
{
    var comp = (await raw.Companion.ListCompanionsAsync(new ListCompanionsRequest { Session = session })).Companions.First();
    await raw.Perception.SetPerceptionParamsAsync(new SetPerceptionParamsRequest { Session = session, ObserverId = comp.Ref.Id, Params = new PerceptionParams { FovDeg = 120, VisionRangeM = 24, HearingRangeM = 16, Occlusion = true, HearingThreshold = 0.01f } });
    var pig = await raw.World.SpawnEntityAsync(new SpawnEntityRequest { Session = session, Type = "minecraft:pig", Position = P(comp.Position.X + 3, comp.Position.Y, comp.Position.Z), Name = "Porco Barulhento" });
    var me = (await raw.Player.GetPlayersAsync(new GetPlayersRequest { Session = session })).Players.First();
    await raw.Player.TeleportAsync(new TeleportRequest { Session = session, EntityId = me.Ref.Id, Position = P(comp.Position.X + 3, comp.Position.Y, comp.Position.Z + 2.5) });
    await Task.Delay(400);
    await raw.Player.LookAsync(new LookRequest { Session = session, EntityId = pig.Ref.Id });
    await Task.Delay(200);
    await raw.Player.AttackAsync(new AttackRequest { Session = session, TargetId = pig.Ref.Id });
    await Task.Delay(300);
    var per = await raw.Perception.GetPerceptionAsync(new GetPerceptionRequest { Session = session, ObserverId = comp.Ref.Id });
    Check("companheiro ouviu o porco", per.Heard.Any(h => h.Sound.Contains("pig")), $"ouve {per.Heard.Count}: [{string.Join(", ", per.Heard.Select(h => $"{h.Sound}@{h.Distance:F1}m v={h.Volume:F2}{(h.Occluded ? " abafado" : "")}"))}]");
    lock (events) Check("sound.played do porco", events.Any(e => e.Type == "sound.played" && e.Data.TryGetValue("sound", out var v) && v.StringValue.Contains("pig")), "");
    await raw.World.DespawnAsync(new DespawnRequest { Session = session, EntityId = pig.Ref.Id });
}

async Task Items()
{
    var comp = (await raw.Companion.ListCompanionsAsync(new ListCompanionsRequest { Session = session })).Companions.First();
    await raw.Player.ChatAsync(new ChatRequest { Session = session, Message = $"/summon minecraft:item {comp.Position.X + 2:F1} {comp.Position.Y + 0.5:F1} {comp.Position.Z:F1} {{Item:{{id:\"minecraft:apple\",count:1}}}}" });
    await Task.Delay(500);
    await Step("Companion pick_up maçã", async () => await raw.Companion.ControlCompanionAsync(new ControlCompanionRequest { Session = session, CompanionId = comp.Ref.Id, PickUp = new CompanionPickUp { Item = "minecraft:apple", RadiusM = 10 } }), r => r!.Code.ToString());
    await Task.Delay(4000);
    await Step("Companion give ao dono", async () => await raw.Companion.ControlCompanionAsync(new ControlCompanionRequest { Session = session, CompanionId = comp.Ref.Id, Give = new CompanionGive { Item = "minecraft:apple", TargetId = (await raw.Player.GetPlayersAsync(new GetPlayersRequest { Session = session })).Players.First().Ref.Id } }), r => r!.Code.ToString());
    await Task.Delay(5000);
    lock (events)
    {
        var fin = events.Where(e => e.Type == "companion.action_finished").Select(e => string.Join(";", e.Data.Select(kv => $"{kv.Key}={kv.Value.KindCase switch { Value.KindOneofCase.StringValue => kv.Value.StringValue, Value.KindOneofCase.BoolValue => kv.Value.BoolValue.ToString(), Value.KindOneofCase.IntValue => kv.Value.IntValue.ToString(), _ => kv.Value.ToString() }}"))).ToList();
        Check("pick_up e give concluídos", fin.Any(f => f.Contains("action=pick_up") && f.Contains("success=True")) && fin.Any(f => f.Contains("action=give") && f.Contains("success=True")), string.Join(" | ", fin));
    }
}

async Task UseOn()
{
    var comp = (await raw.Companion.ListCompanionsAsync(new ListCompanionsRequest { Session = session })).Companions.First();
    await raw.Player.LookAsync(new LookRequest { Session = session, Position = P(comp.Position.X, comp.Position.Y + 1.2, comp.Position.Z) });
    await Task.Delay(300);
    var r = await Step("UseItem mirando o companheiro (API)", async () => await raw.Player.UseItemAsync(new UseItemRequest { Session = session, Hand = "main" }), r => $"{r!.Code} {r.Message} data=[{string.Join(",", r.Data.Select(kv => kv.Key + "=" + kv.Value))}]");
    await Task.Delay(800);
    lock (events) Check("evento companion.interact (via API)", events.Any(e => e.Type == "companion.interact"), string.Join(",", events.Select(e => e.Type).Distinct()));
}

async Task Show(string outPath)
{
    var me = (await raw.Player.GetPlayersAsync(new GetPlayersRequest { Session = session })).Players.First();
    var comp = (await raw.Companion.ListCompanionsAsync(new ListCompanionsRequest { Session = session })).Companions.FirstOrDefault()
        ?? await raw.Companion.SpawnCompanionAsync(new SpawnCompanionRequest { Session = session, Name = "Player 2" });
    await raw.Companion.ControlCompanionAsync(new ControlCompanionRequest { Session = session, CompanionId = comp.Ref.Id, Stop = new CompanionStop() });
    await raw.Player.TeleportAsync(new TeleportRequest { Session = session, EntityId = comp.Ref.Id, Position = P(me.Position.X + 3, me.Position.Y, me.Position.Z) });
    await raw.Player.ChatAsync(new ChatRequest { Session = session, Message = "/time set noon" });
    await Task.Delay(600);
    await raw.Player.LookAsync(new LookRequest { Session = session, Position = P(me.Position.X + 3, me.Position.Y + 0.9, me.Position.Z) });
    await raw.Companion.ControlCompanionAsync(new ControlCompanionRequest { Session = session, CompanionId = comp.Ref.Id, LookAt = new CompanionLookAt { EntityId = me.Ref.Id } });
    await raw.Companion.ControlCompanionAsync(new ControlCompanionRequest { Session = session, CompanionId = comp.Ref.Id, PlayAnimation = new CompanionPlayAnimation { Animation = "wave", Loop = true } });
    await Task.Delay(1200);
    await Capture(outPath);
}

async Task Walk()
{
    var me = (await raw.Player.GetPlayersAsync(new GetPlayersRequest { Session = session })).Players.First();
    // Plataforma de vidro no alto, sem obstáculos.
    double y = 120;
    await raw.Player.ChatAsync(new ChatRequest { Session = session, Message = $"/fill {Math.Floor(me.Position.X) - 2} {y - 1} {Math.Floor(me.Position.Z) - 2} {Math.Floor(me.Position.X) + 20} {y - 1} {Math.Floor(me.Position.Z) + 2} minecraft:glass" });
    await Task.Delay(300);
    await raw.Player.TeleportAsync(new TeleportRequest { Session = session, EntityId = me.Ref.Id, Position = P(Math.Floor(me.Position.X) + 0.5, y, Math.Floor(me.Position.Z) + 0.5), Rotation = new Rotation { Yaw = -90, Pitch = 0 } });
    await Task.Delay(800);
    await raw.Player.LookAsync(new LookRequest { Session = session, Rotation = new Rotation { Yaw = -90, Pitch = 0 } });
    await Task.Delay(200);
    var start = (await raw.Player.GetPlayersAsync(new GetPlayersRequest { Session = session })).Players.First().Position;
    var sw = Stopwatch.StartNew();
    await raw.Player.SetMovementAsync(new SetMovementRequest { Session = session, Forward = 1, DurationMs = 2000 });
    var samples = new List<string>();
    V last = start;
    while (sw.ElapsedMilliseconds < 2600)
    {
        await Task.Delay(200);
        last = (await raw.Player.GetPlayersAsync(new GetPlayersRequest { Session = session })).Players.First().Position;
        samples.Add($"{sw.ElapsedMilliseconds}ms:{Dist(start, last):F2}");
    }
    double d = Dist(start, last);
    Console.WriteLine("  " + string.Join(" ", samples));
    Check("velocidade de caminhada controlada (≈4,3 m/s)", d > 7.0 && d < 10.5, $"{d:F2} m em 2,0 s = {d / 2.0:F2} m/s");
}

async Task Villagers()
{
    var me = (await raw.Player.GetPlayersAsync(new GetPlayersRequest { Session = session })).Players.First();
    await raw.Player.TeleportAsync(new TeleportRequest { Session = session, EntityId = me.Ref.Id, Position = P(-15.5, 64, 16.5) });
    await Task.Delay(800);
    me = (await raw.Player.GetPlayersAsync(new GetPlayersRequest { Session = session })).Players.First();
    for (int i = 0; i < 3; i++)
        await Step($"aldeão {i}", async () => await raw.World.SpawnEntityAsync(new SpawnEntityRequest { Session = session, Type = "minecraft:villager", Position = P(me.Position.X + 4 + i * 2, me.Position.Y, me.Position.Z + 3), Name = $"Aldeão {i}" }), e => e!.Ref.Id);
}

async Task CaptureTitle(string title)
{
    await Step($"StartScreenCapture título '{title}'", async () => await raw.Media.StartScreenCaptureAsync(new StartScreenCaptureRequest { WindowTitle = title, Fps = 10 }), s => $"alvo={s!.ScreenTarget}");
    await Task.Delay(800);
    await Step("CaptureFrame", async () => await raw.Media.CaptureFrameAsync(new CaptureFrameRequest { TimeoutMs = 2000 }), r => $"seq={r!.Seq} {r.Width}x{r.Height}");
    await Step("StopScreenCapture", async () => await raw.Media.StopScreenCaptureAsync(new StopScreenCaptureRequest()), s => $"active={s!.ScreenActive}");
}

async Task StatusCmd(string outPath)
{
    await raw.Player.ChatAsync(new ChatRequest { Session = session, Message = "/modbridge status" });
    await Task.Delay(500);
    await Capture(outPath);
}

async Task Weather()
{
    foreach (var w in new[] { "rain", "thunder", "clear" })
    {
        await raw.World.SetWeatherAsync(new SetWeatherRequest { Session = session, Weather = w, DurationMs = 600_000 });
        var got = await raw.World.GetWorldAsync(new GetWorldRequest { Session = session });
        Check($"clima {w} lido de volta", got.Weather == w, $"weather={got.Weather}");
    }
}

async Task LineOfSight()
{
    var me = (await raw.Player.GetPlayersAsync(new GetPlayersRequest { Session = session })).Players.First();
    double y = 140, x0 = Math.Floor(me.Position.X), z0 = Math.Floor(me.Position.Z);
    // Plataforma de vidro; companheiro em x0, aldeão em x0+6; parede de pedra em x0+3 (depois removida).
    await raw.Player.ChatAsync(new ChatRequest { Session = session, Message = $"/fill {x0 - 2} {y - 1} {z0 - 3} {x0 + 9} {y - 1} {z0 + 3} minecraft:glass" });
    await raw.Player.TeleportAsync(new TeleportRequest { Session = session, EntityId = me.Ref.Id, Position = P(x0 + 0.5, y, z0 - 2.5) });
    var comp = await raw.Companion.SpawnCompanionAsync(new SpawnCompanionRequest { Session = session, Name = "Observador", Position = P(x0 + 0.5, y, z0 + 0.5) });
    var vil = await raw.World.SpawnEntityAsync(new SpawnEntityRequest { Session = session, Type = "minecraft:villager", Name = "Alvo", Position = P(x0 + 6.5, y, z0 + 0.5) });
    await raw.Perception.SetPerceptionParamsAsync(new SetPerceptionParamsRequest { Session = session, ObserverId = comp.Ref.Id, Params = new PerceptionParams { FovDeg = 360, VisionRangeM = 24, HearingRangeM = 16, Occlusion = true, HearingThreshold = 0.05f } });
    await Task.Delay(600);
    var open = await raw.Perception.GetPerceptionAsync(new GetPerceptionRequest { Session = session, ObserverId = comp.Ref.Id });
    Check("sem parede: vê o aldeão", open.Seen.Any(s => s.Entity.Id == vil.Ref.Id), $"seen=[{string.Join(",", open.Seen.Select(s => s.Type))}]");
    await raw.Player.ChatAsync(new ChatRequest { Session = session, Message = $"/fill {x0 + 3} {y} {z0 - 3} {x0 + 3} {y + 4} {z0 + 3} minecraft:stone" });
    await Task.Delay(600);
    var wall = await raw.Perception.GetPerceptionAsync(new GetPerceptionRequest { Session = session, ObserverId = comp.Ref.Id });
    Check("com parede: não vê o aldeão", !wall.Seen.Any(s => s.Entity.Id == vil.Ref.Id), $"seen=[{string.Join(",", wall.Seen.Select(s => s.Type))}]");
    await raw.Player.ChatAsync(new ChatRequest { Session = session, Message = $"/fill {x0 + 3} {y} {z0 - 3} {x0 + 3} {y + 4} {z0 + 3} minecraft:air" });
    await raw.Companion.DespawnCompanionAsync(new DespawnCompanionRequest { Session = session, CompanionId = comp.Ref.Id });
    await raw.World.DespawnAsync(new DespawnRequest { Session = session, EntityId = vil.Ref.Id });
}

async Task Respawn()
{
    var req = new SendKeysRequest { FocusWindow = "Minecraft", IntervalMs = 250 };
    req.Actions.Add(new KeyAction { Key = "TAB", Type = KeyActionType.Tap });
    req.Actions.Add(new KeyAction { Key = "ENTER", Type = KeyActionType.Tap });
    await Step("SendKeys Tab + Enter (tela de morte)", async () => await raw.Input.SendKeysAsync(req), r => r!.Code.ToString());
    await Task.Delay(1500);
    var me = (await raw.Player.GetPlayersAsync(new GetPlayersRequest { Session = session })).Players.First();
    Check("jogador vivo de novo", me.Alive && me.Health > 0, $"alive={me.Alive} hp={me.Health} pos={Fmt(me.Position)}");
}

async Task Shot(string title, string outPath)
{
    var shot = await Step($"CaptureScreenshot '{title}'", async () => await client.Media.CaptureScreenshotAsync(new ScreenshotOptions { WindowTitle = title, SaveFile = false, IncludeData = true }),
        r => $"{r!.Width}x{r.Height} {r.Data.Length} bytes");
    if (shot is not null && shot.Data.Length > 0)
    {
        await File.WriteAllBytesAsync(outPath, shot.Data);
        Console.WriteLine($"PNG: {outPath}");
    }
}

async Task ClickAt(string title, int x, int y, string button)
{
    var req = new SendMouseRequest { FocusWindow = title };
    req.Actions.Add(new MouseAction { Type = MouseActionType.MoveAbsolute, X = x, Y = y });
    req.Actions.Add(new MouseAction { Type = MouseActionType.ButtonTap, Button = button, HoldMs = 40 });
    await Step($"click {x},{y} em '{title}'", async () => await raw.Input.SendMouseAsync(req), r => r!.Code.ToString());
}

async Task TypeText(string title, string text)
{
    var req = new SendKeysRequest { FocusWindow = title, Text = text, IntervalMs = 15 };
    await Step($"digitar em '{title}'", async () => await raw.Input.SendKeysAsync(req), r => r!.Code.ToString());
}

async Task TapKeys(string title, string[] keys)
{
    var req = new SendKeysRequest { FocusWindow = title, IntervalMs = 60 };
    // "CTRL+Z" → segura CTRL, toca Z, solta CTRL.
    foreach (var k in keys)
    {
        var parts = k.Split('+');
        foreach (var mod in parts[..^1]) req.Actions.Add(new KeyAction { Key = mod, Type = KeyActionType.Press });
        req.Actions.Add(new KeyAction { Key = parts[^1], Type = KeyActionType.Tap });
        foreach (var mod in parts[..^1].Reverse()) req.Actions.Add(new KeyAction { Key = mod, Type = KeyActionType.Release });
    }
    await Step($"teclas {string.Join(" ", keys)} em '{title}'", async () => await raw.Input.SendKeysAsync(req), r => r!.Code.ToString());
}

async Task Multiplayer()
{
    var all = (await raw.Session.ListSessionsAsync(new ListSessionsRequest())).Sessions.Where(x => x.Game == "minecraft").ToList();
    var server = all.First(x => x.Sides.Contains(Side.Server)).Id;
    var clients = all.Where(x => !x.Sides.Contains(Side.Server)).OrderBy(x => x.ConnectedAtMs).ToList();
    Check("sessões: 1 servidor + 2 clientes", clients.Count >= 2, string.Join(" ", all.Select(x => $"{x.Id}[{string.Join(",", x.Sides)}:{x.Capabilities.Count}]")));
    if (clients.Count < 2) return;
    string alice = clients[0].Id, bob = clients[1].Id;
    var players = (await raw.Player.GetPlayersAsync(new GetPlayersRequest { Session = server })).Players;
    var aliceP = players.First(p => p.Name == "Alice"); var bobP = players.First(p => p.Name == "Bob");
    Console.WriteLine($"  Alice={alice} em {Fmt(aliceP.Position)}  Bob={bob} em {Fmt(bobP.Position)}");

    var bobCaps = (await raw.Session.GetCapabilitiesAsync(new GetCapabilitiesRequest { Session = bob })).Capabilities.Select(c => c.Name).ToHashSet();
    var aliceCaps = (await raw.Session.GetCapabilitiesAsync(new GetCapabilitiesRequest { Session = alice })).Capabilities.Select(c => c.Name).ToHashSet();
    Check("Bob (comum): companheiro e NPC próprio sim, hora/clima não", bobCaps.Contains("companion.spawn") && bobCaps.Contains("world.spawn") && !bobCaps.Contains("world.time") && !bobCaps.Contains("world.weather"), $"{bobCaps.Count} caps");
    Check("Alice (op): funções globais", aliceCaps.Contains("world.time") && aliceCaps.Contains("world.weather"), $"{aliceCaps.Count} caps");

    try { await raw.World.SetTimeAsync(new SetTimeRequest { Session = bob, TimeOfDayMs = 600_000 }); Check("Bob SetTime negado", false, "passou"); }
    catch (RpcException e) { Check("Bob SetTime negado", e.StatusCode is StatusCode.Unimplemented or StatusCode.Unavailable, $"{e.StatusCode}: {e.Status.Detail}"); }
    await Step("Alice SetTime (op)", async () => await raw.World.SetTimeAsync(new SetTimeRequest { Session = alice, TimeOfDayMs = 300_000 }), r => r!.Code.ToString());

    var bobComp = await Step("Bob SpawnCompanion", async () => await raw.Companion.SpawnCompanionAsync(new SpawnCompanionRequest { Session = bob, Name = "Ajudante do Bob" }), e => $"{e!.Ref.Id} {Fmt(e.Position)}");
    var aliceComp = await Step("Alice SpawnCompanion", async () => await raw.Companion.SpawnCompanionAsync(new SpawnCompanionRequest { Session = alice, Name = "Ajudante da Alice" }), e => $"{e!.Ref.Id} {Fmt(e.Position)}");
    await Task.Delay(1500);
    if (bobComp is not null)
    {
        var seenByAlice = (await raw.Companion.ListCompanionsAsync(new ListCompanionsRequest { Session = alice })).Companions.Select(c => c.Ref.Id).ToList();
        Check("companheiro do Bob aparece para a Alice", seenByAlice.Contains(bobComp.Ref.Id), $"Alice vê {seenByAlice.Count}");
        await Step("Bob controla o próprio companheiro", async () => await raw.Companion.ControlCompanionAsync(new ControlCompanionRequest { Session = bob, CompanionId = bobComp.Ref.Id, Say = new CompanionSay { Text = "Oi, sou do Bob!" } }), r => r!.Code.ToString());
    }
    if (aliceComp is not null)
    {
        try { await raw.Companion.ControlCompanionAsync(new ControlCompanionRequest { Session = bob, CompanionId = aliceComp.Ref.Id, Say = new CompanionSay { Text = "invadido" } }); Check("Bob NÃO controla o companheiro da Alice", false, "passou"); }
        catch (RpcException e) { Check("Bob NÃO controla o companheiro da Alice", true, $"{e.StatusCode}: {e.Status.Detail}"); }
    }

    var vil = await Step("Bob cria NPC próprio (aldeão)", async () => await raw.World.SpawnEntityAsync(new SpawnEntityRequest { Session = bob, Type = "minecraft:villager", Name = "Aldeão do Bob", Position = P(bobP.Position.X + 3, bobP.Position.Y, bobP.Position.Z) }), e => e!.Ref.Id);
    if (vil is not null)
        await Step("Bob controla o próprio NPC", async () => await raw.Npc.SayAsync(new SayRequest { Session = bob, NpcId = vil.Ref.Id, Text = "Eu sou do Bob" }), r => r!.Code.ToString());
    var zombie = await Step("servidor (admin) cria vaca sem dono", async () => await raw.World.SpawnEntityAsync(new SpawnEntityRequest { Session = server, Type = "minecraft:cow", Name = "Vaca do servidor", Position = P(bobP.Position.X - 4, bobP.Position.Y, bobP.Position.Z) }), e => e!.Ref.Id);
    if (zombie is not null)
    {
        try { await raw.Npc.MoveToAsync(new MoveToRequest { Session = bob, NpcId = zombie.Ref.Id, Position = bobP.Position }); Check("Bob NÃO controla NPC sem dono", false, "passou"); }
        catch (RpcException e) { Check("Bob NÃO controla NPC sem dono", true, $"{e.StatusCode}: {e.Status.Detail}"); }
        await Step("Alice (op) controla NPC sem dono", async () => await raw.Npc.MoveToAsync(new MoveToRequest { Session = alice, NpcId = zombie.Ref.Id, Position = aliceP.Position }), r => r!.Code.ToString());
    }

    // Leitura justa: o Bob só vê o que o servidor já rastreia para ele (alcance de rastreamento ~128 m com
    // view-distance 8); o admin vê tudo que está carregado.
    var bobNow = (await raw.Player.GetPlayersAsync(new GetPlayersRequest { Session = server })).Players.First(p => p.Name == "Bob").Position;
    var bobList = (await raw.Npc.ListNpcsAsync(new ListNpcsRequest { Session = bob })).Npcs;
    var serverList = (await raw.Npc.ListNpcsAsync(new ListNpcsRequest { Session = server })).Npcs;
    var bobIds = bobList.Select(n => n.Ref.Id).ToHashSet();
    var maxBob = bobList.Count == 0 ? 0 : bobList.Max(n => Math.Sqrt(Math.Pow(n.Position.X - bobNow.X, 2) + Math.Pow(n.Position.Z - bobNow.Z, 2)));
    var hidden = serverList.Where(n => !bobIds.Contains(n.Ref.Id)).ToList();
    var minHidden = hidden.Count == 0 ? 0 : hidden.Min(n => Math.Sqrt(Math.Pow(n.Position.X - bobNow.X, 2) + Math.Pow(n.Position.Z - bobNow.Z, 2)));
    Check("leitura justa: Bob só vê entidades rastreadas por ele",
        bobIds.IsSubsetOf(serverList.Select(n => n.Ref.Id)) && hidden.Count > 0 && maxBob <= 160,
        $"Bob vê {bobList.Count} (mais longe a {maxBob:F0} m); servidor {serverList.Count}; {hidden.Count} ocultas ao Bob (mais perto a {minHidden:F0} m)");

    await Step("Bob SpawnCompanion #2", async () => await raw.Companion.SpawnCompanionAsync(new SpawnCompanionRequest { Session = bob, Name = "Bob 2" }), e => e!.Ref.Id);
    try { await raw.Companion.SpawnCompanionAsync(new SpawnCompanionRequest { Session = bob, Name = "Bob 3" }); Check("limite de 2 companheiros por jogador", false, "criou o 3º"); }
    catch (RpcException e) { Check("limite de 2 companheiros por jogador", true, $"{e.StatusCode}: {e.Status.Detail}"); }

    try { await raw.Player.TeleportAsync(new TeleportRequest { Session = bob, Position = P(bobP.Position.X + 100, 100, bobP.Position.Z) }); Check("Bob NÃO se teleporta (exige world)", false, "teleportou"); }
    catch (RpcException e) { Check("Bob NÃO se teleporta (exige world)", true, $"{e.StatusCode}: {e.Status.Detail}"); }

    var before = (await raw.Player.GetPlayersAsync(new GetPlayersRequest { Session = server })).Players.First(p => p.Name == "Bob").Position;
    await Step("Bob anda (próprio personagem, sempre liberado)", async () => await raw.Player.SetMovementAsync(new SetMovementRequest { Session = bob, Forward = 1, DurationMs = 1200 }), r => r!.Code.ToString());
    await Task.Delay(1800);
    var after = (await raw.Player.GetPlayersAsync(new GetPlayersRequest { Session = server })).Players.First(p => p.Name == "Bob").Position;
    Check("Bob se moveu", Dist(before, after) > 1, $"{Dist(before, after):F2} m");
}

async Task Clips(uint pid)
{
    var got = new List<Event>();
    using var mcts = new CancellationTokenSource();
    var msub = raw.Events.Subscribe(new SubscribeRequest(), cancellationToken: mcts.Token);
    var mtask = Task.Run(async () => { try { await foreach (var e in msub.ResponseStream.ReadAllAsync(mcts.Token)) if (e.Type.StartsWith("media.")) lock (got) got.Add(e); } catch { } });
    await Step("StartVideoClips (Minecraft, 3 s + replay 10 s, áudio do jogo)", async () => await raw.Media.StartVideoClipsAsync(new StartVideoClipsRequest { ProcessId = pid, ClipSeconds = 3, ReplaySeconds = 10, IncludeAudio = true, Fps = 15 }),
        st => $"{st!.VideoWidth}x{st.VideoHeight}@{st.VideoFps} alvo={st.VideoTarget} pasta={st.OutputDir}");
    await Step("StartAudioClips (só o jogo, corte por silêncio)", async () => await raw.Media.StartAudioClipsAsync(new StartAudioClipsRequest { ProcessId = pid, Mode = Environment.GetEnvironmentVariable("CLIPMODE") == "fixed" ? AudioClipMode.Fixed : AudioClipMode.Silence, SilenceMs = 300 }),
        st => $"fonte={st!.AudioClipsSource}");
    await Task.Delay(8000);
    var rep = await Step("SaveReplay 6 s", async () => await raw.Media.SaveReplayAsync(new SaveReplayRequest { Seconds = 6, Label = "teste" }), f => $"{f!.Path} {f.DurationMs} ms {f.Width}x{f.Height} audio={f.HasAudio} {f.SizeBytes / 1024} KB");
    await raw.Media.StopVideoClipsAsync(new StopVideoClipsRequest());
    await raw.Media.StopAudioClipsAsync(new StopAudioClipsRequest());
    await Task.Delay(1500);
    mcts.Cancel();
    lock (got)
    {
        foreach (var g in got.GroupBy(e => e.Type)) Console.WriteLine($"  {g.Key}: {g.Count()}");
        var vids = got.Where(e => e.Type == "media.video_clip").ToList();
        Check("clipes de vídeo do Minecraft gerados", vids.Count >= 2, string.Join(" | ", vids.Take(3).Select(v => $"{v.Data["duration_ms"].IntValue} ms áudio={v.Data["has_audio"].BoolValue}")));
        var first = vids.FirstOrDefault()?.Data["path"].StringValue;
        if (first is not null && File.Exists(first))
        {
            var head = new byte[12]; using (var f = File.OpenRead(first)) f.ReadExactly(head);
            Check("MP4 válido (ftyp)", System.Text.Encoding.ASCII.GetString(head, 4, 4) == "ftyp", first);
        }
        var auds = got.Where(e => e.Type == "media.audio_clip").ToList();
        Console.WriteLine($"  clipes de áudio: {auds.Count} " + string.Join(" | ", auds.Take(4).Select(a => $"{a.Data["duration_ms"].IntValue} ms {a.Data["reason"].StringValue} rms={a.Data["rms_db"].DoubleValue:F0} dB")));
    }
    if (rep is not null) Check("replay salvo existe", File.Exists(rep.Path) && rep.SizeBytes > 10_000, rep.Path);
}

async Task VrchatRun(string shotsDir)
{
    Directory.CreateDirectory(shotsDir);
    var vr = await client.GetSessionAsync((await client.ListSessionsAsync()).First(x => x.Game == "vrchat").Id);
    Console.WriteLine($"sessão {vr.Id}: {string.Join(", ", vr.Capabilities.Select(c => c.Name))}");
    var changed = new List<string>();
    using var evCts = new CancellationTokenSource();
    var evTask = Task.Run(async () =>
    {
        try
        {
            await foreach (var e in vr.SubscribeAsync(EventFilter.ForTypes("entity.parameters_changed"), evCts.Token))
                if (e.Data.TryGetValue("changed", out var m) && m.MapValue is { } map)
                    lock (changed) changed.AddRange(map.Fields.Select(kv => $"{kv.Key}={Show(kv.Value)}"));
        }
        catch { }
    });
    static string Show(Value v) => v.KindCase switch
    {
        Value.KindOneofCase.BoolValue => v.BoolValue.ToString(), Value.KindOneofCase.IntValue => v.IntValue.ToString(),
        Value.KindOneofCase.DoubleValue => v.DoubleValue.ToString("0.##"), Value.KindOneofCase.StringValue => v.StringValue, _ => v.KindCase.ToString(),
    };
    async Task Shot(string name) => await Step($"print {name}", async () =>
    {
        var r = await client.Media.CaptureScreenshotAsync(ScreenshotOptions.ForWindow("VRChat") with { SaveFile = false });
        await File.WriteAllBytesAsync(Path.Combine(shotsDir, name + ".png"), r.Data);
        return $"{r.Width}x{r.Height}";
    });
    string Extra(EntityState p, string k) => p.Extra.TryGetValue(k, out var v) ? Show(v) : "?";

    var me = await Step("Player.GetLocalAsync (jogador local, sem posição no OSC)", () => vr.Player.GetLocalAsync(),
        p => $"id={p!.Ref.Id} pose={p.Pose} parâmetros do avatar={p.Parameters.Count} extra={p.Extra.Count} ({string.Join(", ", p.Parameters.Keys.Take(8))})");
    await Shot("vrc0-inicio");

    await Step("chatbox (player.chat)", () => vr.Player.ChatAsync("Olá! Teste do ModBridge pelo OSC."), r => $"{r!.Code} {r.Message}".Trim());
    await Task.Delay(1500);
    await Shot("vrc1-chatbox");

    // andar: a velocidade que o VRChat devolve (VelocityZ/X) tem de sair do zero durante o movimento
    await Step("andar para frente 2 s (player.movement)", () => vr.Player.SetMovementAsync(1, duration: TimeSpan.FromSeconds(2)), r => $"{r!.Code} {r.Message}".Trim());
    await Task.Delay(900);
    // O VRChat só manda os parâmetros que mudam e, para muitos avatares, só VelocityMagnitude/VelocityY (sem X/Z):
    // vale o maior valor visto durante o movimento.
    double Speed(EntityState p) => Math.Max(
        Math.Sqrt(p.Velocity.X * p.Velocity.X + p.Velocity.Z * p.Velocity.Z),
        p.Extra.TryGetValue("VelocityMagnitude", out var m) && m.KindCase == Value.KindOneofCase.DoubleValue ? m.DoubleValue : 0);
    var speed = 0.0;
    for (var i = 0; i < 8; i++) { speed = Math.Max(speed, Speed(await vr.Player.GetLocalAsync())); await Task.Delay(100); }
    Check("o avatar se moveu (VelocityMagnitude devolvida pelo VRChat)", speed > 0.05, $"maior velocidade {speed:0.00} m/s");
    await Task.Delay(1800);
    var speed2 = Speed(await vr.Player.GetLocalAsync());
    Check("parou depois da duração", speed2 < 0.3, $"velocidade horizontal {speed2:0.00} m/s");
    await Shot("vrc2-andou");

    await Step("virar 90° (player.look, relativo)", () => vr.Player.TurnAsync(90), r => $"{r!.Code} {r.Message}".Trim());
    await Task.Delay(1800);
    await Shot("vrc3-virou");
    var abs = await Step("olhar absoluto (deve recusar: só relativo)", async () => { try { await vr.Player.LookAsync(0, 0); return "aceitou (inesperado)"; } catch (Exception e) { return "recusou: " + e.Message; } });

    await Step("pular (player.jump)", () => vr.Player.JumpAsync(), r => $"{r!.Code} {r.Message}".Trim());
    await Task.Delay(350);
    var air = await vr.Player.GetLocalAsync();
    Check("no ar logo depois do pulo (Grounded/VelocityY)", Extra(air, "Grounded") == "False" || air.Velocity.Y > 0.3, $"Grounded={Extra(air, "Grounded")} VelocityY={air.Velocity.Y:0.00}");
    await Task.Delay(1500);

    if (me is not null)
    {
        await Step("emote 1 = acenar (npc.animation → VRCEmote)", () => vr.Npcs.PlayAnimationAsync(me.Ref.Id, "emote:1", duration: TimeSpan.FromSeconds(3)), r => $"{r!.Code} {r.Message}".Trim());
        await Task.Delay(1200);
        await Shot("vrc4-emote");
        await Task.Delay(2500);
    }

    await Task.Delay(600);
    evCts.Cancel();
    lock (changed)
    {
        var emote = changed.Where(c => c.StartsWith("VRCEmote=")).ToList();
        Check("eco do VRChat: VRCEmote mudou (entity.parameters_changed)", emote.Count > 0, string.Join(" ", emote.Distinct()));
        Console.WriteLine($"  parâmetros que o VRChat mudou no roteiro: {string.Join(", ", changed.Select(c => c.Split('=')[0]).Distinct().Take(14))}");
    }
}

// ---------------------------------------------------------------- coleta, mira, inventário (v0.3.3)

async Task Cmd(string command)
{
    await raw.Player.ChatAsync(new ChatRequest { Session = session, Message = command });
    await Task.Delay(150);
}

async Task<EntityState> Me() => (await raw.Player.GetPlayersAsync(new GetPlayersRequest { Session = session })).Players.First();

static string Data(Event e) => string.Join(";", e.Data.Select(kv => $"{kv.Key}={kv.Value.KindCase switch { Value.KindOneofCase.StringValue => kv.Value.StringValue, Value.KindOneofCase.BoolValue => kv.Value.BoolValue.ToString(), Value.KindOneofCase.IntValue => kv.Value.IntValue.ToString(), Value.KindOneofCase.DoubleValue => kv.Value.DoubleValue.ToString("0.##"), _ => kv.Value.ToString() }}"));

async Task<Event?> WaitEvent(string type, Func<Event, bool> match, int fromIndex, TimeSpan timeout)
{
    var deadline = DateTime.UtcNow + timeout;
    while (DateTime.UtcNow < deadline)
    {
        lock (events)
        {
            var hit = events.Skip(fromIndex).FirstOrDefault(e => e.Type == type && match(e));
            if (hit is not null) return hit;
        }

        await Task.Delay(100);
    }

    return null;
}

int EventCount() { lock (events) return events.Count; }

async Task Coleta()
{
    await Cmd("/gamerule doMobSpawning false");
    var me = await Me();
    var comps = (await raw.Companion.ListCompanionsAsync(new ListCompanionsRequest { Session = session })).Companions;
    var comp = comps.FirstOrDefault() ?? await raw.Companion.SpawnCompanionAsync(new SpawnCompanionRequest { Session = session, Name = "Player 2" });
    var compId = comp.Ref.Id;
    await raw.Companion.ControlCompanionAsync(new ControlCompanionRequest { Session = session, CompanionId = compId, Stop = new CompanionStop() });
    await raw.Player.TeleportAsync(new TeleportRequest { Session = session, EntityId = compId, Position = P(me.Position.X + 2, me.Position.Y, me.Position.Z) });
    await Task.Delay(500);

    string[] items = ["minecraft:apple", "minecraft:oak_log", "minecraft:arrow"];
    for (var i = 0; i < items.Length; i++)
    {
        await Cmd($"/summon minecraft:item {me.Position.X + 4 + i:F1} {me.Position.Y + 0.5:F1} {me.Position.Z + 1:F1} {{Item:{{id:\"{items[i]}\",count:1}}}}");
    }

    await Task.Delay(1500); // atraso de coleta dos itens recém-criados
    var picked = new List<string>();
    for (var i = 0; i < items.Length; i++)
    {
        var mark = EventCount();
        var reply = await Step($"pick_up sem tipo #{i + 1}", async () => await raw.Companion.ControlCompanionAsync(new ControlCompanionRequest { Session = session, CompanionId = compId, PickUp = new CompanionPickUp { RadiusM = 12 } }), r => $"{r!.Code} {r.Message}");
        Check($"pick_up sem tipo #{i + 1} aceito", reply?.Code == ResultCode.Ok, reply is null ? "sem resposta" : $"{reply.Code} {reply.Message}");
        var fin = await WaitEvent("companion.action_finished", e => Data(e).Contains("action=pick_up"), mark, TimeSpan.FromSeconds(15));
        Check($"pick_up #{i + 1} concluído", fin is not null && Data(fin).Contains("success=True"), fin is null ? "sem evento" : Data(fin));
        if (fin is not null && fin.Data.TryGetValue("item", out var it)) picked.Add(it.StringValue);

        mark = EventCount();
        await raw.Companion.ControlCompanionAsync(new ControlCompanionRequest { Session = session, CompanionId = compId, Give = new CompanionGive { TargetId = me.Ref.Id } });
        var gave = await WaitEvent("companion.action_finished", e => Data(e).Contains("action=give"), mark, TimeSpan.FromSeconds(15));
        Check($"give #{i + 1} ao dono", gave is not null && Data(gave).Contains("success=True"), gave is null ? "sem evento" : Data(gave));
    }

    Check("três tipos diferentes coletados", picked.Distinct().Count() == items.Length, string.Join(", ", picked));
    var mark2 = EventCount();
    var none = await raw.Companion.ControlCompanionAsync(new ControlCompanionRequest { Session = session, CompanionId = compId, PickUp = new CompanionPickUp { RadiusM = 12 } });
    var noItem = await WaitEvent("companion.action_finished", e => Data(e).Contains("action=pick_up"), mark2, TimeSpan.FromSeconds(5));
    Check("sem item por perto: termina com falha 'no_item_in_radius'", none.Code == ResultCode.Ok && noItem is not null && Data(noItem).Contains("success=False"), $"{none.Code} {(noItem is null ? "sem evento" : Data(noItem))}");
    await Cmd("/gamerule doMobSpawning true");
}

async Task Mira()
{
    static double Wrap(double a) { a %= 360; if (a >= 180) a -= 360; if (a < -180) a += 360; return a; }
    async Task<(long Ms, CommandReply Reply, List<double> Yaws)> Look(LookRequest req, bool sample = true)
    {
        req.Session = session;
        var yaws = new List<double>();
        using var stop = new CancellationTokenSource();
        var sampler = sample ? Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                try { var p = await Me(); lock (yaws) yaws.Add(p.Rotation.Yaw); } catch { }
                await Task.Delay(15);
            }
        }) : Task.CompletedTask;
        var sw = Stopwatch.StartNew();
        var reply = await raw.Player.LookAsync(req);
        var ms = sw.ElapsedMilliseconds;
        stop.Cancel();
        await sampler;
        return (ms, reply, yaws);
    }

    long DurationOf(CommandReply r) => r.Data.TryGetValue("duration_ms", out var v) ? v.IntValue : -1;

    var me = await Me();
    var yaw0 = me.Rotation.Yaw;

    var inst = await Look(new LookRequest { Rotation = new Rotation { Yaw = yaw0, Pitch = 0 }, DurationMs = 0 }, sample: false);
    Check("instantâneo (duration 0)", inst.Reply.Code == ResultCode.Ok && DurationOf(inst.Reply) == 0 && inst.Ms < 150, $"{inst.Ms} ms, duration_ms={DurationOf(inst.Reply)}");

    var big = await Look(new LookRequest { Rotation = new Rotation { Yaw = yaw0 + 180, Pitch = 0 } });
    var distinct = big.Yaws.Select(y => Math.Round(Wrap(y), 1)).Distinct().ToList();
    var mid = distinct.Count(y => Math.Abs(Wrap(y - yaw0)) > 10 && Math.Abs(Wrap(y - (yaw0 + 180))) > 10);
    Check("180° automático leva ~250 ms", big.Reply.Code == ResultCode.Ok && DurationOf(big.Reply) is >= 240 and <= 260 && big.Ms is >= 220 and <= 450, $"{big.Ms} ms, duration_ms={DurationOf(big.Reply)}");
    Check("180°: a câmera passa por valores intermediários (não teleporta)", mid >= 2, $"{mid} intermediários de {distinct.Count} amostras: {string.Join(", ", distinct.Take(12))}");
    var after = await Me();
    Check("180°: termina no alvo", Math.Abs(Wrap(after.Rotation.Yaw - (yaw0 + 180))) < 1.0, $"yaw {after.Rotation.Yaw:F1} (alvo {Wrap(yaw0 + 180):F1})");

    var small = await Look(new LookRequest { Delta = new Rotation { Yaw = 20, Pitch = 0 } }, sample: false);
    Check("20° automático ~117 ms", small.Reply.Code == ResultCode.Ok && DurationOf(small.Reply) is >= 110 and <= 125, $"{small.Ms} ms, duration_ms={DurationOf(small.Reply)}");

    var slow = await Look(new LookRequest { Delta = new Rotation { Yaw = 90, Pitch = 0 }, DurationMs = 1000 }, sample: false);
    Check("1000 ms pedidos", slow.Reply.Code == ResultCode.Ok && slow.Ms is >= 950 and <= 1300, $"{slow.Ms} ms, duration_ms={DurationOf(slow.Reply)}");

    var longer = await Look(new LookRequest { Delta = new Rotation { Yaw = -90, Pitch = 0 }, DurationMs = 3000 }, sample: false);
    Check("3000 ms sem estourar o prazo do bridge", longer.Reply.Code == ResultCode.Ok && longer.Ms is >= 2900 and <= 3500, $"{longer.Ms} ms, {longer.Reply.Code} {longer.Reply.Message}");

    var firstTask = raw.Player.LookAsync(new LookRequest { Session = session, Delta = new Rotation { Yaw = 120, Pitch = 0 }, DurationMs = 1500 }).ResponseAsync;
    await Task.Delay(300);
    var second = await Look(new LookRequest { Rotation = new Rotation { Yaw = yaw0, Pitch = 0 }, DurationMs = 0 }, sample: false);
    var first = await firstTask;
    Check("look novo substitui o giro em andamento", first.Code == ResultCode.Ok && first.Data.TryGetValue("replaced", out var rep) && rep.BoolValue && second.Reply.Code == ResultCode.Ok, $"primeiro: {first.Code} [{string.Join(",", first.Data.Select(kv => kv.Key + "=" + kv.Value))}]");

    var comps = (await raw.Companion.ListCompanionsAsync(new ListCompanionsRequest { Session = session })).Companions;
    var comp = comps.FirstOrDefault() ?? await raw.Companion.SpawnCompanionAsync(new SpawnCompanionRequest { Session = session, Name = "Player 2" });
    var rad = yaw0 * Math.PI / 180;
    var behind = P(me.Position.X + Math.Sin(rad) * 4, me.Position.Y, me.Position.Z - Math.Cos(rad) * 4);
    await raw.Companion.ControlCompanionAsync(new ControlCompanionRequest { Session = session, CompanionId = comp.Ref.Id, Stop = new CompanionStop() });
    await raw.Player.TeleportAsync(new TeleportRequest { Session = session, EntityId = comp.Ref.Id, Position = behind });
    await Task.Delay(600);
    var ent = await Look(new LookRequest { EntityId = comp.Ref.Id });
    var meNow = await Me();
    var compNow = (await raw.Companion.ListCompanionsAsync(new ListCompanionsRequest { Session = session })).Companions.First(c => c.Ref.Id == comp.Ref.Id);
    var expected = Math.Atan2(-(compNow.Position.X - meNow.Position.X), compNow.Position.Z - meNow.Position.Z) * 180 / Math.PI;
    Check("LookAtEntity (companheiro atrás): gira suave e termina nele", ent.Reply.Code == ResultCode.Ok && DurationOf(ent.Reply) > 150 && Math.Abs(Wrap(meNow.Rotation.Yaw - expected)) < 3, $"{ent.Ms} ms, duration_ms={DurationOf(ent.Reply)}, yaw {meNow.Rotation.Yaw:F1} esperado {expected:F1}");
}

async Task Inventario()
{
    await Cmd("/gamemode survival");
    await Cmd("/difficulty easy");
    await Cmd("/gamerule doMobSpawning false");
    await Cmd("/clear @s");
    await Cmd("/give @s minecraft:diamond_sword");
    await Cmd("/give @s minecraft:bow");
    await Cmd("/give @s minecraft:arrow 16");
    await Cmd("/give @s minecraft:cooked_beef 5");
    await Cmd("/give @s minecraft:shield");
    await Task.Delay(600);
    await raw.Player.SelectSlotAsync(new SelectSlotRequest { Session = session, Slot = 0 });
    await Task.Delay(300);

    InventoryState? inv = await Step("GetInventory", async () => await raw.Player.GetInventoryAsync(new GetInventoryRequest { Session = session }),
        i => $"barra=[{string.Join(" | ", i!.Hotbar.Select(x => x.Id.Length == 0 ? "-" : $"{x.Slot}:{x.Id}x{x.Count}({string.Join("/", x.Kinds)})"))}] sel={i.SelectedSlot} mão={i.MainHand.Id} sec={i.OffHand.Id} fome={i.Food}/{i.MaxFood} sat={i.Saturation} mochila={i.Backpack.Count}");
    if (inv is null) return;
    bool Kind(int slot, params string[] k) => inv.Hotbar.Count > slot && k.All(x => inv.Hotbar[slot].Kinds.Contains(x));
    Check("barra com 9 slots", inv.Hotbar.Count == 9 && inv.Hotbar.Select(h => h.Slot).SequenceEqual(Enumerable.Range(0, 9)), $"{inv.Hotbar.Count}");
    Check("espada: sword/melee/weapon", Kind(0, "sword", "melee", "weapon"), string.Join("/", inv.Hotbar[0].Kinds));
    Check("arco: bow/ranged/weapon", Kind(1, "bow", "ranged", "weapon"), string.Join("/", inv.Hotbar[1].Kinds));
    Check("flechas: ammo/arrow x16", Kind(2, "ammo", "arrow") && inv.Hotbar[2].Count == 16, $"{string.Join("/", inv.Hotbar[2].Kinds)} x{inv.Hotbar[2].Count}");
    Check("carne: food com nutrition", Kind(3, "food") && inv.Hotbar[3].Extra.ContainsKey("nutrition"), $"{string.Join("/", inv.Hotbar[3].Kinds)} [{string.Join(",", inv.Hotbar[3].Extra.Keys)}]");
    Check("escudo: shield", Kind(4, "shield"), string.Join("/", inv.Hotbar[4].Kinds));
    Check("mão principal = slot selecionado", inv.SelectedSlot == 0 && inv.MainHand.Id == "minecraft:diamond_sword" && inv.MainHand.Slot == 0, $"sel={inv.SelectedSlot} mão={inv.MainHand.Id}");
    Check("fome 0..20", inv.MaxFood == 20 && inv.Food is >= 0 and <= 20, $"{inv.Food}/{inv.MaxFood}");

    try
    {
        var bad = await raw.Player.SelectSlotAsync(new SelectSlotRequest { Session = session, Slot = 9 });
        Check("slot 9 inválido", bad.Code == ResultCode.InvalidArgument, $"{bad.Code} {bad.Message}");
    }
    catch (RpcException ex)
    {
        Check("slot 9 inválido", ex.StatusCode == StatusCode.InvalidArgument, $"{ex.StatusCode} {ex.Status.Detail}");
    }

    await raw.Player.SelectSlotAsync(new SelectSlotRequest { Session = session, Slot = 4 });
    var swap = await raw.Player.SwapHandsAsync(new SwapHandsRequest { Session = session });
    await Task.Delay(500);
    var afterSwap = await raw.Player.GetInventoryAsync(new GetInventoryRequest { Session = session });
    Check("trocar de mão: escudo na secundária", swap.Code == ResultCode.Ok && afterSwap.OffHand.Id == "minecraft:shield" && afterSwap.Hotbar[4].Id.Length == 0, $"{swap.Code} sec={afterSwap.OffHand.Id} slot4={afterSwap.Hotbar[4].Id}");

    var sel = await raw.Player.SelectSlotAsync(new SelectSlotRequest { Session = session, Slot = 0 });
    await Task.Delay(300);
    var shield = await raw.Player.UseItemAsync(new UseItemRequest { Session = session, Hand = "off", HoldMs = 800 });
    await Task.Delay(300);
    var meUsing = await Me();
    Check("escudo erguido (using_item)", shield.Code == ResultCode.Ok && meUsing.Extra.TryGetValue("using_item", out var u) && u.BoolValue, $"{shield.Code} using_item={(meUsing.Extra.TryGetValue("using_item", out var u2) ? u2.BoolValue.ToString() : "-")}");
    await Task.Delay(800);

    await Cmd("/effect give @s minecraft:hunger 4 255");
    await Task.Delay(4500);
    var hungry = await raw.Player.GetInventoryAsync(new GetInventoryRequest { Session = session });
    Check("fome baixou", hungry.Food < 20, $"{hungry.Food}/20");
    await raw.Player.SelectSlotAsync(new SelectSlotRequest { Session = session, Slot = 3 });
    await Task.Delay(300);
    await raw.Player.UseItemAsync(new UseItemRequest { Session = session, Hand = "main", HoldMs = 1900 });
    await Task.Delay(2400);
    var fed = await raw.Player.GetInventoryAsync(new GetInventoryRequest { Session = session });
    Check("comeu: fome subiu e gastou 1 carne", fed.Food > hungry.Food && fed.Hotbar[3].Count == 4, $"{hungry.Food} → {fed.Food}, carne x{fed.Hotbar[3].Count}");

    await raw.Player.SelectSlotAsync(new SelectSlotRequest { Session = session, Slot = 1 });
    await Task.Delay(300);
    await raw.Player.LookAsync(new LookRequest { Session = session, Delta = new Rotation { Yaw = 0, Pitch = -10 - (await Me()).Rotation.Pitch }, DurationMs = 0 });
    await raw.Player.UseItemAsync(new UseItemRequest { Session = session, Hand = "main", HoldMs = 1100 });
    await Task.Delay(1600);
    var shot = await raw.Player.GetInventoryAsync(new GetInventoryRequest { Session = session });
    Check("atirou com o arco: gastou 1 flecha", shot.Hotbar[2].Count == 15, $"flechas x{shot.Hotbar[2].Count}");
    await raw.Player.SelectSlotAsync(new SelectSlotRequest { Session = session, Slot = 0 });
    await Cmd("/gamerule doMobSpawning true");
}

// ---------------------------------------------------------------- parceiro: equipamento e mineração (v0.3.4, protocolo 1.4)

async Task Parceiro()
{
    const string Sword = "minecraft:iron_sword", Pickaxe = "minecraft:stone_pickaxe", Bread = "minecraft:bread";
    const string RawIron = "minecraft:raw_iron", Cobble = "minecraft:cobblestone";
    static bool Empty(InventoryItem? i) => i is null || i.Id.Length == 0 || i.Count <= 0;
    static string Id(InventoryItem? i) => Empty(i) ? "-" : i!.Id;
    static string Inv(InventoryState i) =>
        $"mão={Id(i.MainHand)} sec={Id(i.OffHand)} armadura=[{string.Join(", ", i.Armor.Select(Id))}] mochila=[{string.Join(", ", i.Backpack.Select(b => $"{b.Id}x{b.Count}({b.Durability}/{b.MaxDurability})"))}]";
    static int Pack(InventoryState i, string id) => i.Backpack.Where(b => b.Id == id).Sum(b => b.Count);
    static bool Carries(InventoryState i, string id) => i.Hotbar.Concat(i.Backpack).Append(i.MainHand).Append(i.OffHand).Any(x => x is not null && x.Id == id && x.Count > 0);

    var origin = (await Me()).Position;
    await Cmd("/gamemode survival");
    await Cmd("/gamerule doMobSpawning false");
    await Cmd("/time set noon");

    // Arena no alto: piso de vidro e ar em volta, para nenhum minério natural entrar no raio da mineração (8 m).
    var x0 = Math.Floor(origin.X);
    var z0 = Math.Floor(origin.Z);
    const double y0 = 200;
    await Cmd($"/fill {x0 - 9} {y0 - 1} {z0 - 9} {x0 + 9} {y0 - 1} {z0 + 9} minecraft:glass");
    await Cmd($"/fill {x0 - 9} {y0} {z0 - 9} {x0 + 9} {y0 + 5} {z0 + 9} minecraft:air");
    await raw.Player.TeleportAsync(new TeleportRequest { Session = session, Position = P(x0 + 0.5, y0, z0 + 0.5), Rotation = new Rotation { Yaw = -90, Pitch = 0 } });
    await Task.Delay(800);
    await Cmd("/clear @s");
    await Cmd($"/give @s {Sword}");
    await Cmd($"/give @s {Pickaxe}");
    await Cmd($"/give @s {Bread}");
    await Task.Delay(600);
    var me = await Me();

    // Um companheiro NOVO (mãos e mochila vazias), 2 m à frente (+X), parado.
    var olds = (await raw.Companion.ListCompanionsAsync(new ListCompanionsRequest { Session = session })).Companions.Where(c => c.Name == "Parceiro E2E").ToList();
    foreach (var old in olds)
    {
        await raw.Companion.DespawnCompanionAsync(new DespawnCompanionRequest { Session = session, CompanionId = old.Ref.Id });
    }

    var comp = await Step("companheiro novo na arena", async () => await raw.Companion.SpawnCompanionAsync(new SpawnCompanionRequest { Session = session, Name = "Parceiro E2E", Position = P(x0 + 2.5, y0, z0 + 0.5) }), c => c!.Ref.Id);
    if (comp is null) return;
    var compId = comp.Ref.Id;
    await raw.Companion.ControlCompanionAsync(new ControlCompanionRequest { Session = session, CompanionId = compId, Stop = new CompanionStop() });
    await raw.Player.TeleportAsync(new TeleportRequest { Session = session, EntityId = compId, Position = P(x0 + 2.5, y0, z0 + 0.5) });
    await Task.Delay(600);

    async Task<InventoryState> CompInv() => await raw.Companion.GetCompanionInventoryAsync(new GetCompanionInventoryRequest { Session = session, CompanionId = compId });

    var start = await Step("GetCompanionInventory", CompInv, Inv);
    if (start is null) return;
    Check("companheiro novo: mãos e mochila vazias", Empty(start.MainHand) && start.Backpack.Count == 0, Inv(start));

    // Dar um item pelo caminho "agachado + clique": seleciona o slot, segura o Shift, mira nele e clica com o botão direito.
    async Task<Event?> GiveByClick(string item)
    {
        var inv = await raw.Player.GetInventoryAsync(new GetInventoryRequest { Session = session });
        var slot = inv.Hotbar.FirstOrDefault(h => h.Id == item)?.Slot ?? -1;
        if (slot < 0)
        {
            Check($"{item} na barra do jogador", false, string.Join(", ", inv.Hotbar.Select(h => h.Id)));
            return null;
        }

        await raw.Player.SelectSlotAsync(new SelectSlotRequest { Session = session, Slot = slot });
        await raw.Player.SetMovementAsync(new SetMovementRequest { Session = session, Sneak = true }); // duration 0 = até o próximo comando
        await Task.Delay(300);
        await raw.Player.LookAsync(new LookRequest { Session = session, EntityId = compId });
        await Task.Delay(150);
        var mark = EventCount();
        var use = await raw.Player.UseItemAsync(new UseItemRequest { Session = session, Hand = "main" });
        var got = await WaitEvent("companion.item_received", e => e.Data.TryGetValue("item", out var v) && v.StringValue == item, mark, TimeSpan.FromSeconds(5));
        await raw.Player.SetMovementAsync(new SetMovementRequest { Session = session }); // tudo zero = solta o Shift
        await Task.Delay(300);
        var after = await raw.Player.GetInventoryAsync(new GetInventoryRequest { Session = session });
        Check($"agachado + clique com {item}: companion.item_received (source=click, de mim para ele)",
            got is not null && got.Source?.Id == me.Ref.Id && got.Target?.Id == compId && Data(got).Contains("source=click"),
            got is null ? $"sem evento (use_item {use.Code} {use.Message})" : $"{Data(got)} source_id={got.Source?.Id} target_id={got.Target?.Id}");
        Check($"{item} saiu do inventário do jogador", !Carries(after, item), $"barra=[{string.Join(", ", after.Hotbar.Where(h => h.Id.Length > 0).Select(h => $"{h.Slot}:{h.Id}x{h.Count}"))}]");
        return got;
    }

    // 1. A espada: melhor arma → mão principal, equipada.
    var sword = await GiveByClick(Sword);
    Check("espada: slot=main, equipped=True", sword is not null && Data(sword).Contains("slot=main") && Data(sword).Contains("equipped=True"), sword is null ? "sem evento" : Data(sword));
    var inv1 = await CompInv();
    Check("inventário dele: espada na mão principal", Id(inv1.MainHand) == Sword, Inv(inv1));

    // 2. A picareta: ferramenta → mochila (ele usa na hora de minerar); a espada continua na mão.
    var pick = await GiveByClick(Pickaxe);
    Check("picareta: slot=backpack, equipped=False", pick is not null && Data(pick).Contains("slot=backpack") && Data(pick).Contains("equipped=False"), pick is null ? "sem evento" : Data(pick));
    var inv2 = await CompInv();
    Check("inventário dele: picareta na mochila, espada na mão", Pack(inv2, Pickaxe) == 1 && Id(inv2.MainHand) == Sword, Inv(inv2));

    // 3. O pão: comida → mochila.
    var bread = await GiveByClick(Bread);
    Check("pão: slot=backpack", bread is not null && Data(bread).Contains("slot=backpack"), bread is null ? "sem evento" : Data(bread));
    var inv3 = await CompInv();
    Check("inventário dele: pão na mochila, espada na mão", Pack(inv3, Bread) == 1 && Id(inv3.MainHand) == Sword, Inv(inv3));

    // 4. give sem item = o último item que ele recebeu e ainda carrega (o pão), NUNCA a espada da mão.
    var markGive = EventCount();
    var give = await raw.Companion.ControlCompanionAsync(new ControlCompanionRequest { Session = session, CompanionId = compId, Give = new CompanionGive { TargetId = me.Ref.Id } });
    var gave = await WaitEvent("companion.action_finished", e => Data(e).Contains("action=give"), markGive, TimeSpan.FromSeconds(15));
    Check("give sem item: concluído", give.Code == ResultCode.Ok && gave is not null && Data(gave).Contains("success=True"), gave is null ? $"{give.Code} {give.Message} (sem evento)" : Data(gave));
    await Task.Delay(1000); // o item chega ao inventário do jogador
    var mine1 = await raw.Player.GetInventoryAsync(new GetInventoryRequest { Session = session });
    var inv4 = await CompInv();
    Check("give sem item devolveu o pão", Carries(mine1, Bread) && Pack(inv4, Bread) == 0 && (gave is null || !gave.Data.ContainsKey("item") || gave.Data["item"].StringValue == Bread),
        $"jogador tem pão={Carries(mine1, Bread)}; ele: {Inv(inv4)}");
    Check("... e NÃO a espada", Id(inv4.MainHand) == Sword && !Carries(mine1, Sword), $"ele: {Inv(inv4)}; jogador tem espada={Carries(mine1, Sword)}");

    // 5. Mineração: 3 minérios de ferro e 3 pedras no chão, expostos ao lado do companheiro; um diamante adiante.
    for (var i = 0; i < 3; i++)
    {
        await Cmd($"/setblock {x0 + 1 + i} {y0} {z0 + 3} minecraft:iron_ore");
        await Cmd($"/setblock {x0 + 1 + i} {y0} {z0 - 3} minecraft:stone");
    }

    await Cmd($"/setblock {x0 + 6} {y0} {z0 + 1} minecraft:diamond_ore");
    await Task.Delay(400);

    // Protocolo 1.8: o jogo não escolhe mais o que minerar — o host manda quebrar CADA bloco (break_block).
    var minedOk = 0;
    for (var i = 0; i < 2; i++)
    {
        var markMine = EventCount();
        var target = new Vec3 { X = x0 + 1 + i, Y = y0, Z = z0 + 3 };
        var mineReply = await Step($"break_block iron_ore #{i + 1}", async () => await raw.Companion.ControlCompanionAsync(new ControlCompanionRequest { Session = session, CompanionId = compId, BreakBlock = new CompanionBreakBlock { Position = target, Collect = true } }), r => $"{r!.Code} {r.Message}");
        Check($"break_block #{i + 1} aceito", mineReply?.Code == ResultCode.Ok, mineReply is null ? "sem resposta" : $"{mineReply.Code} {mineReply.Message}");
        var mined = await WaitEvent("companion.action_finished", e => Data(e).Contains("action=break_block"), markMine, TimeSpan.FromSeconds(30));
        Check($"break_block #{i + 1}: success=True com drop de ferro", mined is not null && Data(mined).Contains("success=True") && Data(mined).Contains("raw_iron"), mined is null ? "sem evento" : Data(mined));
        if (mined is not null && Data(mined).Contains("success=True"))
        {
            minedOk++;
        }
    }

    await Task.Delay(800); // recolher o que caiu
    var inv5 = await CompInv();
    Check("raw_iron na mochila (≥ 2)", minedOk == 2 && Pack(inv5, RawIron) >= 2, Inv(inv5));
    Check("quebrou só o ferro pedido: nenhum pedregulho", Pack(inv5, Cobble) == 0, Inv(inv5));
    var pickNow = inv5.Backpack.FirstOrDefault(b => b.Id == Pickaxe);
    Check("a picareta gastou durabilidade", pickNow is not null && pickNow.MaxDurability > 0 && pickNow.Durability < pickNow.MaxDurability, pickNow is null ? "picareta sumiu da mochila" : $"{pickNow.Durability}/{pickNow.MaxDurability}");
    Check("depois de quebrar, voltou à espada", Id(inv5.MainHand) == Sword, Inv(inv5));

    // 6. Diamante com picareta de pedra: a regra do jogador — não quebra e diz o que falta.
    var markDiamond = EventCount();
    var diamond = await raw.Companion.ControlCompanionAsync(new ControlCompanionRequest { Session = session, CompanionId = compId, BreakBlock = new CompanionBreakBlock { Position = new Vec3 { X = x0 + 6, Y = y0, Z = z0 + 1 }, Collect = true } });
    var diamondEnd = diamond.Code == ResultCode.Ok
        ? await WaitEvent("companion.action_finished", e => Data(e).Contains("action=break_block"), markDiamond, TimeSpan.FromSeconds(20))
        : null;
    var needed = diamondEnd is not null && diamondEnd.Data.TryGetValue("needed", out var nv) ? nv.StringValue : "";
    Check("diamante sem picareta de ferro: success=False, reason=missing_tool", diamondEnd is not null && Data(diamondEnd).Contains("success=False") && Data(diamondEnd).Contains("reason=missing_tool"),
        diamondEnd is null ? $"{diamond.Code} {diamond.Message} (sem evento)" : Data(diamondEnd));
    Check("needed = picareta de ferro", needed.Contains("iron_pickaxe", StringComparison.Ordinal), $"needed={needed}");

    // 6b. As macros saíram do jogo: mine/explore/obtain/staircase respondem UNIMPLEMENTED.
    try
    {
        await raw.Companion.ControlCompanionAsync(new ControlCompanionRequest { Session = session, CompanionId = compId, Mine = new CompanionMine { Target = "minecraft:stone", Count = 1 } });
        Check("mine aposentado (1.8) responde UNIMPLEMENTED", false, "o bridge aceitou o mine");
    }
    catch (Grpc.Core.RpcException ex)
    {
        Check("mine aposentado (1.8) responde UNIMPLEMENTED", ex.StatusCode == Grpc.Core.StatusCode.Unimplemented, $"{ex.StatusCode} {ex.Status.Detail}");
    }

    var inv6 = await CompInv();
    Check("sem a ferramenta certa, nada de diamante", Pack(inv6, "minecraft:diamond") == 0, Inv(inv6));

    // 7. equip: um item que ele carrega vai para o slot pedido; "auto" escolhe a melhor arma; um que ele não tem = NOT_FOUND.
    var equipPick = await raw.Companion.ControlCompanionAsync(new ControlCompanionRequest { Session = session, CompanionId = compId, Equip = new CompanionEquip { Item = Pickaxe, Slot = "main" } });
    var inv7 = await CompInv();
    Check("equip picareta (main): OK com data slot/item e picareta na mão",
        equipPick.Code == ResultCode.Ok && equipPick.Data.TryGetValue("slot", out var es) && es.StringValue == "main" && Id(inv7.MainHand) == Pickaxe,
        $"{equipPick.Code} {equipPick.Message} [{string.Join(",", equipPick.Data.Select(kv => kv.Key + "=" + kv.Value))}] {Inv(inv7)}");
    var equipAuto = await raw.Companion.ControlCompanionAsync(new ControlCompanionRequest { Session = session, CompanionId = compId, Equip = new CompanionEquip { Slot = "auto" } });
    var inv8 = await CompInv();
    Check("equip automático (item vazio): a espada volta para a mão", equipAuto.Code == ResultCode.Ok && Id(inv8.MainHand) == Sword, $"{equipAuto.Code} {equipAuto.Message} {Inv(inv8)}");
    try
    {
        var missing = await raw.Companion.ControlCompanionAsync(new ControlCompanionRequest { Session = session, CompanionId = compId, Equip = new CompanionEquip { Item = "minecraft:diamond_sword", Slot = "main" } });
        Check("equip de um item que ele não tem: NOT_FOUND", missing.Code == ResultCode.NotFound, $"{missing.Code} {missing.Message}");
    }
    catch (RpcException ex)
    {
        Check("equip de um item que ele não tem: NOT_FOUND", ex.StatusCode == StatusCode.NotFound, $"{ex.StatusCode} {ex.Status.Detail}");
    }

    await raw.Companion.DespawnCompanionAsync(new DespawnCompanionRequest { Session = session, CompanionId = compId });
    await raw.Player.TeleportAsync(new TeleportRequest { Session = session, Position = origin });
    await Cmd("/gamerule doMobSpawning true");
}

async Task IaProject(string dir, string action, int seconds, string[] kv)
{
    static string Trunc(string? t) => t is null ? "" : (t.ReplaceLineEndings(" ") is var l && l.Length > 160 ? l[..157] + "..." : t.ReplaceLineEndings(" "));
    var gs = await client.GetSessionAsync(session);
    var log = new ModBridge.Scripting.ConsoleLog("e2e-ia", ModBridge.Scripting.ScriptLogLevel.Info);
    var calls = new List<ModBridge.Ai.AiCallRecord>();
    Action<ModBridge.Ai.AiCallRecord> onCall = r =>
    {
        lock (calls) calls.Add(r);
        Console.WriteLine($"  [IA] {r.Kind} {r.Source} {r.Profile}->{r.Model} {r.Outcome} {r.Elapsed.TotalMilliseconds:F0} ms img={r.ImageCount} ttft={r.Metrics?.TimeToFirstTokenMs:F0} ms prompt={r.Metrics?.PromptTokens} reuso={r.Metrics?.ReusedTokens} tok={r.Metrics?.GeneratedTokens} ferramentas={r.ToolCalls.Count}: {Trunc(r.Response)}{(r.Error is null ? "" : " ERRO " + r.Error)}");
        foreach (var t in r.ToolCalls) Console.WriteLine($"       ferramenta {t.Name}({Trunc(t.ArgumentsJson)}) -> {Trunc(t.Result)}");
    };
    ModBridge.Ai.AiTrace.Recorded += onCall;
    var cycles = new List<ModBridge.Scripting.BrainCycleInfo>();
    var state = Path.Combine(Path.GetTempPath(), "mb-e2e-ia-state", Path.GetFileName(Path.GetFullPath(dir)));
    await using var host = new ModBridge.Scripting.ProjectHost(client, gs, new ModBridge.Scripting.ProjectHostOptions { ProjectDirectory = dir, WatchForChanges = false, Log = log, StateDirectory = state });
    host.BrainCycleCompleted += (_, c) =>
    {
        lock (cycles) cycles.Add(c);
        Console.WriteLine($"  [cérebro] {c.Brain} #{c.Number} {c.TriggerKind}{(c.EventType is null ? "" : ":" + c.EventType)} -> {c.Outcome} pensar {c.ThinkTime.TotalMilliseconds:F0} ms agir {c.ActTime.TotalMilliseconds:F0} ms: {Trunc(c.Decision)}{(c.Error is null ? "" : " ERRO " + c.Error)}");
    };
    var build = await host.StartAsync();
    Check("projeto compilou e iniciou", build.Success, $"v{build.Version}, {build.Components.Count} componentes: " + string.Join(", ", build.Components.Select(c => $"{c.Kind}:{c.Name}")));
    using var loop = new CancellationTokenSource();
    var pump = host.PumpEventsAsync(loop.Token);
    var tick = host.RunTickLoopAsync(TimeSpan.FromMilliseconds(50), 0, loop.Token);
    if (!string.IsNullOrEmpty(action))
    {
        var actionArgs = ModBridge.Scripting.ActionArgs.Of(kv.Select(p => p.Split('=', 2)).Select(p => (p[0], (object?)(p.Length > 1 ? p[1] : ""))).ToArray());
        await Step($"ação {action}", async () => { var sw = Stopwatch.StartNew(); await host.RunActionAsync(action, actionArgs); return $"{sw.ElapsedMilliseconds} ms"; });
    }
    await Task.Delay(TimeSpan.FromSeconds(seconds));
    loop.Cancel();
    try { await Task.WhenAll(pump, tick); } catch (Exception) { }
    await host.StopAsync();
    ModBridge.Ai.AiTrace.Recorded -= onCall;
    Check("sem erros de script", host.ErrorCount == 0, $"erros={host.ErrorCount}");
    lock (cycles) Console.WriteLine($"  ciclos: {cycles.Count} " + string.Join(", ", cycles.GroupBy(c => c.Outcome).Select(g => $"{g.Key}={g.Count()}")));
    lock (calls) Console.WriteLine($"  chamadas de IA: {calls.Count} " + string.Join(", ", calls.GroupBy(c => c.Outcome).Select(g => $"{g.Key}={g.Count()}")));
}

// O parceiro autônomo do começo, sem nada: defende o dono desarmado e trabalhando longe, faz a espada de pedra e defende
// de novo. O tempo de cada defesa é do monstro aparecer (a ~5 blocos do jogador) até o primeiro golpe do parceiro nele.
async Task Autonomo(string dir, int seconds, string? png, bool fights = true)
{
    var gs = await client.GetSessionAsync(session);
    // O jogador fica parado: sem isto, ele morre no meio (precisa de cheats no mundo). Os monstros continuam mirando nele.
    foreach (var cmd in new[] { "/kill @e[type=minecraft:husk]", "/kill @e[type=modbridge:companion]", "/effect give @s minecraft:resistance infinite 4", "/effect give @s minecraft:saturation infinite 0", $"/execute as @p positioned {Environment.GetEnvironmentVariable("MB_E2E_XZ") ?? "-17 ~ 8"} positioned over motion_blocking_no_leaves run tp @s ~ ~ ~" })
        try { await gs.Player.ChatAsync(cmd); } catch (ModBridgeException e) { Console.WriteLine($"  {cmd}: {e.Message}"); }
    var log = new ModBridge.Scripting.ConsoleLog("e2e-auto", ModBridge.Scripting.ScriptLogLevel.Info);
    var state = Path.Combine(Path.GetTempPath(), "mb-e2e-auto-state", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
    await using var host = new ModBridge.Scripting.ProjectHost(client, gs, new ModBridge.Scripting.ProjectHostOptions { ProjectDirectory = dir, WatchForChanges = false, Log = log, StateDirectory = state });
    var build = await host.StartAsync();
    Check("projeto compilou e iniciou", build.Success, $"v{build.Version}");
    using var loop = new CancellationTokenSource();
    var pump = host.PumpEventsAsync(loop.Token);
    var tick = host.RunTickLoopAsync(TimeSpan.FromMilliseconds(50), 0, loop.Token);
    var total = Stopwatch.StartNew();
    var lastWork = "";
    ModBridge.Voxels.VoxelJobs.Progressed += (_, p) =>
    {
        var line = p.Kind == "thought" ? "pensou: " + p.Message : p.Message;
        if (line != lastWork) Console.WriteLine($"  [{total.Elapsed.TotalSeconds:F0}s] {lastWork = line}");
    };

    async Task<EntityState?> Partner() => (await gs.Companions.ListAsync()).FirstOrDefault();
    async Task<bool> Until(Func<Task<bool>> done, double limit)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < limit)
        {
            try { if (await done()) return true; }
            catch (ModBridgeException e) { Console.WriteLine("  (jogo sem resposta: " + e.Message + ")"); }
            await Task.Delay(250);
        }
        return false;
    }

    async Task Defend(string name)
    {
        var player = await gs.Player.GetAsync();
        var before = await Partner();
        if (before is null) { Check(name, false, "sem parceiro"); return; }
        var foe = await gs.World.SpawnEntityAsync("minecraft:husk", P(player.Position.X + 4, player.Position.Y + 1, player.Position.Z + 3));
        var sw = Stopwatch.StartNew();
        double? hit = null;
        await Until(() =>
        {
            lock (events)
                if (events.Any(e => e.Type == "entity.damaged" && e.Source?.Id == foe.Id && e.Target?.Id == before.Id)) hit = sw.Elapsed.TotalSeconds;
            return Task.FromResult(hit is not null);
        }, 25);
        Check(name, hit is not null, $"parceiro a {Dist(before.Position, player.Position):F1} m do dono; 1º golpe: {(hit is { } h ? h.ToString("F1") + " s" : "nenhum em 25 s")}");
        await Until(async () => await gs.Npcs.TryGetAsync(foe.Id) is not { Alive: true }, 15);
        try { await gs.World.DespawnAsync(foe.Id); } catch (ModBridgeException) { }
        await Task.Delay(4000);
    }

    async Task<bool> Has(string id) => await Partner() is { } c && Held(await gs.Companions.GetInventoryAsync(c.Id), id) > 0;
    static long Held(InventoryState inv, string id) => ModBridge.Voxels.VoxelGame.Carried(inv).Where(i => i.Id == id).Sum(i => (long)i.Count); // CountOf é por categoria

    try { await gs.World.SetTimeAsync(60_000); } catch (ModBridgeException e) { Console.WriteLine("  hora: " + e.Message); }
    Check("parceiro chegou", await Until(async () => await Partner() is not null, 40), $"{total.Elapsed.TotalSeconds:F0} s");
    await Task.Delay(6000);
    if (png is null)
    {
    if (fights) await Defend("defende perto, desarmado");
    var away = fights && await Until(async () => await Partner() is { } c && Dist(c.Position, (await gs.Player.GetAsync()).Position) > 14, 90);
    if (away) await Defend("defende vindo de longe"); else if (fights) Console.WriteLine("  (não se afastou 14 m em 90 s: caso de longe não medido)");
    var peek = -100.0;
    var sword = await Until(async () =>
    {
        if (total.Elapsed.TotalSeconds - peek > 15 && await Partner() is { } c)
        {
            peek = total.Elapsed.TotalSeconds;
            var bag = ModBridge.Voxels.VoxelGame.Carried(await gs.Companions.GetInventoryAsync(c.Id)).Select(i => $"{i.Count} {i.Id[(i.Id.IndexOf(':') + 1)..]}");
            Console.WriteLine($"  [{peek:F0}s] {Fmt(c.Position)} vida {c.Health:F0}/{c.MaxHealth:F0}: {string.Join(", ", bag)}");
        }
        return await Has("minecraft:stone_sword");
    }, Math.Max(30, seconds - total.Elapsed.TotalSeconds));
    Check("fez a espada de pedra", sword, $"{total.Elapsed.TotalSeconds:F0} s desde o começo");
    if (await Partner() is { } last)
        Console.WriteLine("  mochila: " + string.Join(", ", ModBridge.Voxels.VoxelGame.Carried(await gs.Companions.GetInventoryAsync(last.Id)).Select(i => $"{i.Count} {i.Id}")));
    if (sword) await Defend("defende com a espada");
    }
    else if (png.Length == 0) await Gift();
    else await Together(png);

    // Ele trabalhando por conta própria, ganha 3 barras de ferro e 2 gravetos: larga a lista e faz a picareta de ferro.
    async Task Gift()
    {
        await Task.Delay(6000);
        foreach (var (item, count) in new[] { ("iron_ingot", 3), ("stick", 2) })
            await gs.Player.ChatAsync($"/execute at @n[type=modbridge:companion] run summon minecraft:item ~ ~0.3 ~ {{Item:{{id:\"minecraft:{item}\",count:{count}}}}}");
        var sw = Stopwatch.StartNew();
        Check("faz a picareta de ferro com o que ganhou", await Until(() => Has("minecraft:iron_pickaxe"), 80), $"{sw.Elapsed.TotalSeconds:F0} s depois de ganhar");
        if (await Partner() is { } c)
            Console.WriteLine("  mochila: " + string.Join(", ", ModBridge.Voxels.VoxelGame.Carried(await gs.Companions.GetInventoryAsync(c.Id)).Select(i => $"{i.Count} {i.Id}")));
        // A voz, com a IA no ar e o bridge aberto com MODBRIDGE_AUDIO_KEY: sem a tecla e sem o nome, não é com ele; com a tecla, é.
        if (Environment.GetEnvironmentVariable("MODBRIDGE_AUDIO_KEY") is { Length: > 0 } key)
            foreach (var pressed in new[] { false, true })
            {
                lock (events) events.Clear();
                await new ModBridge.Protocol.V1.Listening.ListeningClient(client.Raw.CallInvoker).PublishHeardAsync(
                    new HeardSpeech { Source = ListenSource.Microphone, Session = gs.Id, Text = "o que você acha desse lugar?", Confidence = 0.9f, Language = "pt", PushToTalk = pressed },
                    new Grpc.Core.Metadata { { "x-modbridge-audio-key", key } });
                Console.WriteLine($"  [{total.Elapsed.TotalSeconds:F0}s] falei {(pressed ? "com" : "sem")} a tecla");
                await Task.Delay(pressed ? 15000 : 6000);
            }
    }

    async Task Together(string shot)
    {
    // Ficar para trás: ~40 m vem correndo; ~90 m teleporta. "Segura" a autonomia para medir só o seguir.
    await gs.Player.ChatAsync("fica comigo");
    await Until(async () => await Partner() is { } c && Dist(c.Position, (await gs.Player.GetAsync()).Position) < 8, 60);

    // Chão: tipos diferentes, sem ninguém ter jogado; e a mochila aberta pelo dono (agachado, mão vazia), com print.
    var types = new[] { "diamond", "string", "bone", "apple", "gunpowder", "feather", "leather", "arrow", "flint", "paper" };
    foreach (var t in types)
        await gs.Player.ChatAsync($"/execute at @n[type=modbridge:companion] run summon minecraft:item ~ ~0.3 ~ {{Item:{{id:\"minecraft:{t}\",count:2}}}}");
    var got = 0;
    await Until(async () => await Partner() is { } c && await gs.Companions.GetInventoryAsync(c.Id) is { } inv && (got = types.Count(t => Held(inv, "minecraft:" + t) >= 2)) == types.Length, 8);
    Check("pega do chão ao encostar", got == types.Length, $"{got} de {types.Length} tipos");
    if (await Partner() is { } near2)
    {
        await gs.Player.SetMovementAsync(0, sneak: true, duration: TimeSpan.FromSeconds(3));
        await gs.Player.LookAtEntityAsync(near2.Id, duration: TimeSpan.Zero);
        await Task.Delay(400);
        await gs.Player.UseItemAsync();
        await Task.Delay(1200);
        await Shot("Minecraft", shot);
    }
    await gs.Player.SetMovementAsync(0);

    foreach (var (name, meters, limit) in new[] { ("alcança correndo (40 m)", -40.0, 30.0), ("teleporta (90 m)", 90.0, 15.0) })
    {
        var left = (await Partner())?.Position;
        await gs.Player.ChatAsync($"/execute as @p at @s positioned ~{(int)meters} ~ ~ positioned over motion_blocking run tp @s ~ ~ ~");
        await Task.Delay(100);
        var sw = Stopwatch.StartNew();
        var start = left is null ? -1 : Dist(left, (await gs.Player.GetAsync()).Position); // de onde ele estava: o teleporte é na hora
        var trail = new List<string>();
        var near = await Until(async () =>
        {
            if (await Partner() is not { } c) return false;
            var d = Dist(c.Position, (await gs.Player.GetAsync()).Position);
            if (trail.Count < sw.Elapsed.TotalSeconds) trail.Add($"{d:F0}m@{Fmt(c.Position)}");
            return d < 9;
        }, limit);
        Console.WriteLine("  " + string.Join(" ", trail));
        Check(name, near && start > Math.Abs(meters) / 2, $"estava a {start:F0} m; perto em {sw.Elapsed.TotalSeconds:F1} s");
        await Task.Delay(3000);
    }

    }
    loop.Cancel();
    try { await Task.WhenAll(pump, tick); } catch (Exception) { }
    await host.StopAsync();
    Check("sem erros de script", host.ErrorCount == 0, $"erros={host.ErrorCount}");
}

async Task Gamepad()
{
    var status = await raw.Input.GetInputStatusAsync(new GetInputStatusRequest());
    Check("gamepad disponível", status.Gamepad, $"driver={status.GamepadDriverVersion} reason={status.GamepadReason}");
    if (!status.Gamepad) return;
    var req = new SendGamepadRequest { PadIndex = 0, HoldMs = 3000, ReleaseAfter = true, State = new GamepadState { LeftY = 1 } };
    req.State.Buttons.Add("A");
    await Step("SendGamepad A + analógico", async () => await raw.Input.SendGamepadAsync(req), r => r!.Code.ToString());
}

static void WritePng(string path, int w, int h, int stride, byte[] bgra)
{
    using var raw = new MemoryStream();
    for (int y = 0; y < h; y++)
    {
        raw.WriteByte(0);
        for (int x = 0; x < w; x++)
        {
            int i = y * stride + x * 4;
            raw.WriteByte(bgra[i + 2]); raw.WriteByte(bgra[i + 1]); raw.WriteByte(bgra[i]);
        }
    }
    using var fs = File.Create(path);
    fs.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
    var ihdr = new byte[13];
    BinaryPrimitives.WriteInt32BigEndian(ihdr, w); BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), h);
    ihdr[8] = 8; ihdr[9] = 2;
    Chunk(fs, "IHDR", ihdr);
    using var z = new MemoryStream();
    using (var zs = new ZLibStream(z, CompressionLevel.Fastest, true)) { raw.Position = 0; raw.CopyTo(zs); }
    Chunk(fs, "IDAT", z.ToArray());
    Chunk(fs, "IEND", []);
}

static void Chunk(Stream s, string type, byte[] data)
{
    Span<byte> len = stackalloc byte[4];
    BinaryPrimitives.WriteInt32BigEndian(len, data.Length);
    s.Write(len);
    var t = System.Text.Encoding.ASCII.GetBytes(type);
    s.Write(t); s.Write(data);
    uint crc = Crc(t, data);
    BinaryPrimitives.WriteUInt32BigEndian(len, crc);
    s.Write(len);
}

static uint Crc(byte[] a, byte[] b)
{
    uint c = 0xFFFFFFFF;
    foreach (var arr in new[] { a, b })
        foreach (var x in arr)
        {
            c ^= x;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        }
    return c ^ 0xFFFFFFFF;
}
