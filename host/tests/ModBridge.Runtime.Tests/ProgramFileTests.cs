using ModBridge.Installers;
using Xunit;

namespace ModBridge.Runtime.Tests;

public sealed class ProgramFileTests
{
    [Fact]
    public void TheGameFindsWhereModBridgeIs_EvenAfterItMoves()
    {
        var home = Path.Combine(Path.GetTempPath(), "modbridge-tests", "programa-" + Guid.NewGuid().ToString("N"));
        try
        {
            foreach (var program in new[] { @"C:\Jogos\ModBridge.exe", @"D:\Outro lugar é aqui\ModBridge.exe", @"D:\Outro lugar é aqui\ModBridge.exe" })
            {
                ProgramFile.Tell(home, program);
                Assert.Equal(program, File.ReadAllText(Path.Combine(home, ProgramFile.FileName)));
            }

            Assert.Single(Directory.GetFiles(home));
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }
}
