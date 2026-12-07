# Pliego — editor de PDF gratis para Windows

**Alternativa gratuita a Adobe Acrobat** para Windows 10 y 11: editar el texto de un PDF como en Word, rellenar
formularios, comentar, combinar y organizar páginas, reconocer texto de escaneos (OCR) y **firmar con certificado
digital** (FNMT, DNIe o certificado de empresa, con firma PAdES, el mismo estándar que AutoFirma).
Sin anuncios, sin crear cuentas y sin subir tus documentos a internet: todo se hace en tu equipo.

<p align="center">
  <a href="https://github.com/alc-devx/pliego/releases/latest/download/PliegoSetup.exe"><b>⬇️ Descargar Pliego para Windows (gratis)</b></a>
  <br>
  <a href="https://github.com/alc-devx/pliego/releases/latest"><img alt="Última versión" src="https://img.shields.io/github/v/release/alc-devx/pliego?label=versi%C3%B3n"></a>
  <a href="https://github.com/alc-devx/pliego/releases"><img alt="Descargas" src="https://img.shields.io/github/downloads/alc-devx/pliego/total?label=descargas"></a>
  <img alt="Windows 10 y 11" src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078D6">
</p>

![Pliego editando un contrato en PDF](docs/capturas/contrato.png)

## En resumen

- ✏️ **Editar el texto** de cualquier PDF como en Word, conservando la fuente original; añadir texto, imágenes, tablas,
  números de página y marca de agua.
- 🖊️ **Firmar**: con tu certificado digital (FNMT, DNIe, representante, sello de empresa), con sello visible, sello de
  tiempo y validación a largo plazo; o con tu firma manuscrita (dibujada, escrita o desde una foto).
- 📝 **Rellenar formularios** PDF, o escribir y marcar casillas «como en papel» en los que no lo son.
- 📑 **Organizar**: combinar varios PDF (conserva formularios, enlaces y marcadores), girar, mover, extraer y borrar
  páginas, crear un PDF desde fotos o convertir un Word, Excel o PowerPoint a PDF.
- 💬 **Comentar**: resaltar, subrayar, tachar, notas, formas y dibujo a mano.
- 🔍 **Reconocer texto (OCR)** en escaneos, también girados, sin internet. Buscar, copiar, comparar dos PDF y exportar a Word.
- 🔒 **Proteger con contraseña** (AES-256) y tachar datos de forma definitiva.
- 🖨️ **Imprimir** nítido (en vectores) y ligero.
- 🪟 Vista previa de los PDF en el Explorador de Windows y actualización automática.

![Rellenar un formulario PDF con Pliego](docs/capturas/formulario.png)

## Instalar

Descarga `PliegoSetup.exe` con el enlace de arriba y ábrelo:
- Pide permiso de administrador e instala en `Archivos de programa\Pliego`.
- Crea el acceso en el menú Inicio (aparece al buscar «Pliego») y, si quieres, en el escritorio.
- Si el equipo no tiene .NET 10 (Escritorio), lo descarga de Microsoft y lo instala.
- Añade Pliego a «Abrir con», al clic derecho de los PDF («Abrir con Pliego») y a la vista previa del Explorador.
- Opción para usarlo como programa predeterminado de los PDF. Windows pide confirmarlo y Pliego guía según la versión:
  en Windows 11 abre su ficha en Configuración («Establecer como predeterminado»); en Windows 10 abre
  Configuración → Aplicaciones predeterminadas y explica qué pulsar.
- Se actualiza sola: cuando hay una versión nueva aparece un botón verde arriba a la derecha; al aceptar, Pliego la
  descarga, se instala y vuelve a abrirse (si algo falla, se queda la versión anterior). Solo consulta la página pública de versiones
  de GitHub, como mucho una vez al día, sin enviar datos; se desactiva en *Archivo → Avisar cuando haya una versión nueva*.
- Se desinstala desde *Configuración → Aplicaciones instaladas* (devuelve la vista previa que hubiera antes).

Al no estar firmado con un certificado de editor (cuesta dinero), Windows SmartScreen puede avisar la primera vez:
*Más información → Ejecutar de todas formas*.

