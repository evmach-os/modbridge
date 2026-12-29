<#
.SYNOPSIS
  Tira o som de um programa enquanto ele estiver aberto, e devolve o volume dele no fim. O `janela-isolada.ps1 abrir` já chama este.
  O Windows guarda o volume de cada programa: sem devolver, o jogo abriria mudo para a pessoa.
.EXAMPLE
  tools/sem-som.ps1 1234          # espera o processo 1234 fechar
  tools/sem-som.ps1 1234 -Ver     # só mostra as sessões de som dele: mudo e volume
#>
param([Parameter(Mandatory)][int]$Processo, [switch]$Ver)
$ErrorActionPreference = 'Stop'
Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Diagnostics; using System.Runtime.InteropServices; using System.Threading;
[ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class Aparelhos { }
[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface IAparelhos { [PreserveSig] int Lista(int fluxo, int estado, out ILista l); }
[ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface ILista { [PreserveSig] int Total(out int n); [PreserveSig] int Item(int i, out IAparelho a); }
[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface IAparelho { [PreserveSig] int Ativa(ref Guid id, int contexto, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o); }
[ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface ISons { int x1(); int x2(); [PreserveSig] int Sessoes(out ISessoes s); }
[ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface ISessoes { [PreserveSig] int Total(out int n); [PreserveSig] int Item(int i, [MarshalAs(UnmanagedType.IUnknown)] out object s); }
[ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface ISessao { int x1(); int x2(); int x3(); int x4(); int x5(); int x6(); int x7(); int x8(); int x9(); int x10(); [PreserveSig] int Chave([MarshalAs(UnmanagedType.LPWStr)] out string s); [PreserveSig] int Dono(out int pid); }
[ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface IVolume { [PreserveSig] int Muda(float v, ref Guid c); [PreserveSig] int Le(out float v); [PreserveSig] int Mudo(bool m, ref Guid c); [PreserveSig] int LeMudo(out bool m); }
public static class SemSom {
  static List<KeyValuePair<string, IVolume>> De(int pid) {
    var r = new List<KeyValuePair<string, IVolume>>(); ILista l; int n;
    if (((IAparelhos)new Aparelhos()).Lista(0, 1, out l) != 0 || l.Total(out n) != 0) return r;
    for (int i = 0; i < n; i++) { IAparelho a; object o; ISessoes s; int t; var id = typeof(ISons).GUID;
      if (l.Item(i, out a) != 0 || a.Ativa(ref id, 23, IntPtr.Zero, out o) != 0 || ((ISons)o).Sessoes(out s) != 0 || s.Total(out t) != 0) continue;
      for (int j = 0; j < t; j++) { object x; int dono; string chave; if (s.Item(j, out x) != 0) continue; var c = (ISessao)x;
        c.Dono(out dono); if (dono != pid || c.Chave(out chave) != 0) continue; r.Add(new KeyValuePair<string, IVolume>(i + chave, (IVolume)x)); } }
    return r; }
  public static string[] Ver(int pid) { var r = new List<string>(); foreach (var s in De(pid)) { bool m; float v; s.Value.LeMudo(out m); s.Value.Le(out v); r.Add("mudo " + m + " volume " + v); } return r.ToArray(); }
  public static void Vigia(int pid) {
    var nossos = new Dictionary<string, IVolume>(); var vistos = new HashSet<string>(); var c = Guid.Empty; Process p;
    try { p = Process.GetProcessById(pid); } catch (ArgumentException) { return; }
    do { try { foreach (var s in De(pid)) { if (!vistos.Add(s.Key)) continue; bool m; s.Value.LeMudo(out m);
            // Quem já estava mudo por escolha da pessoa continua assim.
            if (!m && s.Value.Mudo(true, ref c) == 0) nossos[s.Key] = s.Value; } } catch (COMException) { } } while (!p.WaitForExit(100));
    foreach (var v in nossos.Values) v.Mudo(false, ref c); }
}
'@
if ($Ver) { [SemSom]::Ver($Processo) } else { [SemSom]::Vigia($Processo) }
