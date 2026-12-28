// PartnerGame — de qual JOGO é esta sessão: o núcleo do parceiro é comum, e o que é de cada jogo (habilidades, planos,
// ferramentas da IA, comandos, falas) é escolhido aqui (PLANO-SKYRIM §9: nativos multi-jogo).
//
// O NÚCLEO (igual em todo jogo): o corpo com a máquina de estados (Principal/PartnerBrain.cs: seguir, defender, recuar,
// ficar, ir até um lugar), a regra de controle do jogo (Compartilhado/PartnerControl.cs), a memória (por mundo — no
// Skyrim, o mundo é o PERSONAGEM — e global: Compartilhado/PartnerMemory.cs), a crônica de lugares, missões e falas
// (Compartilhado/PartnerChronicle.cs), o nome, os reflexos de combate que aprendem, os planos (ctx.Plans) e, na versão
// com IA, os níveis 1–4 (Cerebros/PartnerMind.cs).
// O que é de CADA JOGO:
// | Jogo      | Habilidades e condições                    | Receitas (Planos/)  | Comandos e ferramentas                      |
// | --------- | ------------------------------------------ | ------------------- | ------------------------------------------- |
// | Minecraft | Compartilhado/PartnerSkills.cs (obter...)  | Planos/minecraft/   | !obter, !fabricar, cor do corpo, antena...  |
// | Skyrim    | Compartilhado/Jogos/Skyrim/ (interagir...) | Planos/skyrim/      | !esperar, !abrir, !saquear, !curar...       |
// | Cyberpunk | Compartilhado/Jogos/Cyberpunk/ (cenas...) | (nenhuma)          | só as comuns: seguir, ficar, ir a um lugar  |
// Receitas direto em Planos/ (ex.: as que você cria depois de "tornar seu") valem em TODO jogo; as de Planos/<jogo>/
// só no jogo delas (PartnerPlans filtra).
//
// Como o jogo é escolhido (Detect), nesta ordem:
// 1. a opção "jogo" do Studio, se não for "auto" (serve para testar o perfil do Skyrim contra o mock);
// 2. o id do jogo da sessão: "minecraft", "skyrim" ou "cyberpunk";
// 3. as capacidades declaradas: um jogo de blocos (world.blocks ou companion.dig — inclusive o mock, que simula tudo)
//    usa o perfil do Minecraft; um RPG (companion.abilities, events.quest ou events.dialogue, sem blocos) usa o do
//    Skyrim; o resto, o perfil GENÉRICO: conversa, lembra e usa só o que o jogo declarar (seguir, ficar, ir até um lugar,
//    equipar, entregar), sem falar em blocos nem em missões que o jogo não tem.
// No Skyrim, o nativo aparece como "Companheira com IA" / "Companheira sem IA" (o "native.titles" do manifesto) e ela
// fala de si no feminino ("a companheira").
// O Studio mostra o "native.titles[<jogo>]" da sessão ativa.

using System.IO;

/// <summary>O perfil de jogo do parceiro.</summary>
public enum PartnerGameKind
{
    Minecraft,
    Skyrim,

    /// <summary>Uma pessoa da cidade, com o que o jogo deixa: seguir, esperar, lutar, olhar e conversar.</summary>
    Cyberpunk,

    /// <summary>Jogo sem perfil próprio: só o núcleo e o que as capacidades deixarem.</summary>
    Generic,
}

public static class PartnerGame
{
    /// <summary>A opção do Studio que força o perfil ("auto", "minecraft", "skyrim", "cyberpunk" ou "generico").</summary>
    public const string OptionKey = "jogo";

    public const string Auto = "auto";
    public const string MinecraftId = "minecraft";
    public const string SkyrimId = "skyrim";
    public const string CyberpunkId = "cyberpunk";
    public const string GenericId = "generico";

    private static readonly object Sync = new();
    private static PartnerGameKind _current = PartnerGameKind.Minecraft;
    private static string? _why;
    private static string? _sessionGame;

    /// <summary>O perfil escolhido no último <see cref="Detect"/> (o Principal e a conexão detectam no começo).</summary>
    public static PartnerGameKind Current
    {
        get
        {
            lock (Sync)
            {
                return _current;
            }
        }
    }

    /// <summary>Perfil do Minecraft (jogo de blocos)?</summary>
    public static bool IsMinecraft => Current == PartnerGameKind.Minecraft;

    /// <summary>Perfil do Skyrim (RPG com companheira humana)?</summary>
    public static bool IsSkyrim => Current == PartnerGameKind.Skyrim;

    /// <summary>Perfil do Cyberpunk 2077?</summary>
    public static bool IsCyberpunk => Current == PartnerGameKind.Cyberpunk;

    /// <summary>Só o núcleo (seguir, ficar, ir a um lugar, conversar), sem tarefas próprias do jogo?</summary>
    public static bool CoreOnly => Current is PartnerGameKind.Generic or PartnerGameKind.Cyberpunk;

    /// <summary>O id do perfil ("minecraft", "skyrim", "generico"): o nome da subpasta de Planos/.</summary>
    public static string Id => IdOf(Current);

    /// <summary>O nome do jogo para as falas e a IA ("Minecraft", "Skyrim").</summary>
    public static string Title => Current switch
    {
        PartnerGameKind.Skyrim => "Skyrim",
        PartnerGameKind.Minecraft => "Minecraft",
        PartnerGameKind.Cyberpunk => "Cyberpunk 2077",
        _ => SessionTitle,
    };

