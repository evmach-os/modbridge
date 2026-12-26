using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ModBridge.ScriptEngine;

/// <summary>O contrato de <c>bridge/crates/mb-script/include/mb_script.h</c>.</summary>
internal static unsafe partial class NativeMethods
{
    public const uint Abi = 1;
    private const string Library = "mb_script";

    static NativeMethods() => NativeLibrary.SetDllImportResolver(typeof(NativeMethods).Assembly, Resolve);

    [StructLayout(LayoutKind.Sequential)]
    public struct Text
    {
        public byte* Data;
        public nuint Length;
        public nuint Capacity;
    }

    /// <summary>Copia o texto e solta o original.</summary>
    public static byte[] Take(Text text)
    {
        var bytes = new ReadOnlySpan<byte>(text.Data, checked((int)text.Length)).ToArray();
        Free(text);
        return bytes;
    }

    [LibraryImport(Library, EntryPoint = "mb_script_abi")]
    public static partial uint GetAbi();

    [LibraryImport(Library, EntryPoint = "mb_script_load")]
    public static partial nint Load(ReadOnlySpan<byte> request, nuint length, delegate* unmanaged[Cdecl]<nint, byte*, nuint, byte*, nuint, nint, void> sync, nint user, out Text result);

    [LibraryImport(Library, EntryPoint = "mb_script_start")]
    public static partial Text Start(nint engine, ulong task, nuint component, ReadOnlySpan<byte> function, nuint functionLength, ReadOnlySpan<byte> args, nuint argsLength);

    [LibraryImport(Library, EntryPoint = "mb_script_resume")]
    public static partial Text Resume(nint engine, ulong call, int ok, ReadOnlySpan<byte> value, nuint length);

    [LibraryImport(Library, EntryPoint = "mb_script_cancel")]
    public static partial Text Cancel(nint engine, ulong task);

    [LibraryImport(Library, EntryPoint = "mb_script_memory")]
    public static partial nuint Memory(nint engine);

    [LibraryImport(Library, EntryPoint = "mb_script_answer")]
    public static partial void Answer(nint reply, int ok, ReadOnlySpan<byte> value, nuint length);

    [LibraryImport(Library, EntryPoint = "mb_script_free")]
    public static partial void Free(Text text);

    [LibraryImport(Library, EntryPoint = "mb_script_close")]
    public static partial void Close(nint engine);

    /// <summary>Ordem: <c>MODBRIDGE_SCRIPT_DLL</c>, ao lado do programa, na pasta <c>bridge</c> do pacote e <c>bridge/target</c> no repositório.</summary>
    private static nint Resolve(string name, Assembly assembly, DllImportSearchPath? path)
    {
        if (name != Library)
        {
            return 0;
        }

        var file = Environment.GetEnvironmentVariable("MODBRIDGE_SCRIPT_DLL");
        if (!string.IsNullOrWhiteSpace(file))
        {
            return NativeLibrary.Load(file);
        }

        if (NativeLibrary.TryLoad(Path.Combine(AppContext.BaseDirectory, "mb_script.dll"), out var handle)
            || NativeLibrary.TryLoad(Path.Combine(AppContext.BaseDirectory, "bridge", "mb_script.dll"), out handle))
        {
            return handle;
        }

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            foreach (var profile in (string[])["release", "debug"])
            {
                if (NativeLibrary.TryLoad(Path.Combine(dir.FullName, "bridge", "target", profile, "mb_script.dll"), out handle))
                {
                    return handle;
                }
            }
        }

        return 0; // o .NET monta o erro com o nome da DLL
    }
}
