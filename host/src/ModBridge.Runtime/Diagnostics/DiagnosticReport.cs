using System.IO.Compression;
using System.Text;

namespace ModBridge.Runtime.Diagnostics;

/// <summary>Um arquivo do relatório, já limpo: é exatamente isto que vai para o <c>.zip</c> e que a prévia mostra.</summary>
public sealed record DiagnosticFile(string Name, string Text);

/// <summary>Monta o relatório de diagnóstico. Nunca envia nada.</summary>
public static class DiagnosticReport
{
    private const int MaxLogChars = 200_000;
    private const int MaxDetailedChars = 4_000_000;

    /// <summary>O <c>.md</c> e os logs, limpos.</summary>
    /// <param name="items">O resultado das checagens.</param>
    /// <param name="logs">Nome no relatório e caminho no disco.</param>
    /// <param name="version">Versão do ModBridge.</param>
    /// <param name="redactor">Quem limpa.</param>
    /// <param name="detailed">O registro detalhado está ligado: leva um trecho maior de cada log.</param>
    public static IReadOnlyList<DiagnosticFile> Build(
        IReadOnlyList<DiagnosticItem> items, IEnumerable<(string Name, string Path)> logs, string version, ReportRedactor? redactor = null,
        bool detailed = false)
    {
        redactor ??= new ReportRedactor();
        var md = new StringBuilder();
        md.AppendLine("# Diagnóstico do ModBridge").AppendLine();
        md.AppendLine($"- Versão: {version}");
        md.AppendLine($"- Windows: {Environment.OSVersion.Version}");
        md.AppendLine($"- Data: {DateTime.Now:yyyy-MM-dd HH:mm}").AppendLine();
        foreach (var group in items.GroupBy(i => i.Group))
        {
            md.AppendLine($"## {group.Key}").AppendLine();
            foreach (var item in group)
            {
                md.AppendLine($"- {Mark(item.Level)} **{redactor.Clean(item.Title)}**: {redactor.Clean(item.Text)}");
            }

            md.AppendLine();
        }

        md.AppendLine("Nome de usuário, pastas, IPs, chaves, convites e linhas com possível conversa foram retirados.");
        var files = new List<DiagnosticFile> { new("diagnostico.md", md.ToString()) };
        foreach (var (name, path) in logs)
        {
            if (ReadTail(path, detailed ? MaxDetailedChars : MaxLogChars) is { Length: > 0 } text)
            {
                files.Add(new DiagnosticFile(name, redactor.CleanLog(text)));
            }
        }

        return files;
    }

    /// <summary>Grava o <c>.zip</c>.</summary>
    public static void Save(string zipPath, IReadOnlyList<DiagnosticFile> files)
    {
        using var stream = File.Create(zipPath);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        foreach (var file in files)
        {
            using var writer = new StreamWriter(zip.CreateEntry(file.Name, CompressionLevel.Optimal).Open(), new UTF8Encoding(false));
            writer.Write(file.Text);
        }
    }

    private static string Mark(DiagnosticLevel level) => level switch
    {
        DiagnosticLevel.Ok => "[ok]",
        DiagnosticLevel.Info => "[info]",
        DiagnosticLevel.Warning => "[atenção]",
        _ => "[problema]",
    };

    private static string? ReadTail(string path, int most)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            if (stream.Length > most)
            {
                stream.Seek(-most, SeekOrigin.End);
                reader.ReadLine(); // a linha cortada no meio
            }

            return reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"(não foi possível ler: {ex.GetType().Name})";
        }
    }
}
