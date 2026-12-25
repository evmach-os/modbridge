using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace ModBridge.Scripting;

/// <summary>
/// Uma reflexão do nível 4 (uma linha de <c>.state/planos/reflexoes.jsonl</c>; RPC <c>plans/reflections</c>). Tempos em
/// ms Unix; JSON em camelCase.
/// </summary>
/// <param name="At">Quando terminou (ms Unix).</param>
/// <param name="Agent">O agente do plano.</param>
/// <param name="RunId">A execução do plano (nulo na revisão dos reflexos depois da luta).</param>
/// <param name="Goal">O objetivo do plano.</param>
/// <param name="Trigger">O gatilho (<see cref="ReflectionTriggers"/>).</param>
/// <param name="Verdict">O veredito aplicado (<see cref="ReflectionVerdicts"/>; inválido vira <c>seguir</c>).</param>
/// <param name="Reason">O motivo da IA.</param>
/// <param name="Said">O que foi dito ao jogador (nulo = nada).</param>
/// <param name="Lesson">A lição gravada (nula = nenhuma).</param>
/// <param name="Applied">A decisão mudou o plano (ajuste, revisão, cancelamento ou pergunta)?</param>
/// <param name="Valid">A resposta passou na validação? (Falso = virou <c>seguir</c>; o porquê em <paramref name="Note"/>.)</param>
/// <param name="Note">Observação da validação (ex.: "replanejar mudava o objetivo: virou perguntar").</param>
/// <param name="Error">Erro ao aplicar a decisão (a reflexão em si deu certo).</param>
/// <param name="Ms">Duração do pedido à IA (ms).</param>
/// <param name="Tokens">Tokens do pedido + da resposta (nulo = o motor não informou).</param>
/// <param name="PromptTokens">Tokens do pedido.</param>
/// <param name="CompletionTokens">Tokens da resposta.</param>
/// <param name="Profile">Perfil de IA que respondeu.</param>
/// <param name="Model">Modelo que respondeu.</param>
/// <param name="TraceId">Número da chamada no rastro de IA.</param>
/// <param name="Original">O veredito que a IA deu, quando a validação trocou (nulo = o mesmo).</param>
public sealed record ReflectionRecord(
    long At,
    string Agent,
    string? RunId,
    string? Goal,
    string Trigger,
    string Verdict,
    string Reason,
    string? Said,
    string? Lesson,
    bool Applied,
    bool Valid,
    string? Note,
    string? Error,
    long Ms,
    int? Tokens,
    int? PromptTokens,
    int? CompletionTokens,
    string? Profile,
    string? Model,
    long? TraceId,
    string? Original = null);

/// <summary>
/// O registro das reflexões: <c>&lt;estado&gt;/planos/reflexoes.jsonl</c> (uma <see cref="ReflectionRecord"/> por linha,
/// a mais nova no fim; quando passa de 512 KB, fica com as últimas <see cref="Keep"/>).
/// </summary>
public static class ReflectionLog
{
    /// <summary>Pasta dos planos dentro da pasta de estado.</summary>
    public const string FolderName = "planos";

    /// <summary>Arquivo das reflexões.</summary>
    public const string FileName = "reflexoes.jsonl";

    /// <summary>Quantas reflexões ficam no arquivo.</summary>
    public const int Keep = 500;

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly object s_lock = new();

    /// <summary><c>&lt;estado&gt;/planos/reflexoes.jsonl</c>.</summary>
    public static string PathFor(string stateDirectory) =>
        Path.Combine(Path.GetFullPath(stateDirectory), FolderName, FileName);

    /// <summary>As últimas <paramref name="limit"/> reflexões, da mais nova para a mais velha (sem arquivo = vazio).</summary>
    /// <param name="stateDirectory">A pasta de estado do projeto (<c>.state</c>).</param>
    /// <param name="limit">Quantas no máximo.</param>
    public static IReadOnlyList<ReflectionRecord> Read(string stateDirectory, int limit = 100)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stateDirectory);
        var path = PathFor(stateDirectory);
        string[] lines;
        lock (s_lock)
        {
            if (!File.Exists(path))
            {
                return [];
            }

            lines = Retry(() =>
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            });
        }

        var list = new List<ReflectionRecord>();
        for (var i = lines.Length - 1; i >= 0 && list.Count < Math.Max(1, limit); i--)
        {
            if (Parse(lines[i]) is { } record)
            {
                list.Add(record);
            }
        }

        return list;
    }

    /// <summary>Acrescenta uma reflexão (e corta o arquivo para as últimas <see cref="Keep"/> de vez em quando).</summary>
    /// <exception cref="IOException">Não deu para gravar.</exception>
    /// <exception cref="UnauthorizedAccessException">Sem permissão na pasta.</exception>
    public static void Append(string stateDirectory, ReflectionRecord record)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stateDirectory);
        ArgumentNullException.ThrowIfNull(record);
        var path = PathFor(stateDirectory);
        var bytes = LearningStores.Utf8(JsonSerializer.Serialize(record, Json) + "\n");
        lock (s_lock)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var length = Retry(() =>
            {
                // Quem lê (Studio) pode estar com o arquivo aberto: compartilha leitura e escrita.
                using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                stream.Write(bytes, 0, bytes.Length);
                return stream.Length;
            });
            if (length < 512 * 1024)
            {
                return;
            }

            var lines = File.ReadAllLines(path, Encoding.UTF8).Where(l => l.Length > 0).ToArray();
            if (lines.Length > Keep)
            {
                LearningStores.WriteAtomic(path, LearningStores.Utf8(string.Join("\n", lines[^Keep..]) + "\n"));
            }
        }
    }

    /// <summary>Tenta de novo umas vezes se o arquivo está ocupado (o Studio lendo).</summary>
    private static T Retry<T>(Func<T> work)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return work();
            }
            catch (IOException) when (attempt < 4)
            {
                Thread.Sleep(30 * (attempt + 1));
            }
        }
    }

    private static ReflectionRecord? Parse(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<ReflectionRecord>(line, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
