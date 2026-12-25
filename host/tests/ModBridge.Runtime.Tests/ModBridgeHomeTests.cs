using ModBridge.Runtime;
using Xunit;

namespace ModBridge.Runtime.Tests;

/// <summary>Pasta de dados e modo portátil ("dados" ao lado do ModBridge.exe).</summary>
public sealed class ModBridgeHomeTests
{
    [Fact]
    public void Resolve_EmptyHome_IsLocalAppDataModBridge()
    {
        var expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ModBridge");
        Assert.Equal(expected, ModBridgeHome.Resolve(null));
        Assert.Equal(expected, ModBridgeHome.Resolve("  "));
    }

    [Fact]
    public void Resolve_ExplicitHome_IsUsedAsIs()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mb-home-" + Guid.NewGuid().ToString("N"));
        Assert.Equal(Path.GetFullPath(dir), ModBridgeHome.Resolve(dir));
    }

    [Fact]
    public void DetectPortableDirectory_OnlyWithTheDadosFolderBesideTheExe()
    {
        var root = Path.Combine(Path.GetTempPath(), "mb-portatil-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var exe = Path.Combine(root, "ModBridge.exe");
            Assert.Null(ModBridgeHome.DetectPortableDirectory(exe));
            Assert.Null(ModBridgeHome.DetectPortableDirectory(null));

            var dados = Path.Combine(root, ModBridgeHome.PortableFolderName);
            Directory.CreateDirectory(dados);
            Assert.Equal(dados, ModBridgeHome.DetectPortableDirectory(exe));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void SharedDirectory_IsInsideTheCompanyFolderOfProgramData() =>
        Assert.Equal(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Evmach", "ModBridge"),
            ModBridgeHome.SharedDirectory);

    [Fact]
    public void CanWrite_LeavesNothingBehind()
    {
        var root = Directory.CreateTempSubdirectory("mb-escrita-").FullName;
        try
        {
            Assert.True(ModBridgeHome.CanWrite(root));
            Assert.Empty(Directory.EnumerateFileSystemEntries(root));
            Assert.False(ModBridgeHome.CanWrite(Path.Combine(root, "nao-existe")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void PathOf_IsInsideTheDataDirectory() =>
        Assert.Equal(Path.Combine(ModBridgeHome.Directory, "studio.json"), ModBridgeHome.PathOf("studio.json"));
}
