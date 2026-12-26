namespace ModBridge.Mcp;

/// <summary>"Como resolver" de cada diagnóstico: as regras MB (docs/STUDIO.md §4.2) e os erros C# mais comuns.</summary>
public static class DiagnosticHints
{
    private static readonly Dictionary<string, string> s_hints = new(StringComparer.OrdinalIgnoreCase)
    {
        // Regras do ModBridge (Studio e carga do projeto).
        ["MB0001"] = "Classe em Eventos/<tipo>/ precisa de [OnEvent(\"<tipo>\")] com o mesmo tipo do nome da pasta (\"todos\" na pasta = \"*\" no atributo). Em Lua e TypeScript, o mesmo vale para o campo event. Ajuste ou mova o arquivo para a pasta do tipo certo.",
        ["MB0002"] = "Tipo de evento fora do catálogo: use um tipo de listar_eventos (ex.: \"companion.interact\") ou um curinga (\"entity.*\", \"*\").",
        ["MB0003"] = "ISyncAction fica em Acoes/Sincronas/ e IAsyncAction em Acoes/Assincronas/: mova o arquivo para a pasta do tipo (em Lua e TypeScript, ou tire o campo sync).",
        ["MB0004"] = "Ação síncrona não pode esperar (await, .Result, .Wait()): troque por IAsyncAction em Acoes/Assincronas/, ou dispare sem esperar com ctx.Fire(...).",
        ["MB0005"] = "Dois [Action] ou dois [Brain] com o mesmo nome no projeto: dê nomes diferentes.",
        ["MB0006"] = "O runtime ignora esta classe: ponha o atributo exigido ([OnEvent], [Action], [Brain]) e deixe a classe public e não abstrata.",
        ["MB0007"] = "Cérebro fica em Cerebros/ e reflexo em Reflexos/: mova o arquivo.",
        ["MB0008"] = "Perfil de IA desconhecido: use um nome de \"ai.profiles\" do modbridge.project.json (ou \"padrao\"), ou declare o perfil lá.",
        ["MB0009"] = "WakeOn com tipo de evento desconhecido: use tipos de listar_eventos ou curinga (\"entity.*\").",
        ["MB0010"] = "Ferramentas (Tools) só valem com decisão em texto: use Brain<string>, ou tire o Tools da decisão tipada.",
        ["MB0020"] = "O projeto usa um nativo (\"nativeRef\") que esta instalação não tem: atualize o ModBridge, corrija o id ou remova o \"nativeRef\" do manifesto.",
        ["MB0021"] = "Um projeto usa uma linguagem só (\"language\" no manifesto: csharp, lua ou typescript): tire os arquivos da outra.",
        ["MB0030"] = "O arquivo em Lua ou TypeScript não carregou: a mensagem e a linha vêm do motor. O que não está em .modbridge/types não existe (sem io, os, npm, Node nem fetch).",
        ["MB0031"] = "O motor de Lua e TypeScript (mb_script.dll) não abriu: reinstale o ModBridge.",
        ["MB0100"] = "A classe precisa de um construtor público sem parâmetros, e ele não pode lançar exceção (mova a inicialização para OnStart).",
        ["MB0101"] = "Não deu para carregar o código compilado: veja a mensagem (geralmente uma DLL extra ausente ou incompatível).",
        ["MB0102"] = "[Action]/[Brain] com nome vazio: informe um nome, ex.: [Action(\"seguir\")].",

        // Compilador C#.
        ["CS0103"] = "Nome inexistente neste ponto: confira a grafia (maiúsculas contam), se a variável foi declarada e o using. Procure o membro certo com buscar_documentacao.",
        ["CS0246"] = "Tipo ou namespace não encontrado: confira o nome do tipo (os usings do ModBridge já são globais) e procure na referência com buscar_documentacao.",
        ["CS0234"] = "O namespace não tem esse tipo: confira o nome completo na referência (buscar_documentacao).",
        ["CS1061"] = "O tipo não tem esse membro: confira o nome exato na referência da API (buscar_documentacao), incluindo maiúsculas e se é método ou propriedade.",
        ["CS0117"] = "O tipo não tem esse membro: confira o nome exato na referência da API (buscar_documentacao).",
        ["CS1002"] = "Falta ';' no fim da instrução.",
        ["CS1003"] = "Erro de sintaxe: falta um símbolo (vírgula, parêntese...). Veja a mensagem e o caractere na coluna indicada.",
        ["CS1026"] = "Falta ')'.",
        ["CS1513"] = "Falta '}': confira se toda chave aberta foi fechada.",
        ["CS1514"] = "Falta '{'.",
        ["CS1022"] = "Declaração fora de lugar: código solto fora de uma classe ou chave sobrando.",
        ["CS1525"] = "Expressão inválida: termo inesperado. Veja o código na coluna indicada.",
        ["CS0029"] = "Tipos incompatíveis: converta (cast, .ToString(), int.Parse) ou use o tipo certo.",
        ["CS0266"] = "Conversão implícita impossível: faça a conversão explícita, ex.: (int)valor.",
        ["CS1503"] = "Argumento com o tipo errado: confira a assinatura do método (buscar_documentacao).",
        ["CS1501"] = "Nenhuma versão do método aceita essa quantidade de argumentos: confira a assinatura.",
        ["CS7036"] = "Falta um argumento obrigatório na chamada: confira a assinatura.",
        ["CS0120"] = "Membro de instância usado como estático: use uma instância (ex.: ctx.Session.Player em vez de PlayerApi).",
        ["CS0161"] = "Nem todo caminho devolve valor: adicione um return no fim do método.",
        ["CS0165"] = "Variável usada antes de receber valor: inicialize-a na declaração.",
        ["CS0128"] = "Variável local declarada duas vezes: renomeie uma delas.",
        ["CS0101"] = "Tipo declarado duas vezes no mesmo namespace (talvez em outro arquivo): renomeie ou apague a cópia.",
        ["CS0111"] = "Método repetido com a mesma assinatura: renomeie ou apague um deles.",
        ["CS0115"] = "override sem método virtual correspondente: confira o nome e os parâmetros na classe base (ex.: OnTick(ScriptContext ctx)).",
        ["CS0535"] = "A classe não implementa todos os membros da interface: adicione os métodos que faltam.",
        ["CS0534"] = "A classe não implementa os membros abstratos da base: adicione os override que faltam.",
        ["CS0508"] = "Tipo de retorno diferente do método da base: confira a assinatura (ex.: Task em vez de void).",
        ["CS4032"] = "await só dentro de método async: marque o método com async e devolva Task.",
        ["CS4033"] = "await só dentro de método async: marque o método com async e devolva Task.",
        ["CS1998"] = "Método async sem await: tire o async e devolva Task.CompletedTask, ou espere algo com await.",
        ["CS4014"] = "Chamada assíncrona sem await: ponha await (ou _ = ... se for de propósito).",
        ["CS0618"] = "Membro obsoleto: a mensagem diz qual usar no lugar.",
        ["CS0168"] = "Variável declarada e nunca usada.",
        ["CS0219"] = "Variável recebe valor e nunca é usada.",
        ["CS0162"] = "Código que nunca roda (depois de return/throw).",
        ["CS8600"] = "Possível nulo: confira antes (if (x is null) ...), use ?. / ?? ou declare o tipo com ?.",
        ["CS8601"] = "Possível nulo: confira antes, use ?? ou declare o tipo com ?.",
        ["CS8602"] = "Possível nulo ao acessar membro: confira antes (if (x is not null)) ou use ?.",
        ["CS8603"] = "Possível retorno nulo: declare o retorno com ? ou devolva um valor.",
        ["CS8604"] = "Possível nulo como argumento: confira antes ou use ??.",
        ["CS8618"] = "Campo/propriedade não anulável sem valor: inicialize-o (= ...) ou declare com ?.",
        ["CS8625"] = "null num tipo não anulável: declare o tipo com ?.",
    };

    /// <summary>Dica para o código (nulo se não houver uma específica).</summary>
    public static string? For(string? id) =>
        id is not null && s_hints.TryGetValue(id, out var hint) ? hint : null;

    /// <summary>Dica para o código, ou uma genérica conforme a gravidade.</summary>
    public static string ForOrGeneric(string? id, bool isError) =>
        For(id) ?? (id is not null && id.StartsWith("CS8", StringComparison.OrdinalIgnoreCase)
            ? "Aviso de nulo: confira se o valor pode ser nulo antes de usar (?., ??, if)."
            : isError
                ? "Leia a mensagem do compilador no local indicado; procure o símbolo com buscar_documentacao."
                : "Aviso: não impede de rodar, mas vale corrigir.");
}
