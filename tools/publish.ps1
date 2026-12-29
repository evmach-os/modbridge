<#
.SYNOPSIS
    Gera dist/ModBridge.exe: um único executável com o Studio, o bridge e o mod do Minecraft.

.DESCRIPTION
    Etapas (cada uma com o tempo gasto):
      1. bridge em release: cargo build --release -p modbridge-bridge-app -p mb-script (modbridge-bridge.exe + modbridge.exe + mb_script.dll)
      2. mod do Minecraft: games/minecraft/gradlew.bat build (JDK 25 detectado sozinho)
      3. pasta de montagem: host/obj/publish/bundle/{bridge/*.exe, mods/minecraft/<jar>, mods/skyrim/**}
         Cyberpunk: hid.dll (mb_proxy.dll) e modbridge_cyberpunk.dll → mods/cyberpunk/bin/x64/. Vêm de bridge/target/release
         (compiladas na etapa 1) ou, se faltarem lá, de games/cyberpunk/dist. Sem as duas, o pacote sai sem elas, com um aviso.
         Dark Souls III: igual, com dinput8.dll e modbridge_darksouls3.dll → mods/darksouls3/Game/.
         Resident Evil 4 (remake): dinput8.dll e modbridge_re4.dll → mods/re4/.
         Resident Evil 4 de 2005: dinput8.dll e modbridge_re4_2005.dll (32 bits) e modbridge-imagem.exe → mods/re4-2005/Bin32/.
         Skyrim: fora por padrão, porque a licença do SKSE não autoriza expressamente redistribuir. Com -ComSkyrim (só
         para uso próprio; nunca falha): games/skyrim/dist/** (DLL, toml, pex, esp, avatares; gerado pelo build do
         plugin) → mods/skyrim/, e o SKSE compilado do código-fonte oficial (games/skyrim/plugin/.deps/skse-dist,
         gerado por games/skyrim/scripts/fetch-deps.ps1) → mods/skyrim/skse/. O que faltar só gera um aviso.
      4. dotnet publish do ModBridge.Studio (single-file, self-contained, win-x64) com
         -p:ModBridgeBundleDir=<montagem>; host/examples e host/nativos entram pelo .csproj (conteúdo
         <saída>/examples e <saída>/nativos, dentro do .exe com IncludeAllContentForSelfExtract)
      5. copia para <Output>/ModBridge.exe e grava <Output>/ModBridge.exe.sha256
      6. pacote completo: <Output>/ModBridge-<versão>-completo.zip com o ModBridge e o motor-llm na mesma pasta. O motor
         vem de -MotorDir (padrão: ../motor-llm/portable; gere antes com .\rodar.ps1 -Acao portable). Só o .exe e os
         avisos de licença são copiados, nunca a pasta de dados. Sem o motor, só avisa.

    Build rápido: sem compressão do single-file por padrão (-Compress liga), sem ReadyToRun e sem
    trimming; -SkipBridge e -SkipMod reaproveitam os artefatos já compilados. Funciona a partir de
    qualquer pasta (caminhos relativos à raiz do repositório).

.EXAMPLE
    ./tools/publish.ps1
.EXAMPLE
    ./tools/publish.ps1 -Compress
.EXAMPLE
    ./tools/publish.ps1 -SkipBridge -SkipMod -Output D:\saida
#>
[CmdletBinding()]
param(
    # Liga a compressão do single-file (.exe menor, build e primeira execução mais lentos).
    [switch]$Compress,
    # Não recompila o bridge; usa bridge/target/release/*.exe já existentes.
    [switch]$SkipBridge,
    # Não roda o Gradle; usa o jar já existente em games/minecraft/build/libs.
    [switch]$SkipMod,
    # Inclui o plugin do Skyrim, os avatares e o SKSE. SÓ PARA USO PRÓPRIO: não publique esse pacote.
    [switch]$ComSkyrim,
    # Configuração do dotnet publish.
    [string]$Configuration = 'Release',
    # Pasta de saída (relativa à raiz do repositório, se não for absoluta).
    [string]$Output = 'dist',
    # Pasta com o MotorLLM.exe do pacote completo (vazio: ../motor-llm/portable).
    [string]$MotorDir = ''
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 3.0

# ---------------------------------------------------------------------------
# Caminhos
# ---------------------------------------------------------------------------
$RepoRoot = Split-Path -Parent $PSScriptRoot
$BridgeDir = Join-Path $RepoRoot 'bridge'
# aqui, e não no param: no PowerShell 5.1 o $PSScriptRoot vem vazio lá
if (-not $MotorDir) { $MotorDir = Join-Path (Split-Path -Parent $RepoRoot) 'motor-llm\portable' }
$BridgeRelease = Join-Path $BridgeDir 'target\release'
$BridgeExes = @('modbridge-bridge.exe', 'modbridge.exe', 'mb_script.dll') # a DLL roda os projetos em Lua e TypeScript
$McDir = Join-Path $RepoRoot 'games\minecraft'
$StudioProject = Join-Path $RepoRoot 'host\src\ModBridge.Studio\ModBridge.Studio.csproj'
$WorkDir = Join-Path $RepoRoot 'host\obj\publish'
$BundleDir = Join-Path $WorkDir 'bundle'
$PublishDir = Join-Path $WorkDir 'out'
if (-not [System.IO.Path]::IsPathRooted($Output)) {
    $Output = Join-Path $RepoRoot $Output
}
$Output = [System.IO.Path]::GetFullPath($Output)
$FinalExe = Join-Path $Output 'ModBridge.exe'
$PortableCmd = Join-Path $PSScriptRoot 'ModBridge-portatil.cmd'
$GamepadSetupRs = Join-Path $BridgeDir 'crates\mb-media\src\gamepad_setup.rs'
$CacheDir = Join-Path $PSScriptRoot '.cache'
$SkyrimDist = Join-Path $RepoRoot 'games\skyrim\dist'
$CyberpunkDist = Join-Path $RepoRoot 'games\cyberpunk\dist\bin\x64'
$DarkSouls3Dist = Join-Path $RepoRoot 'games\darksouls3\dist\Game'
$Re42005Dist = Join-Path $RepoRoot 'games\re4-2005\dist\Bin32'
$Re4Dist = Join-Path $RepoRoot 'games\re4\dist'
$Re4Files = 'dinput8.dll', 'modbridge_re4.dll'
$Re42005Files = 'dinput8.dll', 'modbridge_re4_2005.dll', 'modbridge-imagem.exe'
$SkyrimSkseDist = Join-Path $RepoRoot 'games\skyrim\plugin\.deps\skse-dist'

$script:Timings = New-Object System.Collections.Generic.List[object]
$script:ModJar = $null
$script:CyberpunkFailed = $false
$script:DarkSouls3Failed = $false
$script:Re42005Failed = $false
$script:Re4Failed = $false
$TotalWatch = [System.Diagnostics.Stopwatch]::StartNew()

# ---------------------------------------------------------------------------
# Utilidades
# ---------------------------------------------------------------------------
function Invoke-Step {
    param([string]$Name, [scriptblock]$Body)
    Write-Host ''
    Write-Host "==> $Name" -ForegroundColor Cyan
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    & $Body
    $sw.Stop()
    $script:Timings.Add([pscustomobject]@{ Etapa = $Name; Segundos = [math]::Round($sw.Elapsed.TotalSeconds, 1) })
    Write-Host ('    concluída em {0:0.0} s' -f $sw.Elapsed.TotalSeconds) -ForegroundColor DarkGray
}

function Assert-Command {
    param([string]$Name, [string]$Hint)
    if (-not (Get-Command $Name -ErrorAction SilentlyContinue)) {
        throw "Comando '$Name' não encontrado no PATH. $Hint"
    }
}

function Invoke-Native {
    # Roda um executável e confere o código de saída. Sem 'Stop' durante a execução: cargo, Gradle e dotnet
    # escrevem progresso no stderr, e o PowerShell 5.1 com saída redirecionada trataria isso como erro.
    param([string]$What, [scriptblock]$Command)
    $previous = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        & $Command
    }
    finally {
        $ErrorActionPreference = $previous
    }
    if ($LASTEXITCODE -ne 0) {
        throw "$What falhou (código de saída $LASTEXITCODE)."
    }
}

function Get-JavaMajorVersion {
    param([string]$JavaHome)
    $release = Join-Path $JavaHome 'release'
    if (Test-Path -LiteralPath $release) {
        $match = Select-String -LiteralPath $release -Pattern '^JAVA_VERSION="?(\d+)' | Select-Object -First 1
        if ($match) {
            return [int]$match.Matches[0].Groups[1].Value
        }
    }

    $java = Join-Path $JavaHome 'bin\java.exe'
    if (-not (Test-Path -LiteralPath $java)) {
        return 0
    }

    # "java -version" escreve no stderr: sem 'Stop' aqui para o PowerShell 5.1 não tratar como erro.
    $previous = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        $text = (& $java -version 2>&1 | Out-String)
    }
    finally {
        $ErrorActionPreference = $previous
    }

    if ($text -match 'version "(\d+)(\.(\d+))?') {
        $major = [int]$Matches[1]
        if ($major -eq 1 -and $Matches[3]) {
            $major = [int]$Matches[3] # 1.8 → 8
        }
        return $major
    }
    return 0
}

function Find-JavaHome {
    $candidates = New-Object System.Collections.Generic.List[string]
    if ($env:JAVA_HOME) {
        $candidates.Add($env:JAVA_HOME)
    }

    $microsoft = Join-Path $env:ProgramFiles 'Microsoft'
    if (Test-Path -LiteralPath $microsoft) {
        Get-ChildItem -LiteralPath $microsoft -Directory -Filter 'jdk-25*' -ErrorAction SilentlyContinue |
            Sort-Object Name -Descending |
            ForEach-Object { $candidates.Add($_.FullName) }
    }
    $candidates.Add('C:\Program Files\Microsoft\jdk-25.0.5.103-hotspot')

    # Equivalente a "where java": todos os java.exe do PATH.
    foreach ($cmd in @(Get-Command java -All -CommandType Application -ErrorAction SilentlyContinue)) {
        $bin = Split-Path -Parent $cmd.Source
        $candidates.Add((Split-Path -Parent $bin))
    }

    $seen = @{}
    foreach ($jh in $candidates) {
        if (-not $jh -or $seen.ContainsKey($jh)) {
            continue
        }
        $seen[$jh] = $true
        if (-not (Test-Path -LiteralPath (Join-Path $jh 'bin\java.exe'))) {
            continue
        }

        $major = Get-JavaMajorVersion $jh
        if ($major -ge 25) {
            return $jh
        }
        Write-Host "    ignorando $jh (Java $major; o mod precisa do JDK 25+)" -ForegroundColor DarkYellow
    }
    return $null
}

function Find-ModJar {
    $libs = Join-Path $McDir 'build\libs'
    if (-not (Test-Path -LiteralPath $libs)) {
        throw "Pasta $libs não existe: compile o mod (sem -SkipMod) ou rode games/minecraft/gradlew.bat build."
    }

    $expected = Join-Path $libs "modbridge-$Version.jar"
    if (Test-Path -LiteralPath $expected) {
        return (Get-Item -LiteralPath $expected)
    }

    # O jar principal (sem -sources/-dev/-javadoc), o mais recente.
    $jar = Get-ChildItem -LiteralPath $libs -Filter 'modbridge-*.jar' |
        Where-Object { $_.Name -notmatch '-(sources|dev|javadoc)\.jar$' } |
        Sort-Object LastWriteTime -Descending |
        Select-Object -First 1
    if (-not $jar) {
        throw "Nenhum modbridge-*.jar em $libs (sem contar -sources/-dev/-javadoc)."
    }
    return $jar
}

function Get-VigemInstaller {
    # URL, nome e SHA-256 do instalador oficial do ViGEmBus: fonte única no bridge (gamepad_setup.rs).
    $src = Get-Content -LiteralPath $GamepadSetupRs -Raw
    $url = [regex]::Match($src, 'INSTALLER_URL: &str =\s*"([^"]+)"').Groups[1].Value
    $file = [regex]::Match($src, 'INSTALLER_FILE: &str = "([^"]+)"').Groups[1].Value
    $sha = [regex]::Match($src, 'INSTALLER_SHA256: &str =\s*"([0-9a-f]{64})"').Groups[1].Value
    if (-not $url -or -not $file -or -not $sha) {
        throw "Não achei URL, arquivo ou SHA-256 do instalador do ViGEmBus em $GamepadSetupRs."
    }

    New-Item -ItemType Directory -Force -Path $CacheDir | Out-Null
    $path = Join-Path $CacheDir $file
    $ok = (Test-Path -LiteralPath $path) -and ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() -eq $sha)
    if (-not $ok) {
        Write-Host "    baixando o instalador do ViGEmBus: $url"
        $part = "$path.part"
        Invoke-WebRequest -Uri $url -OutFile $part -UseBasicParsing
        $got = (Get-FileHash -LiteralPath $part -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($got -ne $sha) {
            Remove-Item -LiteralPath $part -Force
            throw "SHA-256 do instalador do ViGEmBus não confere (esperado $sha, obtido $got)."
        }
        Move-Item -LiteralPath $part -Destination $path -Force
    }
    return $path
}

function Format-Size {
    param([long]$Bytes)
    return ('{0:0.0} MB' -f ($Bytes / 1MB))
}

. (Join-Path $PSScriptRoot 'versao.ps1')
$Version = if ($env:MODBRIDGE_VERSAO) { $env:MODBRIDGE_VERSAO } else { '0.0.0-dev' }

Write-Host "ModBridge $Version — publicação ($Configuration, compressão: $(if ($Compress) { 'ligada' } else { 'desligada' }))" -ForegroundColor White
Write-Host "    repositório: $RepoRoot"
Write-Host "    saída:       $Output"

# ---------------------------------------------------------------------------
# 1. Bridge
# ---------------------------------------------------------------------------
Invoke-Step 'Bridge (cargo build --release)' {
    if ($SkipBridge) {
        Write-Host '    -SkipBridge: reaproveitando bridge/target/release.'
    }
    else {
        Assert-Command 'cargo' 'Instale o Rust (https://rustup.rs) ou use -SkipBridge com o bridge já compilado.'
        Push-Location -LiteralPath $BridgeDir
        try {
            Invoke-Native 'cargo build --release -p modbridge-bridge-app -p mb-script' { & cargo build --release -p modbridge-bridge-app -p mb-script }
            # À parte: sem as DLLs de um jogo, o resto do pacote sai igual. A proxy é a mesma, compilada com outro nome: a do Dark Souls III
            # vem antes, para a do Cyberpunk ficar em mb_proxy.dll.
            try {
                $env:MODBRIDGE_PROXY_DLL = 'dinput8.dll'
                $env:MODBRIDGE_PROXY_PAYLOAD = 'modbridge_darksouls3.dll'
                Invoke-Native 'cargo build --release -p mb-proxy -p mb-darksouls3-dll' { & cargo build --release -p mb-proxy -p mb-darksouls3-dll }
                Copy-Item -LiteralPath (Join-Path $BridgeRelease 'mb_proxy.dll') -Destination (Join-Path $BridgeRelease 'dinput8.dll') -Force
            }
            catch {
                Write-Warning "DLLs do Dark Souls III: $_"
                $script:DarkSouls3Failed = $true
            }
            finally {
                Remove-Item Env:MODBRIDGE_PROXY_DLL, Env:MODBRIDGE_PROXY_PAYLOAD -ErrorAction SilentlyContinue
            }
            # Resident Evil 4 (remake): a proxy dele também se chama dinput8.dll; vai para games\re4\dist, longe das outras.
            try {
                $env:MODBRIDGE_PROXY_DLL = 'dinput8.dll'
                $env:MODBRIDGE_PROXY_PAYLOAD = 'modbridge_re4.dll'
                Invoke-Native 'cargo build --release -p mb-proxy -p mb-re4-dll' { & cargo build --release -p mb-proxy -p mb-re4-dll }
                New-Item -ItemType Directory -Force -Path $Re4Dist | Out-Null
                Copy-Item -LiteralPath (Join-Path $BridgeRelease 'mb_proxy.dll') -Destination (Join-Path $Re4Dist 'dinput8.dll') -Force
                Copy-Item -LiteralPath (Join-Path $BridgeRelease 'modbridge_re4.dll') -Destination $Re4Dist -Force
            }
            catch {
                Write-Warning "DLLs do Resident Evil 4 (remake): $_"
                $script:Re4Failed = $true
            }
            finally {
                Remove-Item Env:MODBRIDGE_PROXY_DLL, Env:MODBRIDGE_PROXY_PAYLOAD -ErrorAction SilentlyContinue
            }
            # Resident Evil 4 de 2005: o jogo é de 32 bits, e o programa da imagem, de 64. Ficam juntos em games\re4-2005\dist.
            try {
                $target32 = 'i686-pc-windows-msvc'
                if (Get-Command rustup -ErrorAction SilentlyContinue) { Invoke-Native "rustup target add $target32" { & rustup target add $target32 } }
                Invoke-Native 'cargo build --release -p mb-image-host' { & cargo build --release -p mb-image-host }
                $env:MODBRIDGE_PROXY_DLL = 'dinput8.dll'
                $env:MODBRIDGE_PROXY_PAYLOAD = 'modbridge_re4_2005.dll'
                Invoke-Native "cargo build --release --target $target32 -p mb-proxy -p mb-re4-2005-dll" { & cargo build --release --target $target32 -p mb-proxy -p mb-re4-2005-dll }
                $release32 = Join-Path $BridgeDir "target\$target32\release"
                New-Item -ItemType Directory -Force -Path $Re42005Dist | Out-Null
                Copy-Item -LiteralPath (Join-Path $release32 'mb_proxy.dll') -Destination (Join-Path $Re42005Dist 'dinput8.dll') -Force
                Copy-Item -LiteralPath (Join-Path $release32 'modbridge_re4_2005.dll'), (Join-Path $BridgeRelease 'modbridge-imagem.exe') -Destination $Re42005Dist -Force
            }
            catch {
                Write-Warning "DLLs do Resident Evil 4 de 2005: $_"
                $script:Re42005Failed = $true
            }
            finally {
                Remove-Item Env:MODBRIDGE_PROXY_DLL, Env:MODBRIDGE_PROXY_PAYLOAD -ErrorAction SilentlyContinue
            }
            try { Invoke-Native 'cargo build --release -p mb-proxy -p mb-cyberpunk-dll -p mb-cyberpunk-archive' { & cargo build --release -p mb-proxy -p mb-cyberpunk-dll -p mb-cyberpunk-archive } }
            catch {
                Write-Warning "DLLs do Cyberpunk: $_"
                $script:CyberpunkFailed = $true
            }
        }
        finally {
            Pop-Location
        }
    }

    foreach ($exe in $BridgeExes) {
        $path = Join-Path $BridgeRelease $exe
        if (-not (Test-Path -LiteralPath $path)) {
            throw "$path não encontrado. Rode sem -SkipBridge (ou: cd bridge; cargo build --release -p modbridge-bridge-app -p mb-script)."
        }
        Write-Host ("    {0} ({1})" -f $path, (Format-Size (Get-Item -LiteralPath $path).Length))
    }
}

# ---------------------------------------------------------------------------
# 2. Mod do Minecraft
# ---------------------------------------------------------------------------
Invoke-Step 'Mod do Minecraft (gradlew build)' {
    if ($SkipMod) {
        Write-Host '    -SkipMod: reaproveitando games/minecraft/build/libs.'
    }
    else {
        $javaHome = Find-JavaHome
        if (-not $javaHome) {
            throw ('JDK 25 não encontrado. Instale o Microsoft OpenJDK 25 (https://learn.microsoft.com/java/openjdk/download) ' +
                'ou defina JAVA_HOME; ou use -SkipMod com o jar já compilado.')
        }
        Write-Host "    JAVA_HOME = $javaHome"

        $gradlew = Join-Path $McDir 'gradlew.bat'
        if (-not (Test-Path -LiteralPath $gradlew)) {
            throw "$gradlew não encontrado."
        }

        $previousJavaHome = $env:JAVA_HOME
        $env:JAVA_HOME = $javaHome
        Push-Location -LiteralPath $McDir
        try {
            Invoke-Native 'gradlew build' { & $gradlew build --console=plain }
        }
        finally {
            Pop-Location
            $env:JAVA_HOME = $previousJavaHome
        }
    }

    $script:ModJar = Find-ModJar
    Write-Host ("    {0} ({1})" -f $script:ModJar.FullName, (Format-Size $script:ModJar.Length))
}

# ---------------------------------------------------------------------------
# 3. Montagem
# ---------------------------------------------------------------------------
Invoke-Step 'Montagem (bridge + mods)' {
    if (Test-Path -LiteralPath $BundleDir) {
        Remove-Item -LiteralPath $BundleDir -Recurse -Force
    }
    $bundleBridge = Join-Path $BundleDir 'bridge'
    $bundleMods = Join-Path $BundleDir 'mods\minecraft'
    New-Item -ItemType Directory -Force -Path $bundleBridge | Out-Null
    New-Item -ItemType Directory -Force -Path $bundleMods | Out-Null

    foreach ($exe in $BridgeExes) {
        Copy-Item -LiteralPath (Join-Path $BridgeRelease $exe) -Destination (Join-Path $bundleBridge $exe) -Force
    }
    Copy-Item -LiteralPath $script:ModJar.FullName -Destination (Join-Path $bundleMods $script:ModJar.Name) -Force

    # Instalador oficial do driver do controle virtual (ViGEmBus, licença BSD-3): vai no pacote para instalar sem
    # internet. O bridge procura em drivers/ (ao lado de bridge/) e confere SHA-256 e assinatura antes de usar.
    $bundleDrivers = Join-Path $BundleDir 'drivers'
    New-Item -ItemType Directory -Force -Path $bundleDrivers | Out-Null
    $vigem = Get-VigemInstaller
    Copy-Item -LiteralPath $vigem -Destination (Join-Path $bundleDrivers (Split-Path -Leaf $vigem)) -Force

    # Avisos de licença do que vai compilado no bridge (detector de fala Silero VAD).
    $sileroLicense = Join-Path $RepoRoot 'bridge\crates\mb-media\assets\silero-vad\LICENSE'
    if (Test-Path -LiteralPath $sileroLicense) {
        Copy-Item -LiteralPath $sileroLicense -Destination (Join-Path $BundleDir 'bridge\LICENCA-silero-vad.txt') -Force
    }

    # Cyberpunk: as duas DLLs do mesmo lugar, ou nenhuma. As que não compilaram agora são de antes: não valem.
    $cyberpunkSources = @(
        @{ 'hid.dll' = (Join-Path $BridgeRelease 'mb_proxy.dll'); 'modbridge_cyberpunk.dll' = (Join-Path $BridgeRelease 'modbridge_cyberpunk.dll') },
        @{ 'hid.dll' = (Join-Path $CyberpunkDist 'hid.dll'); 'modbridge_cyberpunk.dll' = (Join-Path $CyberpunkDist 'modbridge_cyberpunk.dll') }
    )
    $cyberpunk = $cyberpunkSources | Where-Object { -not $script:CyberpunkFailed -and -not ($_.Values | Where-Object { -not (Test-Path -LiteralPath $_) }) } |
        Select-Object -First 1
    if ($cyberpunk) {
        $bundleCyberpunk = Join-Path $BundleDir 'mods\cyberpunk\bin\x64'
        New-Item -ItemType Directory -Force -Path $bundleCyberpunk | Out-Null
        foreach ($name in $cyberpunk.Keys) { Copy-Item -LiteralPath $cyberpunk[$name] -Destination (Join-Path $bundleCyberpunk $name) -Force }

        # Íris e Kael: a ferramenta e os modelos. O pacote do jogo é montado no computador de quem joga.
        $people = Join-Path $RepoRoot 'games\cyberpunk\dist\pessoas'
        $archiveTool = Join-Path $BridgeRelease 'mb-archive.exe'
        if ((Test-Path -LiteralPath $archiveTool) -and (Test-Path -Path (Join-Path $people '*.glb'))) {
            $bundlePeople = Join-Path $BundleDir 'mods\cyberpunk\pessoas'
            New-Item -ItemType Directory -Force -Path $bundlePeople | Out-Null
            Copy-Item -Path (Join-Path $people '*.glb'), $archiveTool -Destination $bundlePeople -Force
        }
        else {
            Write-Warning 'O pacote sai sem Íris e Kael (modelos em games\cyberpunk\dist\pessoas; ver tools\mb-avatar\cyberpunk).'
        }
    }
    else {
        Write-Warning 'O pacote sai sem as DLLs do Cyberpunk (cargo build --release -p mb-proxy -p mb-cyberpunk-dll).'
    }

    # Dark Souls III: a mesma regra.
    $soulsFrom = @($BridgeRelease, $DarkSouls3Dist) | Where-Object {
        $from = $_
        -not $script:DarkSouls3Failed -and -not (@('dinput8.dll', 'modbridge_darksouls3.dll') | Where-Object { -not (Test-Path -LiteralPath (Join-Path $from $_)) })
    } | Select-Object -First 1
    if ($soulsFrom) {
        $bundleSouls = Join-Path $BundleDir 'mods\darksouls3\Game'
        New-Item -ItemType Directory -Force -Path $bundleSouls | Out-Null
        foreach ($name in 'dinput8.dll', 'modbridge_darksouls3.dll') { Copy-Item -LiteralPath (Join-Path $soulsFrom $name) -Destination $bundleSouls -Force }
    }
    else {
        Write-Warning 'O pacote sai sem as DLLs do Dark Souls III.'
    }

    # Resident Evil 4 (remake): as duas ou nenhuma.
    if (-not $script:Re4Failed -and -not ($Re4Files | Where-Object { -not (Test-Path -LiteralPath (Join-Path $Re4Dist $_)) })) {
        $bundleRemake = Join-Path $BundleDir 'mods\re4'
        New-Item -ItemType Directory -Force -Path $bundleRemake | Out-Null
        foreach ($name in $Re4Files) { Copy-Item -LiteralPath (Join-Path $Re4Dist $name) -Destination $bundleRemake -Force }
    }
    else {
        Write-Warning 'O pacote sai sem as DLLs do Resident Evil 4 (remake).'
    }

    # Resident Evil 4 de 2005: os três ou nenhum.
    if (-not $script:Re42005Failed -and -not ($Re42005Files | Where-Object { -not (Test-Path -LiteralPath (Join-Path $Re42005Dist $_)) })) {
        $bundleRe4 = Join-Path $BundleDir 'mods\re4-2005\Bin32'
        New-Item -ItemType Directory -Force -Path $bundleRe4 | Out-Null
        foreach ($name in $Re42005Files) { Copy-Item -LiteralPath (Join-Path $Re42005Dist $name) -Destination $bundleRe4 -Force }
    }
    else {
        Write-Warning 'O pacote sai sem as DLLs do Resident Evil 4 de 2005.'
    }

    # Skyrim: só com -ComSkyrim. Entra o que já existir; nada aqui faz a publicação falhar.
    if (-not $ComSkyrim) {
        Write-Host '    Skyrim: fora do pacote (-ComSkyrim inclui, só para uso próprio)'
    }
    else {
    $bundleSkyrim = Join-Path $BundleDir 'mods\skyrim'
    $skyrimFiles = @(Get-ChildItem -LiteralPath $SkyrimDist -Recurse -File -ErrorAction SilentlyContinue)
    if ($skyrimFiles.Count -gt 0) {
        New-Item -ItemType Directory -Force -Path $bundleSkyrim | Out-Null
        # Tudo menos dist/avatar (saída crua do mb-avatar: prévias .png e trechos .esp.toml/.json não vão ao jogo).
        Get-ChildItem -LiteralPath $SkyrimDist -Force | Where-Object { $_.Name -ne 'avatar' } |
            Copy-Item -Destination $bundleSkyrim -Recurse -Force
        # Avatares de exemplo (Lucy, Kael, Seed-san, twist...): meshes/textures → Data\Meshes, Data\Textures, com créditos.
        # <nome>.physics.json: cadeias e cápsulas do tecido (saia, abas); <nome>.mouth.json: ossos da boca. O plugin lê os
        # dois ao lado do .nif.
        $avatarDist = Join-Path $SkyrimDist 'avatar'
        foreach ($kind in @(@('meshes', 'Meshes', '*.nif'), @('meshes', 'Meshes', '*.physics.json'), @('meshes', 'Meshes', '*.mouth.json'), @('textures', 'Textures', '*.dds'))) {
            $src = Join-Path $avatarDist $kind[0]
            if (-not (Test-Path -LiteralPath $src)) { continue }
            foreach ($f in Get-ChildItem -LiteralPath $src -Recurse -File -Filter $kind[2]) {
                $dest = Join-Path (Join-Path $bundleSkyrim ('Data\' + $kind[1])) $f.FullName.Substring($src.Length).TrimStart('\')
                New-Item -ItemType Directory -Force -Path (Split-Path -Parent $dest) | Out-Null
                Copy-Item -LiteralPath $f.FullName -Destination $dest -Force
            }
        }
        $avatarCredits = Join-Path $RepoRoot 'tools\mb-avatar\models\LICENSES.md'
        if (Test-Path -LiteralPath $avatarCredits) {
            Copy-Item -LiteralPath $avatarCredits -Destination (Join-Path $bundleSkyrim 'CREDITOS-AVATARES.md') -Force
        }
        Write-Host ("    Skyrim: {0} arquivo(s) de games/skyrim/dist (avatares de exemplo em Data\Meshes|Textures)" -f $skyrimFiles.Count)
    }
    else {
        Write-Warning 'games/skyrim/dist não existe ou está vazia: o pacote sai sem os arquivos do ModBridge para o Skyrim.'
    }

    if (Test-Path -LiteralPath (Join-Path $SkyrimSkseDist 'skse64_loader.exe')) {
        # Build do SKSE64 do código-fonte oficial. Sem permissão expressa para redistribuir; o instalador do
        # Studio só copia para o jogo com o aceite do usuário.
        $bundleSkse = Join-Path $bundleSkyrim 'skse'
        New-Item -ItemType Directory -Force -Path $bundleSkse | Out-Null
        Copy-Item -Path (Join-Path $SkyrimSkseDist '*') -Destination $bundleSkse -Recurse -Force
        if (-not (Test-Path -LiteralPath (Join-Path $SkyrimSkseDist 'Data\Scripts'))) {
            Write-Warning 'O SKSE do pacote vai sem os scripts Papyrus (rode fetch-deps.ps1 com o Creation Kit instalado).'
        }
    }
    else {
        Write-Warning 'SKSE compilado não encontrado (games/skyrim/scripts/fetch-deps.ps1): o pacote sai sem o build do SKSE.'
    }
    }

    Get-ChildItem -LiteralPath $BundleDir -Recurse -File | ForEach-Object {
        Write-Host ("    {0}" -f $_.FullName.Substring($BundleDir.Length + 1))
    }
}

# ---------------------------------------------------------------------------
# 4. dotnet publish
# ---------------------------------------------------------------------------
Invoke-Step 'Studio (dotnet publish single-file)' {
    Assert-Command 'dotnet' 'Instale o SDK do .NET 10 (https://dotnet.microsoft.com/download).'
    if (-not (Test-Path -LiteralPath $StudioProject)) {
        throw "$StudioProject não encontrado."
    }
    if (Test-Path -LiteralPath $PublishDir) {
        Remove-Item -LiteralPath $PublishDir -Recurse -Force
    }

    # Nativos (host/nativos/<id>, com modbridge.project.json): vão dentro do .exe pelo .csproj, como os exemplos.
    $nativesDir = Join-Path $RepoRoot 'host\nativos'
    $natives = @(Get-ChildItem -LiteralPath $nativesDir -Directory -ErrorAction SilentlyContinue |
        Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'modbridge.project.json') })
    if ($natives.Count -eq 0) {
        Write-Warning "Nenhum nativo em ${nativesDir}: o pacote sai sem a galeria 'Nativos'."
    } else {
        Write-Host ("    nativos: {0}" -f (($natives | ForEach-Object Name) -join ', '))
    }

    $compressValue = if ($Compress) { 'true' } else { 'false' }
    $publishArgs = @(
        'publish', $StudioProject,
        '-c', $Configuration,
        '-r', 'win-x64',
        '--self-contained', 'true',
        '-p:PublishSingleFile=true',
        '-p:IncludeAllContentForSelfExtract=true',
        "-p:EnableCompressionInSingleFile=$compressValue",
        '-p:PublishReadyToRun=false',
        '-p:PublishTrimmed=false',
        '-p:DebugType=embedded',
        "-p:ModBridgeBundleDir=$BundleDir",
        '-o', $PublishDir,
        '--nologo'
    )
    Write-Host "    dotnet $($publishArgs -join ' ')"
    Invoke-Native 'dotnet publish' { & dotnet @publishArgs }
}

# ---------------------------------------------------------------------------
# 5. Saída
# ---------------------------------------------------------------------------
Invoke-Step 'Saída (ModBridge.exe + .sha256 + lançador portátil)' {
    $built = Join-Path $PublishDir 'ModBridge.Studio.exe'
    if (-not (Test-Path -LiteralPath $built)) {
        $candidates = @(Get-ChildItem -LiteralPath $PublishDir -Filter '*.exe' -File)
        if ($candidates.Count -ne 1) {
            throw "Não achei o executável publicado em $PublishDir (esperado ModBridge.Studio.exe)."
        }
        $built = $candidates[0].FullName
    }

    $extras = @(Get-ChildItem -LiteralPath $PublishDir -File | Where-Object { $_.FullName -ne $built })
    if ($extras.Count -gt 0) {
        Write-Warning ("Arquivos fora do single-file (não vão no ModBridge.exe): " + (($extras | ForEach-Object Name) -join ', '))
    }

    New-Item -ItemType Directory -Force -Path $Output | Out-Null
    Copy-Item -LiteralPath $built -Destination $FinalExe -Force

    $hash = (Get-FileHash -LiteralPath $FinalExe -Algorithm SHA256).Hash.ToLowerInvariant()
    # Formato do sha256sum: "<hash>  <arquivo>" (ASCII, sem BOM).
    Set-Content -LiteralPath "$FinalExe.sha256" -Value "$hash  ModBridge.exe" -Encoding Ascii
    Write-Host "    SHA-256: $hash"

    # Lançador do modo portátil: dados e extração do pacote ao lado do .exe (pen drive, outra máquina).
    Copy-Item -LiteralPath $PortableCmd -Destination (Join-Path $Output 'ModBridge-portatil.cmd') -Force
    # A lista do que é do pacote: é por ela que o ModBridge se atualiza sem mexer no que é da pessoa.
    & (Join-Path $PSScriptRoot 'pacote.ps1') $Output $Version -Arquivos 'ModBridge.exe', 'ModBridge-portatil.cmd'
}

# ---------------------------------------------------------------------------
# 6. Pacote completo (ModBridge + motor-llm)
# ---------------------------------------------------------------------------
$MotorExe = Join-Path $MotorDir 'MotorLLM.exe'
if (-not (Test-Path -LiteralPath $MotorExe) -and (Test-Path -LiteralPath (Join-Path $MotorDir 'EvMachMotorLLM.exe'))) {
    $MotorExe = Join-Path $MotorDir 'EvMachMotorLLM.exe' # o nome antigo; no pacote, sai com o atual
}
if (-not (Test-Path -LiteralPath $MotorExe)) {
    Write-Warning "Sem o pacote completo: não achei $MotorExe."
}
else {
    Invoke-Step 'Pacote completo (.zip com o motor-llm)' {
        Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
        $zip = Join-Path $Output "ModBridge-$Version-completo.zip"
        $files = [ordered]@{
            'ModBridge.exe' = $FinalExe
            'MotorLLM.exe' = $MotorExe
            'AVISOS-DE-TERCEIROS-motor-llm.txt' = Join-Path $MotorDir 'AVISOS-DE-TERCEIROS.txt'
            'LICENCA-motor-llm.md' = Join-Path $MotorDir 'LICENCA.md'
            'LICENCAS-DEPENDENCIAS-motor-llm.txt' = Join-Path $MotorDir 'LICENCAS-DEPENDENCIAS.txt'
            'LICENSE' = Join-Path $RepoRoot 'LICENSE'
            'LICENCA.md' = Join-Path $RepoRoot 'LICENCA.md'
            'AVISOS-DE-TERCEIROS.md' = Join-Path $RepoRoot 'AVISOS-DE-TERCEIROS.md'
            'LICENCAS-DEPENDENCIAS.txt' = Join-Path $RepoRoot 'LICENCAS-DEPENDENCIAS.txt'
            'LEIA-ME.txt' = Join-Path $PSScriptRoot 'LEIA-ME-completo.txt'
        }
        $block = Join-Path $MotorDir 'BLOQUEIO-DE-CONTEUDO.txt'
        if (Test-Path -LiteralPath $block) { $files['BLOQUEIO-DE-CONTEUDO-motor-llm.txt'] = $block }
        # O GEM-X, opcional: outro programa, com as licenças dele dentro do próprio .zip. O motor só o instala depois do aceite.
        $gemx = Join-Path $MotorDir 'movimento.zip'
        if (Test-Path -LiteralPath $gemx) { $files['movimento.zip'] = $gemx } else { Write-Warning "Sem o GEM-X no pacote: não achei $gemx." }
        # Na lista vai só o que também existe no pacote comum: o motor-llm tem as próprias versões, e a atualização do ModBridge não o toca.
        $listDir = Join-Path $WorkDir 'lista'
        if (Test-Path -LiteralPath $listDir) { Remove-Item -LiteralPath $listDir -Recurse -Force }
        New-Item -ItemType Directory -Force -Path $listDir | Out-Null
        foreach ($name in 'ModBridge.exe', 'LICENSE', 'LICENCA.md', 'AVISOS-DE-TERCEIROS.md', 'LICENCAS-DEPENDENCIAS.txt') { Copy-Item -LiteralPath $files[$name] -Destination (Join-Path $listDir $name) }
        & (Join-Path $PSScriptRoot 'pacote.ps1') $listDir $Version
        $files['PACOTE.txt'] = Join-Path $listDir 'PACOTE.txt'
        if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
        $archive = [System.IO.Compression.ZipFile]::Open($zip, 'Create')
        try {
            foreach ($name in $files.Keys) {
                [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $files[$name], "ModBridge/$name", 'Optimal')
            }
            # Sem a pasta "dados": cada programa pergunta, na primeira abertura, onde guardar os dados.
        }
        finally { $archive.Dispose() }

        # Confere: o que está no .zip é byte a byte o que foi montado.
        $archive = [System.IO.Compression.ZipFile]::OpenRead($zip)
        try {
            foreach ($name in $files.Keys) {
                $stream = $archive.GetEntry("ModBridge/$name").Open()
                try { $inside = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash } finally { $stream.Dispose() }
                if ($inside -ne (Get-FileHash -LiteralPath $files[$name] -Algorithm SHA256).Hash) { throw "$name saiu diferente no .zip." }
            }
        }
        finally { $archive.Dispose() }
        $hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
        Set-Content -LiteralPath "$zip.sha256" -Value "$hash  $(Split-Path -Leaf $zip)" -Encoding Ascii
        Write-Host "    $zip ($(Format-Size (Get-Item -LiteralPath $zip).Length))"
    }
}

$TotalWatch.Stop()
$size = (Get-Item -LiteralPath $FinalExe).Length
Write-Host ''
$script:Timings | Format-Table -AutoSize | Out-String | Write-Host
Write-Host ("Pronto: {0} ({1}) em {2:0.0} s." -f $FinalExe, (Format-Size $size), $TotalWatch.Elapsed.TotalSeconds) -ForegroundColor Green