## Todas las funciones

**Ver y organizar**
- Desplazamiento continuo, miniaturas, zoom (Ctrl + rueda, botones o escribiendo el porcentaje), buscar (Ctrl+F) con resaltado.
- Girar, borrar, mover, insertar (otro PDF o imágenes), extraer y dividir páginas; combinar PDFs;
  crear un PDF desde fotos o escaneos. Arrastrar y soltar. PDFs con contraseña.
- Imprimir (Ctrl+P) con ventana propia: impresoras, páginas (1-3, 5…), copias, blanco y negro, ajustar al papel
  y vista previa. Avisa si el servicio de impresión de Windows está parado y permite activarlo.
- Exportar páginas como imágenes, documentos recientes.
- **Convertir un Word, Excel o PowerPoint en PDF** (menú Archivo) con el Office del equipo (o LibreOffice), para enviarlo como PDF sin abrir Office. En Excel cada hoja se ajusta al
  ancho de la página (y en horizontal si es ancha), para que no se corten las columnas. También arrastrando el archivo.

**Editar**
- Editar el texto como en un procesador de textos: detecta párrafos, alineación, negrita y cursiva y
  recoloca las líneas. Usa la fuente original del PDF siempre que puede (como Acrobat).
- Pestaña **Formato de texto** al editar (como en Word): fuente, tamaño, negrita, cursiva, colores, alineación.
  Al pasar el ratón por un texto se ve qué fuente y tamaño tiene.
- **Editar como Acrobat**: si cambias una palabra, una cifra o una fecha, solo se toca ese trozo y conserva
  exactamente su fuente, tamaño, color y posición.
- **Duplicar tal cual** (Ctrl+D o clic derecho): copia exacta de un texto (con sus negritas y colores) o de todo
  lo seleccionado, lista para moverla.
- Añadir texto, **tablas** (las celdas se escriben como en una hoja de cálculo), **números de página**
  y **marca de agua**.
- Imágenes: mover, 8 tiradores, tamaño exacto en cm o %, girar, voltear, recortar, reemplazar, duplicar,
  alinear, traer al frente / enviar al fondo. Pegar capturas (Ctrl+V).
- Selección múltiple, flechas para ajustar, deshacer/rehacer (Ctrl+Z / Ctrl+Y), menú de clic derecho.

**Herramientas avanzadas (como Acrobat Pro)** — pestaña Editar
- **Reconocer texto (OCR)** en PDF escaneados con el motor de Windows (sin internet): el texto se puede buscar,
  seleccionar y copiar, y la página se ve igual.
- **Tachar datos de forma definitiva**: lo que hay debajo (letras, imágenes, dibujos, campos) se elimina del
  archivo, no solo se tapa.
- **Proteger con contraseña** (AES de 256 bits) y elegir si se permite imprimir, copiar o modificar.
- **Comparar dos PDF**: lo quitado en rojo tachado y lo añadido en verde, página a página.
- **Exportar a Word** (.docx): con el Microsoft Word del equipo si lo hay (mantiene tablas e imágenes);
  si no, con el texto de cada página.

**Comentar y rellenar**
- Resaltar, subrayar y tachar texto; notas adhesivas; rectángulos, círculos y dibujo a mano, con color.
  Son anotaciones PDF estándar: se ven en cualquier lector.
- Rellenar formularios PDF (texto, casillas, listas; Tab pasa al siguiente campo).
- **Rellenar como en papel** (pestaña Firmar), para PDF que no son formularios: marcar casillas con ✓ o ✗,
  rellenar círculos (●), poner la fecha de hoy y escribir donde se haga clic. Las marcas quedan en la página.

**Firmar**
- Firma manuscrita: dibujada, escrita con letra manuscrita o desde una foto/escaneo (se quita el fondo).
- Firma digital PAdES con los certificados de Windows: lista solo los válidos y distingue persona
  física, representante, sello de empresa, DNIe… Sello visible con la firma manuscrita, sello de
  tiempo (RFC 3161) y validación a largo plazo (LTV). Varias firmas por documento. Verificar firmas.
