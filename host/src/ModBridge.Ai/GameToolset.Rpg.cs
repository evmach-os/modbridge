using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using ModBridge.Sdk;
using Vec3 = ModBridge.Protocol.V1.Vec3;

namespace ModBridge.Ai;

/// <summary>
/// Protocolo 1.9 (CONTRACTS §22): as ferramentas genéricas de companheira humana e RPGs. Cada uma só aparece se a
/// capacidade dela foi declarada — <c>esperar</c> (<c>companion.control</c>), <c>interagir</c>
/// (<c>companion.interact</c>), <c>usar_habilidade</c> (<c>companion.abilities</c>) e <c>mudar_aparencia</c>
/// (<c>companion.appearance</c>) para a companheira; <c>ativar</c> (<c>player.autopilot</c>) para o jogador (Player
/// IA). As listas de <c>usar_habilidade</c> e <c>mudar_aparencia</c> vêm dos <c>params</c> da capacidade
/// (<c>list</c> e <c>avatars</c>) e viram <c>enum</c> no esquema, lido de novo a cada pedido.
/// </summary>
public sealed partial class GameToolset
{
    private void AddCompanionRpgTools(string id)
    {
        var s = _session;
        Define<WaitArgs>(
            "esperar",
            CapabilityNames.CompanionControl,
            "Espera: fica parada onde está (ou vai até x, y, z e para lá). passear = true: passeia à toa e usa móveis num "
            + "raio (raio em metros; vazio = o padrão do jogo). Vale até outra ordem (seguir, andar_ate, parar).",
            async (a, ct) =>
            {
                var position = PointOrNull(a.X, a.Y, a.Z);
                var radius = a.Radius is { } r && double.IsFinite(r) && r > 0 ? r : 0;
                await s.Companions.WaitAsync(id, a.Sandbox ?? false, radius, position, ct).ConfigureAwait(false);
                var where = position is null ? "aqui" : $"em {Point(position.X, position.Y, position.Z)}";
                return a.Sandbox == true ? $"ok: esperando {where}, passeando por perto" : $"ok: esperando {where}";
            });
        Define<InteractArgs>(
            "interagir",
            CapabilityNames.CompanionInteract,
            "Usa um objeto como o jogador faria (abre/fecha porta, puxa alavanca, abre baú, revista corpo): entityId do "
            + "objeto OU o ponto (x, y, z); tudo vazio = o mais perto à sua frente. O resultado chega depois "
            + "(companion.action_finished).",
            async (a, ct) =>
            {
                var target = Blank(a.EntityId);
                var position = PointOrNull(a.X, a.Y, a.Z);
                await s.Companions.InteractAsync(id, target, position, ct).ConfigureAwait(false);
                var what = target ?? (position is null ? "o objeto à frente" : Point(position.X, position.Y, position.Z));
                return $"ok: indo usar {what}";
            });
        Define<AbilityArgs>(
            "usar_habilidade",
            CapabilityNames.CompanionAbilities,
            "Usa uma habilidade sua (feitiço, grito, poção) pelo nome (habilidade). Alvo: targetId OU o ponto (x, y, z); "
            + "vazio = você mesma (cura) ou o alvo do combate. O resultado chega depois (companion.action_finished).",
            async (a, ct) =>
            {
                var choices = CapabilityChoices(s, CapabilityNames.CompanionAbilities, "list");
                var ability = Blank(a.Ability);
                if (ability is null)
                {
                    return choices.Count == 0 ? "erro: informe habilidade" : $"erro: informe habilidade ({string.Join(", ", choices)})";
                }

                if (choices.Count > 0)
                {
                    var matched = MatchChoice(choices, ability);
                    if (matched is null)
                    {
                        return $"erro: a habilidade \"{ability}\" não existe; use {string.Join(", ", choices)}";
                    }

                    ability = matched;
                }

                var target = Blank(a.TargetId);
                var position = PointOrNull(a.X, a.Y, a.Z);
                await s.Companions.UseAbilityAsync(id, ability, target, position, ct).ConfigureAwait(false);
                return $"ok: usando {ability}" + (target is null ? "" : $" em {target}");
            },
            schemaProvider: () => ChoiceSchema(s, CapabilityNames.CompanionAbilities, "list", "habilidade", withTarget: true));
        Define<AppearanceArgs>(
            "mudar_aparencia",
            CapabilityNames.CompanionAppearance,
            "Troca a sua aparência (roupa/avatar) quando o dono pedir. aparencia: um dos nomes aceitos; \"default\" = a "
            + "padrão.",
            async (a, ct) =>
            {
                var choices = CapabilityChoices(s, CapabilityNames.CompanionAppearance, "avatars");
                var avatar = Blank(a.Avatar);
                if (avatar is null)
                {
                    return choices.Count == 0 ? "erro: informe aparencia" : $"erro: informe aparencia ({string.Join(", ", choices)})";
                }

                if (choices.Count > 0)
                {
                    var matched = MatchChoice(choices, avatar);
                    if (matched is null)
                    {
                        return $"erro: a aparência \"{avatar}\" não existe; use {string.Join(", ", choices)}";
                    }

                    avatar = matched;
                }

                var reply = await s.Companions.SetAppearanceAsync(id, avatar, ct).ConfigureAwait(false);
                var applied = (reply.Data.TryGetValue("avatar", out var value) ? Blank(value.AsString()) : null) ?? avatar;
                return $"ok: aparência {applied}";
            },
            schemaProvider: () => ChoiceSchema(s, CapabilityNames.CompanionAppearance, "avatars", "aparencia", withTarget: false));
    }

