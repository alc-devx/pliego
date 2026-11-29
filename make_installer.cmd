@echo off
rem Crea el instalador instalador\PliegoSetup.exe (version Release de Pliego + vista previa del Explorador).
rem Resultado y errores en installer.log
setlocal
cd /d "%~dp0"
set "DOTNET=%ProgramFiles%\dotnet\dotnet.exe"
if not exist "%DOTNET%" set "DOTNET=dotnet"

echo [%date% %time%] Creando instalador... > installer.log
taskkill /f /im prevhost.exe >nul 2>&1
if exist publish rmdir /s /q publish

"%DOTNET%" publish "src\Pliego\Pliego.csproj" -c Release -o "publish\app" -nologo -v:minimal >> installer.log 2>&1
if errorlevel 1 goto fail
"%DOTNET%" publish "src\Pliego.Preview\Pliego.Preview.csproj" -c Release -o "publish\app\preview" -nologo -v:minimal >> installer.log 2>&1
if errorlevel 1 goto fail
del /q "publish\app\*.pdb" "publish\app\preview\*.pdb" >nul 2>&1

powershell -NoProfile -ExecutionPolicy Bypass -Command "Add-Type -AssemblyName System.IO.Compression.FileSystem; [IO.Compression.ZipFile]::CreateFromDirectory('%~dp0publish\app', '%~dp0publish\payload.zip')" >> installer.log 2>&1
if errorlevel 1 goto fail

"%DOTNET%" build "src\Pliego.Setup\Pliego.Setup.csproj" -c Release -nologo -v:minimal "-p:PayloadZip=%~dp0publish\payload.zip" >> installer.log 2>&1
if errorlevel 1 goto fail

if not exist instalador mkdir instalador
copy /y "src\Pliego.Setup\bin\Release\net48\PliegoSetup.exe" "instalador\PliegoSetup.exe" >> installer.log
if errorlevel 1 goto fail
echo INSTALLER_OK >> installer.log
goto end

:fail
echo INSTALLER_FAILED >> installer.log

:end
echo [%date% %time%] Terminado >> installer.log
