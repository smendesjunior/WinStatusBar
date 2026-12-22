@echo off
rem Gera o instalador, entrega em Instalador (este PC) e publica no GitHub (codigo + Release). Saida em docs\instalador\ultimo-build.log
setlocal
set "log=%~dp0..\docs\instalador\ultimo-build.log"
rem Se o testhost anterior manteve o log aberto, preserve-o. Nunca repita a publicacao.
(type nul >> "%log%") 2>nul || set "log=%~dp0..\docs\instalador\build-%RANDOM%-%RANDOM%.log"
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build-release.ps1" > "%log%" 2>&1
exit /b %errorlevel%
