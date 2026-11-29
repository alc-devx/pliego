@echo off
rem Publica cada version de Pliego en GitHub (Releases) con su instalador. Resultado en releases.log
cd /d "%~dp0"
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0subir_versiones_github.ps1" %*
