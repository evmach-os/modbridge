<#
.SYNOPSIS
    Cria o PACOTE.txt de uma pasta: a versão e a soma SHA-256 de cada arquivo que veio no pacote do ModBridge.
.DESCRIPTION
    A atualização (host/src/ModBridge.Runtime/Updates) só troca o que está nesta lista; o resto da pasta é da pessoa. Sem ela, uma versão não entra
    pela atualização. Os nomes são de arquivos soltos na pasta, sem subpasta.
.EXAMPLE
    ./tools/pacote.ps1 saida/ModBridge-0.9.0-windows-x64 0.9.0
#>
param([Parameter(Mandatory)][string]$Pasta, [Parameter(Mandatory)][string]$Versao, [string[]]$Arquivos = @())
$ErrorActionPreference = 'Stop'
$Pasta = (Resolve-Path -LiteralPath $Pasta).Path
if (-not $Arquivos) { $Arquivos = Get-ChildItem -LiteralPath $Pasta -File | Where-Object Name -ne 'PACOTE.txt' | ForEach-Object Name }
$linhas = @("# ModBridge $Versao") + ($Arquivos | Sort-Object | ForEach-Object {
        (Get-FileHash -LiteralPath (Join-Path $Pasta $_) -Algorithm SHA256).Hash.ToLowerInvariant() + '  ' + $_
    })
[IO.File]::WriteAllText((Join-Path $Pasta 'PACOTE.txt'), ($linhas -join "`n") + "`n")
