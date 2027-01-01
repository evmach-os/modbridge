using System.Runtime.InteropServices;

namespace ModBridge.Installers;

/// <summary>A placa de vídeo deste computador e o que ela aceita. A mesma regra está no menu dentro do jogo (<c>mb-menu</c>, <c>card</c>).</summary>
/// <param name="Dlss">Amplia a imagem com o DLSS (RTX).</param>
/// <param name="Frames">Gera os quadros da NVIDIA (RTX 40 ou mais nova).</param>
public sealed record GraphicsCard(string Name, bool Dlss, bool Frames)
{
    private const int Nvidia = 0x10DE;

    /// <summary>A NVIDIA numera as placas em ordem de geração, e a RTX 40 começa aqui.</summary>
    private const int FirstRtx40 = 0x2600;

    private static readonly Lazy<GraphicsCard?> s_here = new(() => OperatingSystem.IsWindows() ? Best(Read()) : null);

    /// <summary>A deste computador; nulo = não deu para saber, e nada é escondido.</summary>
    public static GraphicsCard? Here => s_here.Value;

    /// <summary>O que uma placa aceita, pelo fabricante, pelo número e pelo nome dela.</summary>
    public static GraphicsCard Of(int vendor, int device, string name)
    {
        var rtx = vendor == Nvidia && name.Contains("RTX", StringComparison.OrdinalIgnoreCase);
        return new GraphicsCard(name.Replace("NVIDIA ", "", StringComparison.OrdinalIgnoreCase).Trim(), rtx, rtx && device >= FirstRtx40);
    }

    /// <summary>Com mais de uma, a que aceita mais.</summary>
    public static GraphicsCard? Best(IEnumerable<GraphicsCard> cards) => cards.OrderByDescending(c => c.Frames).ThenByDescending(c => c.Dlss).FirstOrDefault();

    private static List<GraphicsCard> Read()
    {
        var cards = new List<GraphicsCard>();
        try
        {
            var id = typeof(IFactory).GUID;
            if (CreateDXGIFactory1(in id, out var factory) < 0)
            {
                return cards;
            }

            for (uint i = 0; factory.EnumAdapters1(i, out var adapter) >= 0; i++)
            {
                const uint software = 2;
                if (adapter.GetDesc1(out var d) >= 0 && (d.Flags & software) == 0)
                {
                    cards.Add(Of((int)d.VendorId, (int)d.DeviceId, d.Description));
                }
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or DllNotFoundException or EntryPointNotFoundException)
        {
            // Sem saber a placa, tudo continua à mostra.
        }

        return cards;
    }

    [DllImport("dxgi.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CreateDXGIFactory1(in Guid id, out IFactory factory);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Description1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Description;
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public nuint DedicatedVideoMemory;
        public nuint DedicatedSystemMemory;
        public nuint SharedSystemMemory;
        public long Luid;
        public uint Flags;
    }

    // Só a última de cada uma é chamada; as outras guardam o lugar na tabela do Windows.
    [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFactory
    {
        void SetPrivateData();
        void SetPrivateDataInterface();
        void GetPrivateData();
        void GetParent();
        void EnumAdapters();
        void MakeWindowAssociation();
        void GetWindowAssociation();
        void CreateSwapChain();
        void CreateSoftwareAdapter();

        [PreserveSig]
        int EnumAdapters1(uint index, out IAdapter adapter);
    }

    [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAdapter
    {
        void SetPrivateData();
        void SetPrivateDataInterface();
        void GetPrivateData();
        void GetParent();
        void EnumOutputs();
        void GetDesc();
        void CheckInterfaceSupport();

        [PreserveSig]
        int GetDesc1(out Description1 description);
    }
}
