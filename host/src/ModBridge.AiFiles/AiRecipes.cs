namespace ModBridge.AiFiles;

/// <summary>Uma receita (<c>.modbridge/ai/receitas/&lt;Id&gt;.md</c> e a skill <c>.claude/skills/&lt;Id&gt;/SKILL.md</c>).</summary>
/// <param name="Id">Nome do arquivo e da skill (minúsculas e hífens).</param>
/// <param name="Title">Título curto.</param>
/// <param name="Description">Quando usar (vai no frontmatter da skill e na lista do AGENTS.md).</param>
public sealed record AiRecipe(string Id, string Title, string Description);

/// <summary>As receitas da proposta (ARQUIVOS-IA §4). O texto de cada uma está em <c>Modelos/receitas/&lt;id&gt;.md</c>.</summary>
public static class AiRecipes
{
    /// <summary>Todas, na ordem em que aparecem no AGENTS.md.</summary>
    public static IReadOnlyList<AiRecipe> All { get; } =
    [
        new("criar-mod-do-zero", "Criar um mod do zero",
            "Do pedido do usuário ao projeto ModBridge rodando: entender o pedido, conferir o jogo e as capacidades, escolher os componentes (evento, ação, cérebro, reflexo, memória, opções), criar os arquivos nas pastas certas, verificar e testar."),
        new("novo-evento", "Novo evento",
            "Reagir a um evento do jogo (chat, dano, morte, interação com o companheiro...): classe [OnEvent(\"tipo\")] : IEventHandler na pasta Eventos/<tipo>/ do projeto ModBridge."),
        new("nova-acao", "Nova ação (síncrona ou assíncrona)",
            "Criar uma ação nomeada do projeto ModBridge: síncrona (Acoes/Sincronas, ISyncAction, roda inteira no tick) ou assíncrona (Acoes/Assincronas, IAsyncAction, pode esperar o jogo)."),
        new("novo-cerebro", "Novo cérebro (IA local)",
            "Criar um cérebro de IA local ([Brain] : Brain<T> em Cerebros/) que percebe o jogo, pede uma decisão ao modelo do motor-llm e age, com reserva quando a IA não está disponível."),
        new("novo-reflexo", "Novo reflexo (aprendizado)",
            "Criar um reflexo ([Reflex] em Reflexos/): cérebro reativo que decide em milissegundos, sem a IA local, e aprende com o que acontece depois (percepção, ações, impactos, regras)."),
        new("memoria", "Memória de personagem",
            "Fazer um personagem do projeto ModBridge lembrar de fatos, episódios e relações entre sessões e mundos (ctx.Memory, seção \"memory\" do manifesto)."),
        new("opcoes", "Opções sem código",
            "Expor opções editáveis no painel Opções do Studio (lista \"options\" do manifesto) e lê-las no código com ctx.Options."),
        new("testar-projeto", "Testar o projeto",
            "Verificar (diagnósticos MB e C#), rodar no jogo simulado e rodar no jogo um projeto ModBridge pelas ferramentas MCP, lendo os logs e o estado do jogo."),
    ];
}
