using ModBridge.Protocol.V1;

namespace ModBridge.Sdk;

/// <summary>Os tipos de progresso que um jogo divide (protocolo 1.15, §26.8).</summary>
public static class CoopProgressKinds
{
    /// <summary>O mundo: portas, atalhos, alavancas.</summary>
    public const string World = "world";

    /// <summary>A história: chefe derrotado, lugar de descanso aceso.</summary>
    public const string Milestone = "milestone";

    /// <summary>Um item que o jogo só entrega uma vez: um para cada jogador da sala. Não vem na lista do jogo, só no aviso.</summary>
    public const string Loot = "loot";
}

/// <summary>Uma coisa do jogo que o co-op pode dividir.</summary>
/// <param name="Key">O nome dela, igual em todos os computadores com a mesma versão do jogo.</param>
/// <param name="Kind">Ver <see cref="CoopProgressKinds"/>.</param>
/// <param name="Name">O nome para mostrar.</param>
/// <param name="State">Como está neste save: 0 = como o jogo começa.</param>
/// <param name="Max">O último estado (1 = só "feito").</param>
public sealed record CoopProgressInfo(string Key, string Kind, string Name, uint State, uint Max)
{
    /// <summary>O que se fez, se o jogo disser: <c>door</c>, <c>cell</c>, <c>wall</c>, <c>lever</c>, <c>ladder</c>, <c>bridge</c>, <c>boss</c>,
    /// <c>woke</c>, <c>rest</c> ou <c>death</c>.</summary>
    public string Act { get; init; } = "";

    /// <summary>O nome de quem, ou do lugar.</summary>
    public string Detail { get; init; } = "";
}

/// <summary>A resposta de <see cref="CoopGameApi.WatchProgressAsync"/>.</summary>
/// <param name="Marks">Tudo que este jogo aceita dividir, como está agora.</param>
/// <param name="Saves">A pasta dos saves, se o jogo a informa (vazio = não).</param>
/// <param name="SavePattern">O padrão dos arquivos nela (<c>*.sl2</c>).</param>
/// <param name="Open">O jogo aceita também marcas fora da lista: as de uma área que ainda não carregou.</param>
public sealed record CoopProgressCatalog(IReadOnlyList<CoopProgressInfo> Marks, string Saves, string SavePattern, bool Open = false)
{
    /// <summary>Lê a resposta do jogo; o que vier incompleto fica de fora.</summary>
    public static CoopProgressCatalog Read(CommandReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        string Text(IDictionary<string, Value> from, string name) => from.TryGetValue(name, out var v) ? v.AsString() ?? "" : "";
        uint Number(IDictionary<string, Value> from, string name, uint missing) =>
            from.TryGetValue(name, out var v) && v.AsDouble() is >= 0 and <= uint.MaxValue and var n ? (uint)n : missing;

        var marks = new List<CoopProgressInfo>();
        if (reply.Data.TryGetValue("marks", out var list) && list.KindCase == Value.KindOneofCase.ListValue)
        {
            foreach (var fields in list.ListValue.Values.Where(v => v.KindCase == Value.KindOneofCase.MapValue).Select(v => v.MapValue.Fields))
            {
                var (key, kind) = (Text(fields, "key"), Text(fields, "kind"));
                if (key.Length > 0 && kind is CoopProgressKinds.World or CoopProgressKinds.Milestone)
                {
                    marks.Add(new CoopProgressInfo(key, kind, fields.ContainsKey("name") ? Text(fields, "name") : key, Number(fields, "state", 0), Math.Max(1, Number(fields, "max", 1)))
                    {
                        Act = Text(fields, "act"),
                        Detail = Text(fields, "detail"),
                    });
                }
            }
        }

        return new CoopProgressCatalog(marks, Text(reply.Data, "saves"), Text(reply.Data, "save_files"), reply.Data.TryGetValue("open", out var open) && open.AsBool() == true);
    }
}

/// <summary>A resposta de <see cref="CoopGameApi.ApplyProgressAsync"/>. Uma chave em nenhuma das listas ainda não foi feita: peça de novo.</summary>
/// <param name="Applied">Já valem no save (inclusive as que já valiam).</param>
/// <param name="Refused">O jogo não divide estas.</param>
public sealed record CoopProgressResult(IReadOnlyList<string> Applied, IReadOnlyList<string> Refused)
{
    /// <summary>Das que já valem, as que só acontecem quando a pessoa chegar lá.</summary>
    public IReadOnlyList<string> Later { get; init; } = [];

    /// <summary>Lê a resposta do jogo.</summary>
    public static CoopProgressResult Read(CommandReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        IReadOnlyList<string> List(string name) => reply.Data.TryGetValue(name, out var v) ? [.. v.AsStringList()] : [];
        return new CoopProgressResult(List("applied"), List("refused")) { Later = List("later") };
    }
}