- Sello visible sobrio (como el de Adobe o Autofirma): «Firmado digitalmente por», nombre, «en representación de», NIF opcional, fecha con zona horaria y emisor del certificado.
- Las firmas se comprueban con un validador independiente (poppler `pdfsig`): «Signature is Valid».
- Importar certificados .pfx/.p12.

**Windows**
- Vista previa de PDF en el panel del Explorador (Alt+P), con zoom (Ctrl + rueda, + / −, doble clic),
  y miniaturas de la primera página. Funciona aunque otro programa (Edge, Brave, Acrobat…) abra los PDF.
  Es un componente **nativo** (C, 26 KB): no carga .NET dentro del Explorador y el PDF se abre y se dibuja en un
  hilo aparte, así que el Explorador nunca se queda esperando.
- «Abrir con Pliego» y aparece en Aplicaciones predeterminadas.
- Interfaz tipo cinta con iconos; botones para agrandar la interfaz.

## Preguntas frecuentes

**¿Es gratis?** Sí, del todo: sin pruebas que caducan, sin anuncios y sin marcas de agua en tus documentos.

**¿Sube mis documentos a algún sitio?** No. Todo se hace en tu equipo, también el OCR (usa el motor de Windows).
Lo único que consulta en internet es si hay una versión nueva (la página pública de Releases, como mucho una vez al día)
y, al firmar, el sello de tiempo. Lo primero se puede desactivar.

**¿Por qué Windows avisa al instalar?** Porque el instalador no lleva un certificado de editor de pago. Pulsa
*Más información → Ejecutar de todas formas*. El código está aquí, a la vista.

**¿Sirve la firma para la Administración?** Pliego firma en PAdES con tu certificado (el mismo formato que AutoFirma),
con sello de tiempo y validación a largo plazo, y las firmas se comprueban con un validador independiente.
Que un organismo la acepte depende de su sede y del certificado que uses.

**¿Funciona en Windows 10?** Sí, en Windows 10 y 11 de 64 bits. Se prueba en los dos.

## English

