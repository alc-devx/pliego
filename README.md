# Pliego

Editor de PDF de escritorio para **Windows 10 y 11**: ver, organizar, editar, comentar, rellenar y **firmar
con certificado digital** (FNMT, DNIe, certificados de empresa). Hecho en C# con WPF (.NET 10) y PDFium,
el motor PDF de Chrome. *(El nombre es provisional.)*

Versión actual: **0.8** · Historial: ver la tabla de versiones al final.

## Instalar

Descarga `PliegoSetup.exe` (en *Releases*) y ábrelo:
- Pide permiso de administrador e instala en `Archivos de programa\Pliego`.
- Crea el acceso en el menú Inicio (aparece al buscar «Pliego») y, si quieres, en el escritorio.
- Si el equipo no tiene .NET 10 (Escritorio), lo descarga de Microsoft y lo instala.
- Se desinstala desde *Configuración → Aplicaciones instaladas*.

Al no estar firmado con un certificado de editor, Windows SmartScreen puede avisar la primera vez:
*Más información → Ejecutar de todas formas*.

## Qué hace

**Ver y organizar**
- Desplazamiento continuo, miniaturas, zoom (Ctrl + rueda), buscar (Ctrl+F) con resaltado.
- Girar, borrar, mover, insertar (otro PDF o imágenes), extraer y dividir páginas; combinar PDFs;
  crear un PDF desde fotos o escaneos. Arrastrar y soltar. PDFs con contraseña.
- Imprimir (Ctrl+P), exportar páginas como imágenes, documentos recientes.

**Editar**
- Editar el texto como en un procesador de textos: detecta párrafos, alineación, negrita y cursiva y
  recoloca las líneas. Usa la fuente original del PDF siempre que puede (como Acrobat).
- Añadir texto, **tablas** (las celdas se escriben como en una hoja de cálculo), **números de página**
  y **marca de agua**.
- Imágenes: mover, 8 tiradores, tamaño exacto en cm o %, girar, voltear, recortar, reemplazar, duplicar,
  alinear, traer al frente / enviar al fondo. Pegar capturas (Ctrl+V).
- Selección múltiple, flechas para ajustar, deshacer/rehacer (Ctrl+Z / Ctrl+Y), menú de clic derecho.

**Comentar y rellenar**
- Resaltar, subrayar y tachar texto; notas adhesivas; rectángulos, círculos y dibujo a mano, con color.
  Son anotaciones PDF estándar: se ven en cualquier lector.
- Rellenar formularios PDF (texto, casillas, listas; Tab pasa al siguiente campo).

**Firmar**
- Firma manuscrita (dibujada o desde imagen).
- Firma digital PAdES con los certificados de Windows: lista solo los válidos y distingue persona
  física, representante, sello de empresa, DNIe… Sello visible con la firma manuscrita, sello de
  tiempo (RFC 3161) y validación a largo plazo (LTV). Varias firmas por documento. Verificar firmas.
- Importar certificados .pfx/.p12.

**Windows**
- Vista previa de PDF en el panel del Explorador (Alt+P) y miniaturas de la primera página.
- «Abrir con Pliego» y aparece en Aplicaciones predeterminadas.
- Interfaz tipo cinta con iconos; botones para agrandar la interfaz.

## Compilar

Requisitos: Windows 10/11 x64 y el SDK de .NET 10 (`winget install Microsoft.DotNet.SDK.10`).

| Script | Qué hace | Resultado |
|---|---|---|
| `build.cmd` | Compila y pasa las ~80 pruebas automáticas | `build.log`, `selftest\report.txt` |
| `run.cmd` | Abre la versión compilada | |
| `make_installer.cmd` | Genera el instalador | `instalador\PliegoSetup.exe`, `installer.log` |

## Estructura

```
src/Pliego/            Aplicación (WPF)
  Pdf/                 Motor: PDFium, texto, imágenes, tablas, comentarios, formularios, firma (PAdES, LTV)
  Pdf/Low/             Lector propio de la estructura PDF (necesario para firmar sin reescribir)
  MainWindow.*         Ventana: cinta, edición, selección, comentarios, formularios, deshacer…
  Diagnostics/         Pruebas automáticas (Pliego.exe --selftest <carpeta>)
src/Pliego.Preview/    Vista previa y miniaturas del Explorador (servidor COM)
src/Pliego.Setup/      Instalador (.NET Framework 4.8, funciona en cualquier Windows 10/11)
```

## Versiones

| Versión | Fecha | Novedades |
|---|---|---|
| 0.8 | 29/11/2026 | Comentarios, tablas, números de página, marca de agua, interfaz más grande, instalador, logo |
| 0.7 | 29/11/2026 | Interfaz tipo cinta, formularios, vista previa del Explorador, filtro de certificados |
| 0.6 | 28/11/2026 | Edición de texto e imágenes, firma con certificado (versión anterior al control de versiones) |

## Licencias de terceros

- PDFium (Google): BSD-3-Clause / Apache-2.0, binarios de `bblanchon.PDFium.Win32` (pdfium-binaries).
- .NET (Microsoft): MIT.
