@echo off
rem Compila Pliego y ejecuta la autoprueba del motor PDF.
rem Resultados: build.log (compilacion) y selftest\report.txt (pruebas).
setlocal
cd /d "%~dp0"

set "DOTNET=%ProgramFiles%\dotnet\dotnet.exe"
if not exist "%DOTNET%" set "DOTNET=dotnet"

echo [%date% %time%] Compilando... > build.log
rem El Explorador puede tener cargada la vista previa: se cierra para poder sustituirla
taskkill /f /im prevhost.exe >nul 2>&1
taskkill /f /fi "MODULES eq Pliego.Preview.dll" /fi "IMAGENAME ne explorer.exe" >nul 2>&1
"%DOTNET%" build "src\Pliego.Preview\Pliego.Preview.csproj" -c Debug -nologo -v:minimal >> build.log 2>&1
if errorlevel 1 (
  echo BUILD_FAILED >> build.log
  exit /b 1
)
"%DOTNET%" build "src\Pliego\Pliego.csproj" -c Debug -nologo -v:minimal >> build.log 2>&1
if errorlevel 1 (
  echo BUILD_FAILED >> build.log
  exit /b 1
)
echo BUILD_OK >> build.log

if exist selftest\report.txt del /q selftest\report.txt
start "" /wait "src\Pliego\bin\Debug\net10.0-windows\Pliego.exe" --selftest "%~dp0selftest"
echo SELFTEST_EXIT=%errorlevel% >> build.log
echo [%date% %time%] Terminado >> build.log
