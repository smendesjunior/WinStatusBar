@echo off
rem Gera o instalador, entrega em Instalador (este PC) e publica no GitHub (codigo + Release). Saida em docs\instalador\ultimo-build.log
setlocal
set "logdir=%~dp0..\docs\instalador"
if not exist "%logdir%\" mkdir "%logdir%" 2>nul
if not exist "%logdir%\" (
    echo Nao foi possivel criar o diretorio de log "%logdir%". 1>&2
    exit /b 1
)
set "log=%logdir%\ultimo-build.log"
rem Se o testhost anterior manteve o log aberto, preserve-o. Nunca repita a publicacao.
(type nul >> "%log%") 2>nul || set "log=%logdir%\build-%RANDOM%-%RANDOM%.log"
(type nul >> "%log%") 2>nul || (echo Nao foi possivel gravar o log em "%logdir%". 1>&2 & exit /b 1)
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%~dp0build-release.ps1" > "%log%" 2>&1
exit /b %errorlevel%
