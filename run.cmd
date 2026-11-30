@echo off
rem Abre Pliego (version de desarrollo). Ejecuta antes build.cmd.
cd /d "%~dp0"
start "" "src\Pliego\bin\Debug\net10.0-windows10.0.19041.0\Pliego.exe" %*
