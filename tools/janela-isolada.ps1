<#
.SYNOPSIS
  Abre um programa numa área de trabalho separada do Windows, para testar janelas sem tocar na tela, no foco, no mouse nem no
  teclado de quem está usando o computador.
  Abre sem som (`sem-som.ps1`), e o volume dele volta ao que era no fim; MODBRIDGE_TESTE_COM_SOM=1 deixa o som.
  O programa começa na pasta dele; MODBRIDGE_PASTA_DO_JOGO escolhe outra (o Resident Evil 4 de 2005 começa um nível acima).
.EXAMPLE
  $env:MODBRIDGE_HOME = "$env:TEMP\mb-teste"; $env:MODBRIDGE_TEST_INSTANCE = "1"; $env:MODBRIDGE_STUDIO_CDP_PORT = "9333"
  tools/janela-isolada.ps1 abrir ModBridge.exe --studio     # devolve o PID
  tools/janela-isolada.ps1 janelas 1234                     # as janelas do processo: handle, posição, área da página, título
  tools/janela-isolada.ps1 mensagem 0x5051A 0x0112 0xF030   # manda uma mensagem do Windows (aqui, maximizar)
#>
param([Parameter(Mandatory)][ValidateSet('abrir', 'janelas', 'mensagem')][string]$Acao, [Parameter(ValueFromRemainingArguments)][string[]]$Resto)
$ErrorActionPreference = 'Stop'
Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Text; using System.Threading;
public static class AreaIsolada {
  const string Nome = "ModBridgeTestes";
  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct SI { public int cb; public string r; public string desktop; public string title; public int x, y, w, h, cx, cy, fill, flags; public short show, r2; public IntPtr r3, i, o, e; }
  [StructLayout(LayoutKind.Sequential)] struct PI { public IntPtr process, thread; public int pid, tid; }
  [StructLayout(LayoutKind.Sequential)] public struct R { public int L, T, Ri, B; }
  [StructLayout(LayoutKind.Sequential)] public struct P { public int X, Y; }
  delegate bool Each(IntPtr h, IntPtr p);
  [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateDesktop(string n, IntPtr d, IntPtr m, int f, uint a, IntPtr s);
  [DllImport("user32.dll", SetLastError = true)] static extern bool SetThreadDesktop(IntPtr d);
  [DllImport("user32.dll")] static extern bool EnumDesktopWindows(IntPtr d, Each e, IntPtr p);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
  [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out R r);
  [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out R r);
  [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr h, ref P p);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
  [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr c);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h, uint m, IntPtr w, IntPtr l, uint f, uint t, out IntPtr r);
  [StructLayout(LayoutKind.Sequential)] struct Rotulo { public IntPtr sid; public int atributos; }
  [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
  [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
  [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr h);
  [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr p, uint a, out IntPtr t);
  [DllImport("advapi32.dll", SetLastError = true)] static extern bool DuplicateTokenEx(IntPtr t, uint a, IntPtr s, int nivel, int tipo, out IntPtr n);
  [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool ConvertStringSidToSid(string s, out IntPtr sid);
  [DllImport("advapi32.dll", SetLastError = true)] static extern bool SetTokenInformation(IntPtr t, int classe, ref Rotulo r, int n);
  [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CreateProcessAsUser(IntPtr t, string app, StringBuilder cmd, IntPtr a, IntPtr b, bool i, uint f, IntPtr env, string dir, ref SI si, out PI pi);
  // O programa abre no nível normal do Windows, como a Steam abre um jogo, mesmo que o terminal seja de administrador:
  // nesse nível o OpenXR ignora XR_RUNTIME_JSON, e o headset simulado não aparece.
  static IntPtr NivelNormal() {
    IntPtr meu, novo, sid;
    if (!OpenProcessToken(GetCurrentProcess(), 0x8B, out meu)) throw new System.ComponentModel.Win32Exception();
    try { if (!DuplicateTokenEx(meu, 0, IntPtr.Zero, 2, 1, out novo)) throw new System.ComponentModel.Win32Exception(); } finally { CloseHandle(meu); }
    if (!ConvertStringSidToSid("S-1-16-8192", out sid)) throw new System.ComponentModel.Win32Exception();
    try { var r = new Rotulo(); r.sid = sid; r.atributos = 0x20; if (!SetTokenInformation(novo, 25, ref r, Marshal.SizeOf(r) + 12)) throw new System.ComponentModel.Win32Exception(); } finally { LocalFree(sid); }
    return novo;
  }
  static T Dentro<T>(Func<IntPtr, T> f) {
    T r = default(T); Exception erro = null;
    var t = new Thread(() => { try { var d = CreateDesktop(Nome, IntPtr.Zero, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero); if (d == IntPtr.Zero || !SetThreadDesktop(d)) throw new System.ComponentModel.Win32Exception(); r = f(d); } catch (Exception e) { erro = e; } });
    t.Start(); t.Join(); if (erro != null) throw erro; return r;
  }
  public static int Abrir(string linha, string pasta) { return Dentro(d => {
    var si = new SI(); si.cb = Marshal.SizeOf(si); si.desktop = Nome; PI pi;
    // BELOW_NORMAL: quem está jogando tem a vez
    var nivel = NivelNormal();
    try { if (!CreateProcessAsUser(nivel, null, new StringBuilder(linha), IntPtr.Zero, IntPtr.Zero, false, 0x4000, IntPtr.Zero, pasta, ref si, out pi)) throw new System.ComponentModel.Win32Exception(); } finally { CloseHandle(nivel); }
    return pi.pid; }); }
  public static string[] Janelas(int pid) { try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { } return Dentro(d => {
    var l = new List<string>();
    EnumDesktopWindows(d, (h, p) => { int dono; GetWindowThreadProcessId(h, out dono); if (dono != pid || !IsWindowVisible(h)) return true;
      R w, c; var o = new P(); GetWindowRect(h, out w); GetClientRect(h, out c); ClientToScreen(h, ref o); var s = new StringBuilder(200); GetWindowText(h, s, 200);
      l.Add(string.Format("0x{0:X} janela {1},{2} {3}x{4} pagina {5},{6} {7}x{8} {9} [{10}]", h.ToInt64(), w.L, w.T, w.Ri - w.L, w.B - w.T, o.X, o.Y, c.Ri, c.B, IsZoomed(h) ? "maximizada" : "normal", s)); return true; }, IntPtr.Zero);
    return l.ToArray(); }); }
  public static long Mensagem(long h, uint m, long w, long l) { return Dentro(d => { IntPtr r; SendMessageTimeout(new IntPtr(h), m, new IntPtr(w), new IntPtr(l), 2, 5000, out r); return r.ToInt64(); }); }
}
'@
switch ($Acao) {
  'abrir' {
    $exe = (Resolve-Path $Resto[0]).Path
    $argumentos = ($Resto | Select-Object -Skip 1 | ForEach-Object { if ($_ -match '\s') { "`"$_`"" } else { $_ } }) -join ' '
    $pasta = if ($env:MODBRIDGE_PASTA_DO_JOGO) { $env:MODBRIDGE_PASTA_DO_JOGO } else { Split-Path $exe }
    $processo = [AreaIsolada]::Abrir("`"$exe`" $argumentos", $pasta)
    if ($env:MODBRIDGE_TESTE_COM_SOM -ne '1') {
      # Na área isolada também: uma janela, mesmo escondida, tiraria o foco de quem está usando o computador.
      $null = [AreaIsolada]::Abrir("powershell -NoProfile -ExecutionPolicy Bypass -File `"$PSScriptRoot\sem-som.ps1`" $processo", $PSScriptRoot)
    }
    $processo
  }
  'janelas' { [AreaIsolada]::Janelas([int]$Resto[0]) }
  'mensagem' { $n = $Resto | ForEach-Object { [long]$_ }; [AreaIsolada]::Mensagem($n[0], [uint32]$n[1], $n[2], $(if ($n.Count -gt 3) { $n[3] } else { 0 })) }
}
