@echo off
rem Abre Pliego (version de desarrollo). Ejecuta antes build.cmd.
cd /d "%~dp0"
start "" "src\Pliego\bin\Debug\net10.0-windows\Pliego.exe" %*
