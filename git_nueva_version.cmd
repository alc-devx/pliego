@echo off
rem Guarda los cambios en Git como una version nueva y los sube a GitHub.
rem Uso: git_nueva_version.cmd  (lee la version de version.txt y el mensaje de selftest\commit_msg.txt)
chcp 65001 >nul
setlocal
cd /d "%~dp0"
set "GIT=%ProgramFiles%\Git\cmd\git.exe"
if not exist "%GIT%" set "GIT=git"
set /p VER=<version.txt
echo [%date% %time%] Version %VER% > git.log
"%GIT%" add -A >> git.log 2>&1
"%GIT%" commit -F selftest\commit_msg.txt >> git.log 2>&1
if errorlevel 1 goto fail
"%GIT%" tag -a v%VER% -m "Pliego %VER%" >> git.log 2>&1
"%GIT%" log --oneline -n 5 >> git.log 2>&1
echo COMMIT_OK >> git.log
call git_subir.cmd
goto end
:fail
echo COMMIT_FAILED >> git.log
:end
