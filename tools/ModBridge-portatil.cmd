@echo off
rem ModBridge - modo portatil (pen drive, outra maquina): tudo fica na pasta "dados" ao lado do ModBridge.exe.
rem - configuracoes, prints, clipes, logs e o estado do bridge: dados\ (o ModBridge.exe detecta a pasta sozinho);
rem - o pacote do .NET extraido na 1a execucao (~250 MB): dados\.net, em vez de %%TEMP%%.
rem Basta deixar este arquivo ao lado do ModBridge.exe e abrir por ele.
setlocal
set "BASE=%~dp0"
rem Uma atualizacao cortada no meio (falta de energia) pode deixar a pasta sem o programa: volta o que estava guardado.
if not exist "%BASE%ModBridge.exe" if exist "%BASE%versao-anterior\ModBridge.exe" copy /y "%BASE%versao-anterior\ModBridge.exe" "%BASE%ModBridge.exe" >nul
if not exist "%BASE%ModBridge.exe" (
  echo ModBridge.exe nao encontrado em "%BASE%". Deixe este arquivo ao lado dele.
  pause
  exit /b 1
)
if not exist "%BASE%dados" mkdir "%BASE%dados"
set "DOTNET_BUNDLE_EXTRACT_BASE_DIR=%BASE%dados\.net"
set "MODBRIDGE_HOME=%BASE%dados"
start "" "%BASE%ModBridge.exe" %*