    // O jogo da sessão com a primeira letra maiúscula ("valheim" → "Valheim"); sem id, "jogo".
    private static string SessionTitle
    {
        get
        {
            lock (Sync)
            {
                return string.IsNullOrWhiteSpace(_sessionGame) ? "jogo" : char.ToUpperInvariant(_sessionGame[0]) + _sessionGame[1..];
            }
        }
    }

    /// <summary>Como ele/ela se chama no texto: "o parceiro" / "a companheira".</summary>
    public static string Noun => Current == PartnerGameKind.Skyrim ? "a companheira" : "o parceiro";

    /// <summary>Por que este perfil (para o log).</summary>
    public static string Why
    {
        get
        {
            lock (Sync)
            {
                return _why ?? "padrão";
            }
        }
    }

    /// <summary>O id de um perfil.</summary>
    public static string IdOf(PartnerGameKind kind) => kind switch
    {
        PartnerGameKind.Skyrim => SkyrimId,
        PartnerGameKind.Minecraft => MinecraftId,
        PartnerGameKind.Cyberpunk => CyberpunkId,
        _ => GenericId,
    };

    /// <summary>
    /// Escolhe o perfil desta sessão (opção "jogo", id do jogo, capacidades) e guarda em <see cref="Current"/>. Barato:
    /// pode ser chamado a cada começo e reconexão. Devolve o perfil.
    /// </summary>
    public static PartnerGameKind Detect(ScriptContext ctx)
    {
        var game = SafeGame(ctx)?.Trim();
        var (kind, why) = Choose(ReadOption(ctx), game, ctx.Session.Capabilities);
        lock (Sync)
        {
            _current = kind;
            _why = why;
            _sessionGame = game;
        }

        return kind;
    }

    /// <summary>
    /// A regra da escolha, sem efeitos (testável): <paramref name="option"/> = a opção "jogo"; <paramref name="game"/> =
    /// o id do jogo da sessão.
    /// </summary>
    public static (PartnerGameKind Kind, string Why) Choose(string? option, string? game, CapabilitySet caps)
    {
        switch ((option ?? string.Empty).Trim().ToLowerInvariant())
        {
            case MinecraftId:
                return (PartnerGameKind.Minecraft, "opção \"jogo\" = minecraft");
            case SkyrimId:
                return (PartnerGameKind.Skyrim, "opção \"jogo\" = skyrim");
            case CyberpunkId:
                return (PartnerGameKind.Cyberpunk, "opção \"jogo\" = cyberpunk");
            case GenericId:
                return (PartnerGameKind.Generic, "opção \"jogo\" = generico");
        }

        switch ((game ?? string.Empty).Trim().ToLowerInvariant())
        {
            case MinecraftId:
                return (PartnerGameKind.Minecraft, "jogo da sessão: minecraft");
            case SkyrimId:
                return (PartnerGameKind.Skyrim, "jogo da sessão: skyrim");
            case CyberpunkId:
                return (PartnerGameKind.Cyberpunk, "jogo da sessão: cyberpunk");
        }

        if (caps.Has(CapabilityNames.WorldBlocks) || caps.Has(CapabilityNames.CompanionDig))
        {
            return (PartnerGameKind.Minecraft, $"\"{game}\" é um jogo de blocos (world.blocks/companion.dig)");
        }

        if (caps.Has(CapabilityNames.CompanionAbilities) || caps.Has(CapabilityNames.EventsQuest) || caps.Has(CapabilityNames.EventsDialogue))
        {
            return (PartnerGameKind.Skyrim, $"\"{game}\" é um RPG (habilidades, missões ou diálogo, sem blocos)");
        }

        return (PartnerGameKind.Generic, $"\"{game}\" sem perfil próprio: só o que o jogo declara");
    }

    /// <summary>
    /// A receita (arquivo em Planos/) vale neste perfil? As de Planos/&lt;jogo&gt;/ só no jogo delas; as outras (direto em
    /// Planos/ ou numa subpasta que não é de um jogo) em todos.
    /// </summary>
    public static bool OwnsRecipe(string? path) => OwnsRecipe(path, Current);

    /// <summary>A mesma regra, para um perfil dado.</summary>
    public static bool OwnsRecipe(string? path, PartnerGameKind kind)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return true; // receita registrada em código: vale sempre
        }

        string? folder;
        try
        {
            folder = Path.GetFileName(Path.GetDirectoryName(path));
        }
        catch (ArgumentException)
        {
            return true;
        }

        if (string.Equals(folder, MinecraftId, StringComparison.OrdinalIgnoreCase))
        {
            return kind == PartnerGameKind.Minecraft;
        }

        if (string.Equals(folder, SkyrimId, StringComparison.OrdinalIgnoreCase))
        {
            return kind == PartnerGameKind.Skyrim;
        }

        if (string.Equals(folder, CyberpunkId, StringComparison.OrdinalIgnoreCase))
        {
            return kind == PartnerGameKind.Cyberpunk;
        }

        if (string.Equals(folder, GenericId, StringComparison.OrdinalIgnoreCase))
        {
            return kind == PartnerGameKind.Generic;
        }

        return true;
    }

    private static string? ReadOption(ScriptContext ctx)
    {
        try
        {
            return ctx.Options.Get(OptionKey, Auto);
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException)
        {
            return Auto;
        }
    }

    private static string? SafeGame(ScriptContext ctx)
    {
        try
        {
            return ctx.Session.Game;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }
}
