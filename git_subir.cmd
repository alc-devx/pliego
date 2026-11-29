@echo off
rem Sube el repositorio a GitHub (privado). La direccion del repositorio se lee de github_url.txt.
rem La primera vez Git abre el navegador para que inicies sesion en GitHub.
setlocal
cd /d "%~dp0"
set "GIT=%ProgramFiles%\Git\cmd\git.exe"
if not exist "%GIT%" set "GIT=git"
echo [%date% %time%] Subiendo a GitHub... > git_subir.log
if not exist github_url.txt (
  echo FALTA github_url.txt >> git_subir.log
  goto fail
)
set /p URL=<github_url.txt
"%GIT%" remote remove origin >nul 2>&1
"%GIT%" remote add origin %URL% >> git_subir.log 2>&1
"%GIT%" push -u origin main >> git_subir.log 2>&1
if errorlevel 1 goto fail
"%GIT%" push origin --tags >> git_subir.log 2>&1
if errorlevel 1 goto fail
echo SUBIDA_OK >> git_subir.log
goto end
:fail
echo SUBIDA_FAILED >> git_subir.log
echo.
echo No se pudo subir. Revisa git_subir.log
pause
:end
echo [%date% %time%] Terminado >> git_subir.log
