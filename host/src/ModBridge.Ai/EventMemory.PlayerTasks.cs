using System.Globalization;
using System.Text;
using ModBridge.Sdk;

namespace ModBridge.Ai;

/// <summary>
/// Protocolo 1.7: frases curtas (pt-BR) para os eventos do piloto automático do jogador
/// (<c>player.task_progress</c> e <c>player.task_finished</c>).
/// </summary>
public sealed partial class EventMemory
{
    /// <summary>Ex.: <c>Steve (andar): 2/5 (40%)</c>.</summary>
    private string DescribePlayerTaskProgress(GameEvent e, string src)
    {
        var sb = new StringBuilder(Who(src, "o jogador"));
        if (e.GetString("action") is { Length: > 0 } action)
        {
            sb.Append(" (").Append(PlayerTaskText(action)).Append(')');
        }

        var detail = e.GetString("detail") is { Length: > 0 } d ? d.ReplaceLineEndings(" ") : null;
        var step = e.GetString("step") is { Length: > 0 } st ? st : null;
        sb.Append(": ").Append(detail ?? step ?? "trabalhando");
        if (e.GetDouble("progress") is { } progress && double.IsFinite(progress))
        {
            var percent = (int)Math.Round(Math.Clamp(progress, 0, 1) * 100);
            sb.Append(" (").Append(percent.ToString(CultureInfo.InvariantCulture)).Append("%)");
        }

        return sb.ToString();
    }

    /// <summary>
    /// Ex.: <c>Steve chegou (andar)</c>, <c>Steve quebrou mock:iron_ore e pegou mock:raw_iron x1</c>,
    /// <c>Steve não conseguiu minerar: falta stone_pickaxe</c>.
    /// </summary>
    private string DescribePlayerTaskFinished(GameEvent e, string src)
    {
        var who = Who(src, "o jogador");
        var action = e.GetString("action") ?? string.Empty;
        if (e.GetBool("success") == false)
        {
            var reason = e.GetString("reason") is { Length: > 0 } r ? r : "falhou";
            var why = reason switch
            {
                PlayerTaskReasons.MissingTool when e.GetString("needed") is { Length: > 0 } needed => "falta " + needed,
                PlayerTaskReasons.Stuck => "ficou preso",
                PlayerTaskReasons.TooFar => "longe demais",
                PlayerTaskReasons.NotHungry => "sem fome",
                PlayerTaskReasons.NoFood => "sem comida",
                PlayerTaskReasons.NothingFound => "nada por perto",
                PlayerTaskReasons.InventoryFull => "inventário cheio",
                PlayerTaskReasons.Protected => "bloco protegido",
                PlayerTaskReasons.Stopped => "parado",
                PlayerTaskReasons.Interrupted => "interrompido",
                PlayerTaskReasons.Timeout => "demorou demais",
                _ => reason,
            };
            return $"{who} não conseguiu {PlayerTaskText(action)}: {why}";
        }

        switch (action)
        {
            case PlayerTaskActions.Walk:
            {
                var where = e.GetVec3("position") is { } p ? " em " + p.Format(1) : "";
                return $"{who} chegou{where} (andar)";
            }

            case PlayerTaskActions.MineBlock:
            {
                var sb = new StringBuilder(who).Append(" quebrou ")
                    .Append(e.GetString("block") is { Length: > 0 } block ? block : "um bloco");
                if (e.GetString("drop") is { Length: > 0 } drop)
                {
                    sb.Append(e.GetBool("collected") == false ? " (caiu " : " e pegou ").Append(drop);
                    if (e.GetBool("collected") == false)
                    {
                        sb.Append(')');
                    }
                }

                return sb.ToString();
            }

            case PlayerTaskActions.Collect:
            {
                var items = e.GetStringList("items");
                return items.Count > 0 ? $"{who} coletou {string.Join(", ", items)}" : $"{who} coletou o que havia";
            }

            case PlayerTaskActions.Eat:
            {
                var sb = new StringBuilder(who).Append(" comeu ")
                    .Append(e.GetString("item") is { Length: > 0 } item ? item : "algo");
                if (e.GetDouble("food") is { } food)
                {
                    sb.Append(" (fome ").Append(FormatNumber(food)).Append(')');
                }

                return sb.ToString();
            }

            default:
                return $"{who} terminou {PlayerTaskText(action)}";
        }
    }

    /// <summary>Nome da ação do piloto automático em pt-BR (o nome cru se desconhecida).</summary>
    private static string PlayerTaskText(string action) => action switch
    {
        PlayerTaskActions.Path => "caminho",
        PlayerTaskActions.Walk => "andar",
        PlayerTaskActions.MineBlock => "minerar",
        PlayerTaskActions.Place => "colocar",
        PlayerTaskActions.Eat => "comer",
        PlayerTaskActions.Collect => "coletar",
        PlayerTaskActions.Craft => "fabricar",
        PlayerTaskActions.Smelt => "fundir",
        PlayerTaskActions.Scan => "procurar",
        PlayerTaskActions.Stop => "parar",
        "" => "a tarefa",
        _ => action,
    };
}