    private void AddPlayerRpgTools()
    {
        var s = _session;
        Define<InteractArgs>(
            "ativar",
            CapabilityNames.PlayerAutopilot,
            "Ativa um objeto perto (abre/fecha porta, puxa alavanca, abre baú, revista corpo; como apertar o botão de usar): "
            + "entityId do objeto OU o ponto (x, y, z); tudo vazio = o que estiver na mira. Não anda: chegue perto antes. "
            + "O resultado chega depois (player.task_finished).",
            async (a, ct) =>
            {
                var target = Blank(a.EntityId);
                var position = PointOrNull(a.X, a.Y, a.Z);
                await s.Player.ActivateAsync(target, position, ct).ConfigureAwait(false);
                var what = target ?? (position is null ? "o que está na mira" : Point(position.X, position.Y, position.Z));
                return $"ok: ativando {what}";
            });
    }

    /// <summary>Os nomes aceitos de uma capacidade (<c>params[param]</c>), na ordem do jogo; vazio se não vier.</summary>
    internal static IReadOnlyList<string> CapabilityChoices(GameSession session, string capability, string param) =>
        (session.Capabilities.GetParam(capability, param)?.AsStringList() ?? [])
        .Select(c => c.Trim())
        .Where(c => c.Length > 0)
        .Distinct(StringComparer.Ordinal)
        .ToList();

    /// <summary>O nome da lista que o modelo quis dizer (sem ligar para maiúscula); nulo se não está.</summary>
    internal static string? MatchChoice(IReadOnlyList<string> choices, string wanted) =>
        choices.FirstOrDefault(c => string.Equals(c, wanted.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// O esquema de <c>usar_habilidade</c>/<c>mudar_aparencia</c> com o <c>enum</c> dos nomes que o jogo declarou
    /// (sem lista, texto livre).
    /// </summary>
    private static string ChoiceSchema(GameSession session, string capability, string param, string field, bool withTarget)
    {
        var choice = new JsonObject { ["type"] = "string" };
        var choices = CapabilityChoices(session, capability, param);
        if (choices.Count > 0)
        {
            choice["enum"] = new JsonArray(choices.Select(c => (JsonNode)JsonValue.Create(c)!).ToArray());
        }

        var properties = new JsonObject { [field] = choice };
        if (withTarget)
        {
            properties["targetId"] = new JsonObject { ["type"] = "string" };
            properties["x"] = new JsonObject { ["type"] = "number" };
            properties["y"] = new JsonObject { ["type"] = "number" };
            properties["z"] = new JsonObject { ["type"] = "number" };
        }

        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["required"] = new JsonArray(JsonValue.Create(field)),
            ["additionalProperties"] = false,
        };
        return schema.ToJsonString();
    }

    /// <summary>O ponto, se vieram x, y e z finitos; senão nulo.</summary>
    private static Vec3? PointOrNull(double? x, double? y, double? z) =>
        x is { } px && y is { } py && z is { } pz && double.IsFinite(px) && double.IsFinite(py) && double.IsFinite(pz)
            ? new Vec3(px, py, pz)
            : null;

    /// <summary>Argumentos de <c>esperar</c>.</summary>
    /// <param name="Sandbox">Passear à toa no raio (JSON <c>passear</c>).</param>
    /// <param name="Radius">Raio do passeio em metros (JSON <c>raio</c>; vazio = padrão do jogo).</param>
    /// <param name="X">Onde esperar (opcional, com y e z).</param>
    /// <param name="Y">Onde esperar.</param>
    /// <param name="Z">Onde esperar.</param>
    public sealed record WaitArgs(
        [property: JsonPropertyName("passear")] bool? Sandbox = null,
        [property: JsonPropertyName("raio")] double? Radius = null,
        double? X = null,
        double? Y = null,
        double? Z = null);

    /// <summary>Argumentos de <c>interagir</c> e <c>ativar</c>.</summary>
    /// <param name="EntityId">O objeto/entidade (opcional).</param>
    /// <param name="X">Ou o ponto (com y e z).</param>
    /// <param name="Y">O ponto.</param>
    /// <param name="Z">O ponto.</param>
    public sealed record InteractArgs(string? EntityId = null, double? X = null, double? Y = null, double? Z = null);

    /// <summary>Argumentos de <c>usar_habilidade</c>.</summary>
    /// <param name="Ability">O nome da habilidade (JSON <c>habilidade</c>; um de <c>params["list"]</c>).</param>
    /// <param name="TargetId">O alvo (opcional).</param>
    /// <param name="X">Ou um ponto (com y e z).</param>
    /// <param name="Y">O ponto.</param>
    /// <param name="Z">O ponto.</param>
    public sealed record AbilityArgs(
        [property: JsonPropertyName("habilidade")] string Ability,
        string? TargetId = null,
        double? X = null,
        double? Y = null,
        double? Z = null);

    /// <summary>Argumentos de <c>mudar_aparencia</c>.</summary>
    /// <param name="Avatar">O nome da aparência (JSON <c>aparencia</c>; um de <c>params["avatars"]</c>).</param>
    public sealed record AppearanceArgs([property: JsonPropertyName("aparencia")] string Avatar);
}
