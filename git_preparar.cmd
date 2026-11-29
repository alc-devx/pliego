@echo off
rem Crea el repositorio Git local con el historial de versiones (0.7 y 0.8) y lo deja listo para subir.
rem Resultado en git.log
setlocal
chcp 65001 >nul
cd /d "%~dp0"
set "GIT=%ProgramFiles%\Git\cmd\git.exe"
if not exist "%GIT%" set "GIT=git"
set "VERSIONES=%~dp0..\Pliego_Versiones"

echo [%date% %time%] Preparando repositorio... > git.log
if exist ".git" (
  rem Si todavía no se ha subido a GitHub, se vuelve a crear desde cero (por ejemplo, para corregir el historial)
  "%GIT%" remote get-url origin >nul 2>&1 && (
    echo YA_EXISTE: el repositorio ya esta conectado a GitHub, no se toca >> git.log
    goto resumen
  )
  rmdir /s /q ".git"
)

"%GIT%" init -b main >> git.log 2>&1
if errorlevel 1 goto fail
rem Autor de los commits: se usa el global si existe; si no, solo para este repositorio
"%GIT%" config user.name >nul 2>&1 || "%GIT%" config user.name "alc"
"%GIT%" config user.email >nul 2>&1 || "%GIT%" config user.email "171972557+AleLuqueCaz@users.noreply.github.com"
"%GIT%" config core.autocrlf true

rem --- Versión 0.7 (con su fecha real) ---
set "GIT_AUTHOR_DATE=2026-11-29T14:23:00+01:00"
set "GIT_COMMITTER_DATE=2026-11-29T14:23:00+01:00"
"%GIT%" --work-tree="%VERSIONES%\v0.7_2026-11-29_1423\codigo" add -A >> git.log 2>&1
if errorlevel 1 goto fail
"%GIT%" commit -q -m "Pliego 0.7: interfaz tipo cinta, formularios, vista previa en el Explorador" -m "Menú tipo cinta con iconos, rellenar formularios PDF, lista de firma solo con certificados válidos, vista previa y miniaturas de PDF en el Explorador, Abrir con Pliego, instalador inicial." >> git.log 2>&1
if errorlevel 1 goto fail
"%GIT%" tag -a v0.7.0 -m "Pliego 0.7" >> git.log 2>&1

rem --- Versión 0.8 ---
set "GIT_AUTHOR_DATE=2026-11-29T14:32:00+01:00"
set "GIT_COMMITTER_DATE=2026-11-29T14:32:00+01:00"
"%GIT%" --work-tree="%VERSIONES%\v0.8_2026-11-29_1432\codigo" add -A >> git.log 2>&1
if errorlevel 1 goto fail
"%GIT%" commit -q -m "Pliego 0.8: comentarios, tablas, números de página, marca de agua" -m "Pestaña Comentar (resaltar, subrayar, tachar, notas, formas, dibujo), tablas, números de página, marca de agua, interfaz más grande, tarjetas de inicio, instalador PliegoSetup.exe, se quita una librería con vulnerabilidades conocidas." >> git.log 2>&1
if errorlevel 1 goto fail
"%GIT%" tag -a v0.8.0 -m "Pliego 0.8" >> git.log 2>&1

rem --- Lo que hay ahora en la carpeta (logo nuevo, documentación) ---
set "GIT_AUTHOR_DATE="
set "GIT_COMMITTER_DATE="
"%GIT%" add -A >> git.log 2>&1
"%GIT%" diff --cached --quiet || "%GIT%" commit -q -m "Logo nuevo, README y scripts de Git" >> git.log 2>&1

:resumen
echo. >> git.log
echo --- Historial --- >> git.log
"%GIT%" log --oneline --decorate >> git.log 2>&1
echo --- Archivos en el repositorio --- >> git.log
"%GIT%" ls-files >> git.log 2>&1
echo --- Sin guardar --- >> git.log
"%GIT%" status --short >> git.log 2>&1
echo GIT_OK >> git.log
goto end

:fail
echo GIT_FAILED >> git.log

:end
echo [%date% %time%] Terminado >> git.log
