using System.Text.Json.Nodes;
using ModBridge.Runtime;
using Xunit;

namespace ModBridge.Runtime.Tests;

/// <summary>ModBridge e motor-llm na mesma pasta: achar o motor ao lado e trazer as configurações de antes.</summary>
public sealed class PortablePackageTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("mb-pacote-").FullName;

    private string Old => Path.Combine(_root, "antiga");

    private string New => Path.Combine(_root, "app", "dados");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Motor_ConfiguredWins_ThenTheOneBeside()
    {
        var exe = Path.Combine(_root, "app", "ModBridge.exe");
        Assert.Null(MotorLocator.Find(null, exe));
        Assert.Null(MotorLocator.Find("", null));

        var beside = Write(Path.Combine(_root, "app", MotorLocator.FileName), "x");
        var other = Write(Path.Combine(_root, "outro", MotorLocator.FileName), "x");
        Assert.Equal(beside, MotorLocator.Find("", exe));
        Assert.Equal(other, MotorLocator.Find(other, exe));

        // a pasta foi para outro PC: o caminho gravado não existe mais
        Assert.Equal(beside, MotorLocator.Find(@"Z:\sumiu\MotorLLM.exe", exe));
    }

    [Fact]
    public void Motor_AcceptsTheOldName_AndPrefersTheNewOne()
    {
        var exe = Path.Combine(_root, "app", "ModBridge.exe");
        var old = Write(Path.Combine(_root, "app", "EvMachMotorLLM.exe"), "x");
        Assert.Equal(old, MotorLocator.Find(null, exe));
        var current = Write(Path.Combine(_root, "app", "MotorLLM.exe"), "x");
        Assert.Equal(current, MotorLocator.Find(null, exe));
        Assert.Equal(old, MotorLocator.Find(old, exe));

        // o motor foi atualizado na pasta dele: o caminho gravado tem o nome antigo, que já não existe
        var updated = Write(Path.Combine(_root, "motor", "MotorLLM.exe"), "x");
        Assert.Equal(updated, MotorLocator.Find(Path.Combine(_root, "motor", "EvMachMotorLLM.exe"), exe));
    }

    [Fact]
    public void Import_CopiesOnlyWhatIsMissing_AndKeepsTheOldFolder()
    {
        Assert.False(PortableImport.IsAvailable(New, Old));
        Write(Path.Combine(Old, "studio.json"), """{"theme":"dark","motorLlmPath":"C:\\velho\\MotorLLM.exe"}""");
        Write(Path.Combine(Old, "audio.json"), "antigo");
        Write(Path.Combine(Old, "avatares", "Lucy", "avatar.json"), "lucy");
        Write(Path.Combine(Old, "bridge.json"), "do bridge em execução");
        // o motor-llm já criou a pasta e gravou o dele
        Write(Path.Combine(New, "config.json"), "do motor");
        Write(Path.Combine(New, "audio.json"), "novo");
        Assert.True(PortableImport.IsAvailable(New, Old));

        PortableImport.Import(New, Old, motorBeside: true);

        var settings = JsonNode.Parse(File.ReadAllText(Path.Combine(New, "studio.json")))!.AsObject();
        Assert.Equal("dark", (string?)settings["theme"]);
        Assert.False(settings.ContainsKey("motorLlmPath"));
        Assert.Equal("novo", File.ReadAllText(Path.Combine(New, "audio.json")));
        Assert.Equal("lucy", File.ReadAllText(Path.Combine(New, "avatares", "Lucy", "avatar.json")));
        Assert.Equal("do motor", File.ReadAllText(Path.Combine(New, "config.json")));
        Assert.False(File.Exists(Path.Combine(New, "bridge.json")));
        Assert.Contains("velho", File.ReadAllText(Path.Combine(Old, "studio.json")), StringComparison.Ordinal);
        Assert.False(PortableImport.IsAvailable(New, Old));
    }

    [Fact]
    public void Decline_DoesNotAskAgain()
    {
        Write(Path.Combine(Old, "studio.json"), "{}");
        PortableImport.Decline(New);
        Assert.False(PortableImport.IsAvailable(New, Old));
    }

    private static string Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }
}
