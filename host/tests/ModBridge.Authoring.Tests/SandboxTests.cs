using System.Diagnostics;
using ModBridge.Authoring.Coding;
using Xunit;

namespace ModBridge.Authoring.Tests;

/// <summary>A IA só lê e grava dentro da pasta do projeto: caminhos que tentam sair dela.</summary>
public sealed class SandboxTests : IDisposable
{
    private readonly string _base = Directory.CreateTempSubdirectory("mb-cerca-").FullName;
    private readonly string _root;
    private readonly ProjectSandbox _sandbox;

    public SandboxTests()
    {
        _root = Path.Combine(_base, "projeto");
        Directory.CreateDirectory(Path.Combine(_root, "Principal"));
        Directory.CreateDirectory(Path.Combine(_base, "projeto-vizinho"));
        File.WriteAllText(Path.Combine(_root, "Principal", "Main.cs"), "class A { }");
        File.WriteAllText(Path.Combine(_base, "segredo.txt"), "segredo");
        File.WriteAllText(Path.Combine(_base, "projeto-vizinho", "x.cs"), "class X { }");
        _sandbox = new ProjectSandbox(_root);
    }

    public void Dispose() => Directory.Delete(_base, recursive: true);

    [Theory]
    [InlineData("../segredo.txt")]
    [InlineData("..\\segredo.txt")]
    [InlineData("Principal/../../segredo.txt")]
    [InlineData("Principal\\..\\..\\segredo.txt")]
    [InlineData("./../segredo.txt")]
    [InlineData("../projeto-vizinho/x.cs")]
    [InlineData("...\\segredo.txt")]
    [InlineData(".. /segredo.txt")]
    [InlineData("/Windows/win.txt")]
    [InlineData("\\Windows\\win.txt")]
    [InlineData("C:\\Windows\\win.txt")]
    [InlineData("C:win.txt")]
    [InlineData("\\\\servidor\\pasta\\x.txt")]
    [InlineData("\\\\?\\C:\\Windows\\win.txt")]
    [InlineData("//servidor/pasta/x.txt")]
    [InlineData("~/x.txt")]
    [InlineData("Principal/Main.cs:oculto.cs")]
    [InlineData("Principal/Main.cs.")]
    [InlineData("Principal/Main.cs ./x.cs")]
    [InlineData("Principal//Main.cs")]
    [InlineData("Principal/NUL.txt")]
    [InlineData("com1.cs")]
    [InlineData("%TEMP%/../../x.txt")]
    [InlineData("file:///C:/Windows/win.txt")]
    [InlineData("")]
    [InlineData(null)]
    public void Path_that_tries_to_leave_is_refused(string? path)
    {
        Assert.Throws<AuthoringException>(() => _sandbox.ResolveRead(path));
        Assert.Throws<AuthoringException>(() => _sandbox.ResolveWrite(path));
    }

    [Theory]
    [InlineData(".state/memoria.json")]
    [InlineData(".claude/settings.json")]
    [InlineData(".mcp.json")]
    [InlineData(".vscode/tasks.json")]
    [InlineData("bin/x.cs")]
    [InlineData("Principal/x.exe")]
    [InlineData("Principal/x.ps1")]
    public void Internal_folders_and_other_kinds_are_refused(string path)
    {
        Assert.Throws<AuthoringException>(() => _sandbox.ResolveRead(path));
        Assert.Throws<AuthoringException>(() => _sandbox.ResolveWrite(path));
    }

    [Fact]
    public void Manifest_and_docs_are_read_only()
    {
        Assert.Throws<AuthoringException>(() => _sandbox.ResolveWrite("modbridge.project.json"));
        Assert.Throws<AuthoringException>(() => _sandbox.ResolveWrite(".modbridge/ai/GUIA.md"));
        Assert.EndsWith("GUIA.md", _sandbox.ResolveRead(".modbridge/ai/GUIA.md"), StringComparison.Ordinal);
    }

    [Fact]
    public void Paths_inside_are_accepted()
    {
        var main = Path.Combine(_root, "Principal", "Main.cs");
        Assert.Equal(main, _sandbox.ResolveWrite("Principal/Main.cs"));
        Assert.Equal(main, _sandbox.ResolveWrite(".\\Principal\\Main.cs"));
        Assert.Equal(main, _sandbox.ResolveRead("`Principal/Main.cs`"));
        Assert.Equal("Eventos/entity.died/Novo.cs", _sandbox.Normalize("Eventos\\entity.died\\Novo.cs", write: true));
        Assert.Equal(["Principal/Main.cs"], _sandbox.List());
    }

    [Fact]
    public void Junction_to_the_outside_is_refused_and_not_listed()
    {
        // Junção não precisa de administrador (link simbólico precisaria).
        var link = Path.Combine(_root, "Atalho");
        using (var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{_base}\\projeto-vizinho\"") { CreateNoWindow = true })!)
        {
            p.WaitForExit();
        }

        Assert.True(File.Exists(Path.Combine(link, "x.cs")), "a junção precisa existir para o teste valer");
        Assert.Throws<AuthoringException>(() => _sandbox.ResolveRead("Atalho/x.cs"));
        Assert.Throws<AuthoringException>(() => _sandbox.ResolveWrite("Atalho/novo.cs"));
        Assert.DoesNotContain(_sandbox.List(), f => f.StartsWith("Atalho", StringComparison.Ordinal));
        Directory.Delete(link);
    }

    [Fact]
    public void Junction_created_after_the_proposal_is_refused_when_applying()
    {
        var edits = new EditSession(_sandbox, new DiskProjectWriter());
        edits.Write("Novo/Novo.cs", "class N { }");
        using (var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{_root}\\Novo\" \"{_base}\\projeto-vizinho\"") { CreateNoWindow = true })!)
        {
            p.WaitForExit();
        }

        Assert.Throws<AuthoringException>(() => edits.Apply("teste"));
        Assert.False(File.Exists(Path.Combine(_base, "projeto-vizinho", "Novo.cs")));
        Directory.Delete(Path.Combine(_root, "Novo"));
    }
}