**Pliego is a free PDF editor for Windows 10 and 11** (Spanish user interface), a free alternative to Adobe Acrobat:
edit PDF text like in Word, fill in forms, annotate, merge and organize pages, OCR scanned documents and **digitally sign
PDFs** with your certificates (PAdES with timestamp and LTV). No ads, no account, everything stays on your computer.
[Download PliegoSetup.exe](https://github.com/alc-devx/pliego/releases/latest/download/PliegoSetup.exe).

## Compilar

Requisitos: Windows 10/11 x64 y el SDK de .NET 10 (`winget install Microsoft.DotNet.SDK.10`).

| Script | Qué hace | Resultado |
|---|---|---|
| `build.cmd` | Compila y pasa las ~200 pruebas automáticas | `build.log`, `selftest\report.txt` |
| `run.cmd` | Abre la versión compilada | |
| `make_installer.cmd` | Genera el instalador | `instalador\PliegoSetup.exe`, `installer.log` |
| `git_nueva_version.cmd` | Guarda la versión en Git (etiqueta) y la sube a GitHub | `git.log`, `git_subir.log` |
| `subir_versiones_github.cmd` | Publica cada versión en *Releases* con su instalador | `releases.log` |
| `src/Pliego.PreviewNative/build.sh` | Compila la vista previa nativa (Linux o WSL, con clang + lld) | `compilado\PliegoPreview.dll` |

## Estructura

```
src/Pliego/            Aplicación (WPF)
  Pdf/                 Motor: PDFium, texto, imágenes, tablas, comentarios, formularios, firma (PAdES, LTV)
  Pdf/Low/             Lector propio de la estructura PDF (necesario para firmar sin reescribir)
  MainWindow.*         Ventana: cinta, edición, selección, comentarios, formularios, deshacer…
  Diagnostics/         Pruebas automáticas (Pliego.exe --selftest <carpeta>)
src/Pliego.PreviewNative/  Vista previa y miniaturas del Explorador (C nativo, servidor COM) y su prueba
  compilado/           PliegoPreview.dll y prueba_vista.exe ya compilados (los copia el proyecto de Pliego)
src/Pliego.Setup/      Instalador (.NET Framework 4.8, funciona en cualquier Windows 10/11)
```

## Versiones

| Versión | Fecha | Novedades |
|---|---|---|
| 0.9.12 | 06/12/2026 | Combinar conserva los botones de opción de los formularios; los PDF protegidos tampoco se exportan como imagen; el texto reconocido (OCR) se resalta justo encima de cada palabra; los PDF de ReportLab ya no pierden una fuente al añadir números de página o marca de agua |
| 0.9.11 | 06/12/2026 | Combinar ya no cierra Pliego y conserva formularios, enlaces internos y marcadores; los PDF protegidos se respetan también en atajos y menús; Windows 10: «Abrir los PDF con Pliego» va directo a Configuración |
| 0.9.10 | 05/12/2026 | Correcciones de las pruebas en Windows 10: textos y símbolos de cualquier idioma al editar, números de página y marcas de agua en todos los PDF, resaltado fiable, impresión en vectores, OCR de escaneos girados, permisos de PDF protegidos, un mismo PDF en una sola ventana |
| 0.9.9 | 02/12/2026 | Sello de firma formal (recuadro con los datos, como los oficiales), firma manuscrita dibujada, escrita o desde foto (quita el fondo), revisión PAdES |
| 0.9.8 | 01/12/2026 | Actualización automática desde Pliego (descarga, instala y vuelve a abrir), con vuelta a la versión anterior si la instalación falla |
| 0.9.7 | 30/11/2026 | Edición de texto más fiable (anchos reales, espacios al copiar, fuente equivalente de Windows, fuente incrustada solo en parte), Windows 10: predeterminado desde el instalador, vista previa general de Windows se restaura al desactivar |
| 0.9.6 | 30/11/2026 | Aviso de versión nueva y Archivo → Buscar actualizaciones, sugerencia de OCR al abrir un escaneo, permiso de rellenar/comentar al proteger con contraseña, correcciones (Ctrl+F tras el OCR, menús sin documento) |
| 0.9.5 | 30/11/2026 | Herramientas como Acrobat Pro: OCR, tachado definitivo, contraseña AES-256, comparar documentos y exportar a Word. «Predeterminado» guiado según Windows 10 u 11. Instalador compatible con Windows 10 (TLS 1.2) |
| 0.9.4 | 30/11/2026 | El instalador actualiza aunque el Explorador esté usando la vista previa o las miniaturas de Pliego (antes fallaba con «pdfium.dll está siendo utilizado por otro proceso») |
| 0.9.3 | 29/11/2026 | Sello de firma sobrio (como Adobe o Autofirma), las firmas visibles y los formularios se ven en la vista previa y en las miniaturas del Explorador |
| 0.9.2 | 29/11/2026 | Vista previa del Explorador **nativa** (el Explorador ya no se queda pensando), rellenar como en papel (✓ ✗ ● y fecha), conversión de Office solo en el menú Archivo, versiones publicadas en Releases |
| 0.9.1 | 29/11/2026 | Editar una palabra conservando su formato exacto, duplicar tal cual, Word/Excel/PowerPoint a PDF, sello que se adapta al tamaño |
| 0.9 | 29/11/2026 | Sello de firma nuevo, pestaña Formato de texto, duplicar texto, zoom escrito a mano, ventana de imprimir propia, vista previa con zoom, instalador con «Abrir con» y predeterminado |
| 0.8 | 29/11/2026 | Comentarios, tablas, números de página, marca de agua, interfaz más grande, instalador, logo |
| 0.7 | 29/11/2026 | Interfaz tipo cinta, formularios, vista previa del Explorador, filtro de certificados |
| 0.6 | 28/11/2026 | Edición de texto e imágenes, firma con certificado (versión anterior al control de versiones) |

## Licencias de terceros

- PDFium (Google): BSD-3-Clause / Apache-2.0, binarios de `bblanchon.PDFium.Win32` (pdfium-binaries).
- .NET (Microsoft): MIT.
