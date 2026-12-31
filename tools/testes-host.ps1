# Roda uma parte dos testes do host (.NET). A CI divide a integração entre várias máquinas, porque os testes que usam o bridge rodam em
# fila e, juntos, levam 9 minutos. A parte "resto" é tudo o que as outras não rodam: um teste novo nunca fica de fora.
# Antes: dotnet build host/ModBridge.sln -c Release
param(
    [Parameter(Mandatory)][ValidateSet('unidade', 'coop', 'partida', 'exemplos', 'jogos', 'linguagens', 'ia', 'vr', 'resto')][string]$Parte,
    [switch]$Listar
)
$ErrorActionPreference = 'Stop'
$raiz = Split-Path $PSScriptRoot
$prefixo = 'ModBridge.IntegrationTests'

if ($Parte -eq 'unidade') {
    # Dois conjuntos por vez, por causa dos 4 núcleos da CI.
    $projetos = Get-ChildItem "$raiz/host/tests/*/*.csproj", "$raiz/tools/mb-esp/tests/*/*.csproj" |
        Where-Object { $_.BaseName -notin $prefixo, 'ModBridge.Coop.Tests' -and (Select-String -Path $_ -SimpleMatch '<IsTestProject>true' -Quiet) }
    if ($projetos.Count -lt 7) { throw "só achei $($projetos.Count) conjuntos de testes" }
    $dlls = $projetos | ForEach-Object { "$($_.DirectoryName.Substring($raiz.Length + 1))/bin/Release/net10.0/$($_.BaseName).dll".Replace('\', '/') }
    if ($Listar) { return $dlls }
    dotnet test --root-directory $raiz --test-modules ($dlls -join ';') --max-parallel-test-modules 2
    exit $LASTEXITCODE
}

# O co-op espera o tempo de verdade de uma partida, e os testes dela rodam um por vez: são 3 minutos. "partida" leva metade deles, e "coop", o resto.
if ($Parte -in 'coop', 'partida') {
    $prefixo = 'ModBridge.Coop.Tests'
    $opcao = if ($Parte -eq 'partida') { '-method' } else { '-method-' }
    $filtros = 'A', 'B', 'C', 'H' | ForEach-Object { $opcao, "*.PlayTests.$_*" }
} else {
$metodos = @{
    exemplos   = @('*.ProjectHostTests.Example_*')
    jogos      = @('*.ProjectHostTests.GameExample_*')
    linguagens = @('*.ProjectHostTests.LuaExample_*', '*.ProjectHostTests.TypeScriptExample_*')
}
$classes = @{
    ia = @('*.ExamplesAiTests', '*.BrainTests', '*.PartnerSkyrimProfileTests')
    vr = @('*.VrTests', '*.EntityParametersTests')
}
$filtros = if ($Parte -eq 'resto') {
    $metodos.Values | ForEach-Object { $_ } | ForEach-Object { '-method-', $_ }
    $classes.Values | ForEach-Object { $_ } | ForEach-Object { '-class-', $_ }
} elseif ($metodos[$Parte]) { $metodos[$Parte] | ForEach-Object { '-method', $_ } }
else { $classes[$Parte] | ForEach-Object { '-class', $_ } }
}

$exe = "$raiz/host/tests/$prefixo/bin/Release/net10.0/$prefixo.exe"
if ($Listar) { return & $exe @filtros -list methods }
# Um nome trocado deixaria o filtro vazio, e "nenhum teste" não pode passar por "tudo certo".
if (@(& $exe @filtros -list methods | Where-Object { $_ -match "^$prefixo" }).Count -eq 0) { throw "a parte '$Parte' não tem nenhum teste" }
& $exe @filtros -noColor
exit $LASTEXITCODE
