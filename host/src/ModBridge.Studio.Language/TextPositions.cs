using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace ModBridge.Studio.Language;

/// <summary>Conversões entre posições do Roslyn (offset 0-based) e do Monaco (linha/coluna 1-based, UTF-16).</summary>
internal static class TextPositions
{
    /// <summary>Offset a partir de linha/coluna 1-based (valores fora do texto são ajustados para dentro).</summary>
    public static int ToOffset(SourceText text, int line, int column)
    {
        var lines = text.Lines;
        var lineIndex = Math.Clamp(line - 1, 0, lines.Count - 1);
        var textLine = lines[lineIndex];
        var offset = textLine.Start + Math.Max(0, column - 1);
        return Math.Min(offset, textLine.End);
    }

    /// <summary>Linha/coluna 1-based de um offset.</summary>
    public static (int Line, int Column) ToLineColumn(SourceText text, int offset)
    {
        var position = text.Lines.GetLinePosition(Math.Clamp(offset, 0, text.Length));
        return (position.Line + 1, position.Character + 1);
    }

    /// <summary>Converte uma troca de texto do Roslyn em edição 1-based.</summary>
    public static TextEditInfo ToEdit(SourceText text, TextChange change)
    {
        var (startLine, startColumn) = ToLineColumn(text, change.Span.Start);
        var (endLine, endColumn) = ToLineColumn(text, change.Span.End);
        return new TextEditInfo(startLine, startColumn, endLine, endColumn, change.NewText ?? string.Empty);
    }

    /// <summary>Converte uma linha/coluna do Roslyn (0-based) em 1-based.</summary>
    public static (int StartLine, int StartColumn, int EndLine, int EndColumn) ToRange(FileLinePositionSpan span) =>
        (span.StartLinePosition.Line + 1, span.StartLinePosition.Character + 1,
         span.EndLinePosition.Line + 1, span.EndLinePosition.Character + 1);

    /// <summary>Quebra de linha predominante do texto (a primeira encontrada); sem quebras, a do sistema.</summary>
    public static string DetectNewLine(SourceText text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch == '\n')
            {
                return i > 0 && text[i - 1] == '\r' ? "\r\n" : "\n";
            }

            if (ch == '\r' && (i + 1 >= text.Length || text[i + 1] != '\n'))
            {
                return "\r";
            }
        }

        return Environment.NewLine;
    }
}
