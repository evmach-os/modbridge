<#
.SYNOPSIS
    Confere que uma pasta do ModBridge não leva nenhum mod de jogo dentro, e que a cópia do catálogo dos conectores presta.
.DESCRIPTION
    Roda na montagem (tools/publish.ps1) e, na versão publicada, sobre o que o .exe extrai de si mesmo: é o que chega à pessoa.
.EXAMPLE
    ./tools/conferir-pacote.ps1 host/obj/publish/bundle
.EXAMPLE
    ./tools/conferir-pacote.ps1 D:\extraido -Versao 0.10.0
#>
param(
    [Parameter(Mandatory)][string]$Pasta,
    # A versão do ModBridge: todo jogo do catálogo precisa ter um mod estável que sirva a ela.
    [string]$Versao = '',
    # Pacote de quem compila em casa, sem o catálogo.
    [switch]$SemCatalogo
)
$ErrorActionPreference = 'Stop'
$Pasta = (Resolve-Path -LiteralPath $Pasta).Path
$dentro = @(Get-ChildItem -LiteralPath $Pasta -Recurse | ForEach-Object { $_.FullName.Substring($Pasta.Length + 1).Replace('\', '/') })
if ($dentro.Count -eq 0) { throw "não há nada em $Pasta" }

# Os nomes que um conector põe no jogo: DLL (modbridge_<jogo>.dll e a proxy), jar, plugin do Skyrim. O motor de scripts é mb_script.dll.
$mods = @($dentro | Where-Object { $_ -match '^(mods|conectores)(/|$)' -or $_ -match '(^|/)(modbridge_[^/]*\.dll|modbridge-[^/]*\.jar|modbridge-imagem\.exe|ModBridge\.es[pml]|dinput8\.dll|hid\.dll|mb_proxy\.dll|manifest\.json)$' })
if ($mods.Count -gt 0) { throw "o ModBridge sai sem mods, e achei: $($mods -join ', ')" }

if ($SemCatalogo) { return }
$arquivo = Join-Path $Pasta 'catalogo.json'
if (-not (Test-Path -LiteralPath $arquivo)) { throw 'falta o catalogo.json: sem internet, nenhum jogo apareceria' }
$catalogo = [IO.File]::ReadAllText($arquivo) | ConvertFrom-Json
if ($catalogo.format -ne 1 -or $catalogo.number -lt 1 -or @($catalogo.games).Count -eq 0) { throw 'o catalogo.json não vale' }
foreach ($jogo in $catalogo.games) {
    $serve = @($jogo.versions | Where-Object {
        $_.version -notmatch '-' -and $_.PSObject.Properties['manifest'] -and (-not $Versao -or [version]$_.needs.modbridge -le [version]($Versao -split '-')[0])
    })
    if ($serve.Count -eq 0) { throw "o catálogo não tem uma versão estável de $($jogo.name) que sirva ao ModBridge $Versao" }
}
Write-Host "    nenhum mod dentro; catálogo $($catalogo.number), com $(@($catalogo.games).Count) jogo(s)"
