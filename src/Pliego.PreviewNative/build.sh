#!/bin/sh
# Compila la vista previa nativa (PliegoPreview.dll) y su prueba (prueba_vista.exe) para Windows x64
# desde Linux, con clang + lld-link, sin el SDK de Windows ni la biblioteca de C.
set -e
cd "$(dirname "$0")"
mkdir -p obj compilado
for l in kernel32 user32 gdi32 shell32; do
  llvm-dlltool -m i386:x86-64 -d lib/$l.def -l obj/$l.lib
done
CFLAGS="--target=x86_64-pc-windows-msvc -O2 -ffreestanding -fno-builtin -fno-stack-protector -mno-stack-arg-probe -fms-extensions -Wall -Wextra -Wno-unused-parameter"
clang $CFLAGS -c pliego_preview.c -o obj/pliego_preview.obj
lld-link /nologo /dll /entry:DllMain /nodefaultlib /subsystem:windows /machine:x64 /opt:ref \
  /out:compilado/PliegoPreview.dll obj/pliego_preview.obj obj/kernel32.lib obj/user32.lib obj/gdi32.lib
clang $CFLAGS -c prueba_vista.c -o obj/prueba_vista.obj
lld-link /nologo /entry:Inicio /nodefaultlib /subsystem:console /machine:x64 \
  /out:compilado/prueba_vista.exe obj/prueba_vista.obj obj/kernel32.lib obj/user32.lib obj/gdi32.lib obj/shell32.lib
rm -f compilado/*.lib compilado/*.exp
echo BUILD_OK
