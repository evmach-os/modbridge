using System.Text.Json;
using System.Text.Json.Nodes;

namespace ModBridge.Runtime;

/// <summary>
/// Trazer para a pasta escolhida (ao lado do programa ou no ProgramData) o que a pessoa já tinha em
/// <c>%LOCALAPPDATA%\ModBridge</c>. Sem isso, o ModBridge abriria como se fosse a primeira vez.
/// </summary>
/// <remarks>Só copia: a pasta antiga fica como está, e nada que já exista na nova é trocado.</remarks>
public static class PortableImport
{
    private const string SettingsFile = "studio.json";

    /// <summary>Configurações, áudio, sala de amigos, avatares criados e a memória dos nativos. Prints, clipes e logs ficam onde estão.</summary>
    private static readonly string[] s_items = [SettingsFile, "audio.json", "coop.json", "avatares", "nativos"];

    /// <summary>Esta pasta já foi usada pelo ModBridge?</summary>
    public static bool HasSettings(string home) => File.Exists(Path.Combine(home, SettingsFile));

    /// <summary>Há o que oferecer? A pasta nova ainda não tem configurações e a antiga tem.</summary>
    /// <param name="newHome">A pasta portátil.</param>
    /// <param name="oldHome">A pasta de antes (<c>ModBridgeHome.Resolve(null)</c>).</param>
    public static bool IsAvailable(string newHome, string oldHome) =>
        !HasSettings(newHome) && HasSettings(oldHome);

    /// <summary>Copia para a pasta nova. As configurações vão por último: se algo falhar antes, a oferta volta.</summary>
    /// <param name="newHome">A pasta portátil.</param>
    /// <param name="oldHome">A pasta de antes.</param>
    /// <param name="motorBeside">Há um motor-llm ao lado do ModBridge: o caminho do antigo não vem junto.</param>
    public static void Import(string newHome, string oldHome, bool motorBeside)
    {
        Directory.CreateDirectory(newHome);
        foreach (var item in s_items.Skip(1))
        {
            CopyMissing(Path.Combine(oldHome, item), Path.Combine(newHome, item));
        }

        var text = File.ReadAllText(Path.Combine(oldHome, SettingsFile));
        if (motorBeside)
        {
            try
            {
                if (JsonNode.Parse(text) is JsonObject settings && settings.Remove("motorLlmPath"))
                {
                    text = settings.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
                }
            }
            catch (JsonException)
            {
                // Arquivo estragado: vai como está, e o Studio usa o padrão.
            }
        }

        File.WriteAllText(Path.Combine(newHome, SettingsFile), text);
    }

    /// <summary>A pessoa preferiu começar do zero: grava configurações vazias para não perguntar de novo.</summary>
    /// <param name="newHome">A pasta portátil.</param>
    public static void Decline(string newHome)
    {
        Directory.CreateDirectory(newHome);
        File.WriteAllText(Path.Combine(newHome, SettingsFile), "{}");
    }

    private static void CopyMissing(string from, string to)
    {
        if (File.Exists(from))
        {
            if (!File.Exists(to))
            {
                File.Copy(from, to);
            }

            return;
        }

        if (!Directory.Exists(from))
        {
            return;
        }

        Directory.CreateDirectory(to);
        foreach (var entry in Directory.EnumerateFileSystemEntries(from))
        {
            CopyMissing(entry, Path.Combine(to, Path.GetFileName(entry)));
        }
    }
}
