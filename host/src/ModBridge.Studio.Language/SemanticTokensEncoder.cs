using Microsoft.CodeAnalysis.Classification;
using Microsoft.CodeAnalysis.Text;

namespace ModBridge.Studio.Language;

/// <summary>
/// Converte a classificação do Roslyn (<see cref="Classifier"/>) em semantic tokens no formato LSP
/// (<c>[deltaLine, deltaStartChar, length, tokenType, tokenModifiers]*</c>, 0-based, relativo ao token anterior).
/// </summary>
/// <remarks>
/// O Roslyn devolve spans que podem se sobrepor (escape dentro de string, regex/JSON embutidos) e spans "aditivos"
/// (<see cref="ClassificationTypeNames.StaticSymbol"/>) com o mesmo trecho de outro. Aqui cada caractere recebe a
/// classificação do span mais específico (o menor) que o cobre; os aditivos só ligam o modificador <c>static</c>.
/// Tokens que atravessam linhas (comentário de bloco, string verbatim/raw, código excluído) são quebrados por linha,
/// como o LSP/Monaco exigem. Classificações sem tipo na legenda (pontuação, identificador não resolvido, texto)
/// não geram token.
/// </remarks>
internal static class SemanticTokensEncoder
{
    /// <summary>Legenda dos tipos (ordem = índice), STUDIO-CONTRACTS §3.</summary>
    public static readonly string[] TokenTypes =
    [
        "keyword",          // 0
        "controlKeyword",   // 1
        "namespace",        // 2
        "class",            // 3
        "record",           // 4
        "struct",           // 5
        "interface",        // 6
        "enum",             // 7
        "enumMember",       // 8
        "delegate",         // 9
        "typeParameter",    // 10
        "method",           // 11
        "extensionMethod",  // 12
        "property",         // 13
        "field",            // 14
        "event",            // 15
        "parameter",        // 16
        "variable",         // 17
        "constant",         // 18
        "label",            // 19
        "string",           // 20
        "stringEscape",     // 21
        "number",           // 22
        "comment",          // 23
        "xmlDoc",           // 24
        "operator",         // 25
        "preprocessor",     // 26
        "excluded",         // 27
    ];

    /// <summary>Legenda dos modificadores (bit = índice).</summary>
    public static readonly string[] TokenModifiers = ["static"];

    private const int StaticModifierBit = 1;

    /// <summary>Índice na legenda para uma classificação do Roslyn, ou -1 se não colore.</summary>
    public static int MapClassification(string classification) => classification switch
    {
        ClassificationTypeNames.Keyword => 0,
        ClassificationTypeNames.ControlKeyword => 1,
        ClassificationTypeNames.NamespaceName => 2,
        ClassificationTypeNames.ClassName => 3,
        ClassificationTypeNames.ModuleName => 3,
        ClassificationTypeNames.RecordClassName => 4,
        ClassificationTypeNames.StructName => 5,
        ClassificationTypeNames.RecordStructName => 5,
        ClassificationTypeNames.InterfaceName => 6,
        ClassificationTypeNames.EnumName => 7,
        ClassificationTypeNames.EnumMemberName => 8,
        ClassificationTypeNames.DelegateName => 9,
        ClassificationTypeNames.TypeParameterName => 10,
        ClassificationTypeNames.MethodName => 11,
        ClassificationTypeNames.ExtensionMethodName => 12,
        ClassificationTypeNames.PropertyName => 13,
        ClassificationTypeNames.FieldName => 14,
        ClassificationTypeNames.EventName => 15,
        ClassificationTypeNames.ParameterName => 16,
        ClassificationTypeNames.LocalName => 17,
        ClassificationTypeNames.ConstantName => 18,
        ClassificationTypeNames.LabelName => 19,
        ClassificationTypeNames.StringLiteral => 20,
        ClassificationTypeNames.VerbatimStringLiteral => 20,
        ClassificationTypeNames.StringEscapeCharacter => 21,
        ClassificationTypeNames.NumericLiteral => 22,
        ClassificationTypeNames.Comment => 23,
        ClassificationTypeNames.XmlDocCommentText => 23,
        ClassificationTypeNames.XmlDocCommentComment => 23,
        ClassificationTypeNames.XmlDocCommentCDataSection => 23,
        ClassificationTypeNames.XmlDocCommentAttributeName => 24,
        ClassificationTypeNames.XmlDocCommentAttributeQuotes => 24,
        ClassificationTypeNames.XmlDocCommentAttributeValue => 24,
        ClassificationTypeNames.XmlDocCommentDelimiter => 24,
        ClassificationTypeNames.XmlDocCommentEntityReference => 24,
        ClassificationTypeNames.XmlDocCommentName => 24,
        ClassificationTypeNames.XmlDocCommentProcessingInstruction => 24,
        ClassificationTypeNames.Operator => 25,
        ClassificationTypeNames.OperatorOverloaded => 25,
        ClassificationTypeNames.PreprocessorKeyword => 26,
        ClassificationTypeNames.ExcludedCode => 27,
        _ => -1,
    };

