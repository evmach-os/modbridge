using Microsoft.Win32;
using ModBridge.Runtime;
using Xunit;

namespace ModBridge.Runtime.Tests;

public sealed class LinkProtocolTests
{
    [Fact]
    public void Register_FollowsTheProgram_AndLeavesNothingBehind()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var scheme = $"modbridge-teste-{Guid.NewGuid():N}";
        try
        {
            Assert.Null(LinkProtocol.Program(scheme));
            LinkProtocol.Register(@"C:\Uma pasta\ModBridge.exe", scheme);
            LinkProtocol.Register(@"D:\Outra\ModBridge.exe", scheme);
            Assert.Equal(@"D:\Outra\ModBridge.exe", LinkProtocol.Program(scheme));
            using var command = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{scheme}\shell\open\command");
            Assert.Equal("\"D:\\Outra\\ModBridge.exe\" \"%1\"", command!.GetValue(null));
        }
        finally
        {
            LinkProtocol.Unregister(scheme);
        }

        using var left = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{scheme}");
        Assert.Null(left);
        LinkProtocol.Unregister(scheme);
        Assert.Throws<ArgumentException>(() => LinkProtocol.Unregister(""));
    }
}
