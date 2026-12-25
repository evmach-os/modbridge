using ModBridge.Studio.Language;
using Xunit;

namespace ModBridge.Studio.Tests;

/// <summary>Token decodificado (linha/coluna 1-based, para comparar com <see cref="TestUtil.Find"/>).</summary>
internal sealed record DecodedToken(int Line, int Column, int Length, string Type, bool IsStatic, string Text);

/// <summary>Utilitários dos testes do Studio.</summary>
internal static class TestUtil
{
    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Normaliza quebras de linha para <c>\n</c> (o arquivo de teste pode estar com CRLF).</summary>
    public static string Code(string text) => text.ReplaceLineEndings("\n");

    /// <summary>Caminho de um documento avulso (sem projeto aberto; o arquivo não precisa existir).</summary>
    public static string LoosePath(string fileName) =>
        Path.Combine(Path.GetTempPath(), "modbridge-studio-tests", "avulsos", Guid.NewGuid().ToString("N"), fileName);

    /// <summary>Linha/coluna (1-based) da <paramref name="occurrence"/>-ésima ocorrência de <paramref name="marker"/>.</summary>
    public static (int Line, int Column) Find(string text, string marker, int occurrence = 0, int offset = 0)
    {
        var index = -1;
        for (var i = 0; i <= occurrence; i++)
        {
            index = text.IndexOf(marker, index + 1, StringComparison.Ordinal);
            Assert.True(index >= 0, $"marcador '{marker}' (ocorrência {occurrence}) não encontrado");
        }

        index += offset;
        var line = 1;
        var lineStart = 0;
        for (var i = 0; i < index; i++)
        {
            if (text[i] == '\n')
            {
                line++;
                lineStart = i + 1;
            }
        }

        return (line, index - lineStart + 1);
    }

    /// <summary>Decodifica semantic tokens LSP em tokens absolutos (1-based).</summary>
    public static IReadOnlyList<DecodedToken> Decode(int[] data, string text)
    {
        Assert.True(data.Length % 5 == 0, "semantic tokens devem vir em grupos de 5");
        var lines = text.Split('\n');
        var result = new List<DecodedToken>();
        var line = 0;
        var start = 0;
        for (var i = 0; i < data.Length; i += 5)
        {
            var deltaLine = data[i];
            var deltaStart = data[i + 1];
            var length = data[i + 2];
            var type = data[i + 3];
            var modifiers = data[i + 4];
            Assert.True(deltaLine >= 0, "deltaLine negativo");
            line += deltaLine;
            start = deltaLine == 0 ? start + deltaStart : deltaStart;
            Assert.True(line < lines.Length, "token além do fim do texto");
            var lineText = lines[line].TrimEnd('\r');
            Assert.True(start + length <= lineText.Length, $"token atravessa o fim da linha {line + 1}");
            result.Add(new DecodedToken(
                line + 1,
                start + 1,
                length,
                LanguageService.TokenTypes[type],
                (modifiers & 1) != 0,
                lineText.Substring(start, length)));
        }

        return result;
    }

    /// <summary>Token que começa na linha/coluna dada (ou nulo).</summary>
    public static DecodedToken? TokenAt(IReadOnlyList<DecodedToken> tokens, (int Line, int Column) position) =>
        tokens.FirstOrDefault(t => t.Line == position.Line && t.Column == position.Column);

    /// <summary>Aplica edições (posições relativas ao texto original) de trás para frente.</summary>
    public static string ApplyEdits(string text, IReadOnlyList<TextEditInfo> edits)
    {
        var lineStarts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                lineStarts.Add(i + 1);
            }
        }

        int Offset(int line, int column) => lineStarts[line - 1] + column - 1;

        var ordered = edits
            .Select(e => (Start: Offset(e.StartLine, e.StartColumn), End: Offset(e.EndLine, e.EndColumn), e.NewText))
            .OrderByDescending(e => e.Start)
            .ToList();
        var result = text;
        foreach (var (start, end, newText) in ordered)
        {
            result = result[..start] + newText + result[end..];
        }

        return result;
    }
}

/// <summary>Projeto temporário com o manifesto e as pastas-padrão (STUDIO-CONTRACTS §1).</summary>
internal sealed class TempProject : IDisposable
{
    public TempProject()
    {
        Root = Path.Combine(Path.GetTempPath(), "modbridge-studio-tests", "projetos", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        File.WriteAllText(
            Path.Combine(Root, "modbridge.project.json"),
            """{ "formatVersion": 1, "name": "Teste", "description": "", "sdkVersion": "0.1", "tickMs": 50, "session": "" }""");
        foreach (var folder in new[] { "Principal", "Eventos", "Acoes/Sincronas", "Acoes/Assincronas", "Conexoes", "Compartilhado" })
        {
            Directory.CreateDirectory(Path.Combine(Root, folder.Replace('/', Path.DirectorySeparatorChar)));
        }
    }

    public string Root { get; }

    /// <summary>Escreve um arquivo (caminho relativo com <c>/</c>) e devolve o caminho completo.</summary>
    public string Write(string relativePath, string text)
    {
        var full = Path.GetFullPath(Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, TestUtil.Code(text));
        return full;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // Limpeza de temporário: melhor esforço.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