    /// <summary>Codifica os spans classificados do texto inteiro.</summary>
    public static int[] Encode(SourceText text, IEnumerable<ClassifiedSpan> classifiedSpans, CancellationToken cancellationToken)
    {
        var length = text.Length;
        if (length == 0)
        {
            return [];
        }

        // 1) Separa spans base (com tipo na legenda) e aditivos "static".
        var baseSpans = new List<(TextSpan Span, int Type, int Order)>();
        var staticSpans = new List<TextSpan>();
        var order = 0;
        foreach (var classified in classifiedSpans)
        {
            var span = classified.TextSpan;
            if (span.IsEmpty)
            {
                continue;
            }

            if (classified.ClassificationType == ClassificationTypeNames.StaticSymbol)
            {
                staticSpans.Add(span);
                continue;
            }

            var type = MapClassification(classified.ClassificationType);
            if (type >= 0)
            {
                baseSpans.Add((span, type, order++));
            }
        }

        // 2) Pinta do maior para o menor: o span mais específico vence (escape dentro de string, etc.). Mesmo
        //    tamanho: vence o que veio depois na lista do Roslyn.
        baseSpans.Sort(static (a, b) =>
        {
            var bySize = b.Span.Length.CompareTo(a.Span.Length);
            return bySize != 0 ? bySize : a.Order.CompareTo(b.Order);
        });

        var types = new int[length];      // tipo + 1 (0 = sem token)
        var segments = new int[length];   // span que pintou o caractere (tokens vizinhos não se fundem)
        var statics = new bool[length];
        var segment = 0;
        foreach (var (span, type, _) in baseSpans)
        {
            cancellationToken.ThrowIfCancellationRequested();
            segment++;
            var start = Math.Max(0, span.Start);
            var end = Math.Min(length, span.End);
            for (var i = start; i < end; i++)
            {
                types[i] = type + 1;
                segments[i] = segment;
            }
        }

        foreach (var span in staticSpans)
        {
            var start = Math.Max(0, span.Start);
            var end = Math.Min(length, span.End);
            for (var i = start; i < end; i++)
            {
                statics[i] = true;
            }
        }

        // 3) Emite por linha (quebra de linha nunca faz parte de um token).
        var data = new List<int>(baseSpans.Count * 5);
        var previousLine = 0;
        var previousStart = 0;
        foreach (var line in text.Lines)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var lineStart = line.Start;
            var lineEnd = line.End;
            var i = lineStart;
            while (i < lineEnd)
            {
                var type = types[i];
                if (type == 0)
                {
                    i++;
                    continue;
                }

                var seg = segments[i];
                var isStatic = statics[i];
                var j = i + 1;
                while (j < lineEnd && types[j] == type && segments[j] == seg && statics[j] == isStatic)
                {
                    j++;
                }

                var lineNumber = line.LineNumber;
                var startChar = i - lineStart;
                var deltaLine = lineNumber - previousLine;
                var deltaStart = deltaLine == 0 ? startChar - previousStart : startChar;
                data.Add(deltaLine);
                data.Add(deltaStart);
                data.Add(j - i);
                data.Add(type - 1);
                data.Add(isStatic ? StaticModifierBit : 0);
                previousLine = lineNumber;
                previousStart = startChar;
                i = j;
            }
        }

        return data.ToArray();
    }
}
