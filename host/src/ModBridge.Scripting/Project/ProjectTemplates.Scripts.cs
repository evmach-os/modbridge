using System.Text;

namespace ModBridge.Scripting;

public static partial class ProjectTemplates
{
    /// <summary>Modelo de um arquivo em Lua ou TypeScript (o nome é o do arquivo).</summary>
    private static string ScriptTemplate(string kind, string name, string? eventType, bool lua)
    {
        var action = ToActionName(name);
        var type = string.IsNullOrWhiteSpace(eventType) ? "*" : eventType.Trim();
        return (kind, lua) switch
        {
            (Main, true) => $$"""
                -- {{name}}: ação principal. onStart ao carregar (e a cada vez que você salva), onTick a cada tique, onStop ao parar.
                -- Variáveis do arquivo se perdem ao recarregar: o que precisa ficar vai em ctx.state.
                return component({
                  onStart = function(ctx)
                    ctx.state.set("inicios", ctx.state.get("inicios", 0) + 1)
                    ctx.log.info("{{name}} iniciado no jogo " .. ctx.session.game)
                  end,

                  -- onTick = function(ctx)
                  --   if ctx.time.every("aviso", 5000) then ctx.log.info("mais 5 segundos") end
                  -- end,
                })

                """,
            (Main, false) => $$"""
                // {{name}}: ação principal. onStart ao carregar (e a cada vez que você salva), onTick a cada tique, onStop ao parar.
                // Variáveis do arquivo se perdem ao recarregar: o que precisa ficar vai em ctx.state.
                export default component({
                  async onStart(ctx) {
                    ctx.state.set("inicios", ctx.state.get("inicios", 0) + 1);
                    ctx.log.info(`{{name}} iniciado no jogo ${ctx.session.game}`);
                  },

                  // onTick(ctx) {
                  //   if (ctx.time.every("aviso", 5000)) ctx.log.info("mais 5 segundos");
                  // },
                });

                """,
            (Event, true) => $$"""
                -- {{name}}: ação de evento "{{type}}".
                {{About(type, "-- ")}}return event("{{type}}", function(ctx, e)
                  ctx.log.info(e.type .. ": origem=" .. e.sourceId .. " alvo=" .. e.targetId)
                end)

                """,
            (Event, false) => $$"""
                // {{name}}: ação de evento "{{type}}".
                {{About(type, "// ")}}export default event("{{type}}", async (ctx, e) => {
                  ctx.log.info(`${e.type}: origem=${e.sourceId} alvo=${e.targetId}`);
                });

                """,
            (SyncAction, true) => $$"""
                -- {{name}}: ação síncrona. Chame com ctx.actions.run("{{action}}"). Roda inteira no tique, sem esperar o jogo:
                -- chamadas que esperam vão dentro de ctx.fire(function(ctx) ... end).
                return action("{{action}}", function(ctx, args)
                  ctx.log.info("{{action}}: " .. (args.mensagem or "olá"))
                end, { sync = true, description = "Descreva aqui o que a ação faz." })

                """,
            (SyncAction, false) => $$"""
                // {{name}}: ação síncrona. Chame com ctx.actions.run("{{action}}"). Roda inteira no tique, sem esperar o jogo:
                // chamadas que esperam vão dentro de ctx.fire(async (ctx) => { ... }).
                export default action("{{action}}", (ctx, args) => {
                  ctx.log.info(`{{action}}: ${args.mensagem ?? "olá"}`);
                }, { sync: true, description: "Descreva aqui o que a ação faz." });

                """,
            (AsyncAction, true) => $$"""
                -- {{name}}: ação assíncrona. Chame com ctx.actions.run("{{action}}"). Pode esperar o jogo e durar vários tiques.
                return action("{{action}}", function(ctx, args)
                  for i = 1, args.passos or 3 do
                    ctx.log.info("{{action}}: passo " .. i)
                    ctx.sleep(1000)
                  end
                end, { description = "Descreva aqui o que a ação faz." })

                """,
            (AsyncAction, false) => $$"""
                // {{name}}: ação assíncrona. Chame com ctx.actions.run("{{action}}"). Pode esperar o jogo e durar vários tiques.
                export default action("{{action}}", async (ctx, args) => {
                  for (let i = 1; i <= (args.passos ?? 3); i++) {
                    ctx.log.info(`{{action}}: passo ${i}`);
                    await ctx.sleep(1000);
                  }
                }, { description: "Descreva aqui o que a ação faz." });

                """,
            (Brain, true) => $$"""
                -- {{name}}: cérebro (IA local). A cada ciclo, perceive monta o que a IA vê, a IA decide no formato de decision e act age.
                return component({
                  brain = "{{action}}",
                  everyMs = 3000,
                  wakeOn = { "player.chat" },
                  system = "Você controla um personagem do jogo. Responda só com a decisão.",
                  decision = { acao = { "esperar", "falar" }, fala = "string?: o que dizer" },

                  perceive = function(ctx, p)
                    p.context()
                    p.prompt("Decida o que fazer agora.")
                  end,

                  act = function(ctx, d)
                    ctx.log.info("decisão: " .. d.acao .. " " .. (d.fala or ""))
                  end,
                })

                """,
            (Brain, false) => $$"""
                // {{name}}: cérebro (IA local). A cada ciclo, perceive monta o que a IA vê, a IA decide no formato de decision e act age.
                export default component({
                  brain: "{{action}}",
                  everyMs: 3000,
                  wakeOn: ["player.chat"],
                  system: "Você controla um personagem do jogo. Responda só com a decisão.",
                  decision: { acao: ["esperar", "falar"], fala: "string?: o que dizer" },

                  perceive(ctx, p) {
                    p.context();
                    p.prompt("Decida o que fazer agora.");
                  },

                  async act(ctx, d) {
                    ctx.log.info(`decisão: ${d.acao} ${d.fala ?? ""}`);
                  },
                });

                """,
            (Reflex, true) => $$"""
                -- {{name}}: reflexo. Age a cada tique, com ou sem IA, e aprende com o que acontece depois (painel Aprendizado).
                return component({
                  reflex = "{{action}}",
                  tickMs = 150,

                  configure = function(ctx, r)
                    -- O que ler do jogo (nil = nada a perceber agora).
                    r.sense(function(ctx) return nil end)
                    r.category("ameaca", function(ctx, s) return s.ameaca end, "ameaça")

                    r.action("recuar", "afasta-se da ameaça")
                      .when(function(ctx, s) return s.ameaca ~= nil end)
                      .run(function(ctx, s) ctx.log.info("recuar") end)

                    -- Recompensa: + é bom, - é ruim.
                    r.impact("levei_dano", "eu levo dano").on("entity.damaged").victim("self").perAmount(-0.5)
                  end,
                })

                """,
            (Reflex, false) => $$"""
                // {{name}}: reflexo. Age a cada tique, com ou sem IA, e aprende com o que acontece depois (painel Aprendizado).
                export default component({
                  reflex: "{{action}}",
                  tickMs: 150,

                  configure(ctx, r) {
                    // O que ler do jogo (null = nada a perceber agora).
                    r.sense(async (ctx) => null);
                    r.category("ameaca", (ctx, s) => s.ameaca, "ameaça");

                    r.action("recuar", "afasta-se da ameaça")
                      .when((ctx, s) => s.ameaca != null)
                      .run((ctx, s) => ctx.log.info("recuar"));

                    // Recompensa: + é bom, - é ruim.
                    r.impact("levei_dano", "eu levo dano").on("entity.damaged").victim("self").perAmount(-0.5);
                  },
                });

                """,
            (Connection, true) => $$"""
                -- {{name}}: quando o jogo conecta (também depois de salvar) e quando cai.
                return component({
                  onConnected = function(ctx) ctx.log.info("conectado: " .. ctx.session.game) end,
                  onDisconnected = function(ctx, reason) ctx.log.info("desconectado: " .. reason) end,
                })

                """,
            (Connection, false) => $$"""
                // {{name}}: quando o jogo conecta (também depois de salvar) e quando cai.
                export default component({
                  onConnected(ctx) { ctx.log.info(`conectado: ${ctx.session.game}`); },
                  onDisconnected(ctx, reason) { ctx.log.info(`desconectado: ${reason}`); },
                });

                """,
            (Shared, true) => $$"""
                -- {{name}}: código comum. Use com: local {{name}} = require("Compartilhado.{{name}}")
                local {{name}} = {}

                function {{name}}.limitar(valor, minimo, maximo)
                  return math.max(minimo, math.min(maximo, valor))
                end

                return {{name}}

                """,
            (Shared, false) => $$"""
                // {{name}}: código comum. Use com: import { limitar } from "../Compartilhado/{{name}}";
                export function limitar(valor: number, minimo: number, maximo: number): number {
                  return Math.max(minimo, Math.min(maximo, valor));
                }

                """,
            _ => throw new ArgumentException($"Tipo de modelo desconhecido: '{kind}'. Use: {string.Join(", ", Kinds)}.", nameof(kind)),
        };
    }

    private static string About(string eventType, string comment)
    {
        var text = new StringBuilder();
        if (EventCatalog.Find(eventType) is { } info)
        {
            text.Append(comment).Append(info.Description).Append('\n');
            if (info.DataKeys.Count > 0)
            {
                text.Append(comment).Append("e.data: ").AppendJoin(", ", info.DataKeys).Append('\n');
            }
        }

        return text.ToString();
    }
}
