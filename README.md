# Pliego

Editor de PDF de escritorio para Windows 10 y 11 (nombre provisional).
Hecho en C# con WPF (.NET 10) y el motor PDFium.

## Qué hace (versión 0.7)

- Ver PDFs: desplazamiento continuo, miniaturas, zoom (Ctrl + rueda), ir a página
- Buscar texto con resaltado (Ctrl+F, Intro/F3 siguiente, Mayús+F3 anterior)
- Girar, eliminar, subir y bajar páginas (selección múltiple en las miniaturas)
- Insertar otro PDF o imágenes en cualquier posición
- Combinar varios PDF en uno nuevo
- Crear un PDF a partir de imágenes (A4, respeta la orientación de las fotos)
- Extraer páginas a un PDF nuevo y dividir un PDF en varios archivos
- PDFs protegidos con contraseña
- Arrastrar y soltar PDFs o imágenes en la ventana
- Guardar encima del original de forma segura (se escribe primero en un temporal)

### Uso general
- Interfaz tipo cinta (Inicio, Editar, Páginas, Firmar, Ver) con iconos de colores y menú Archivo
  desplegable con iconos; pantalla de inicio con tarjetas
- Rellenar formularios PDF: campos marcados en azul, clic para escribir (Tab = siguiente), casillas,
  listas desplegables; los valores se guardan como en Acrobat. Los formularios XFA solo se ven
- Explorador de Windows: vista previa de PDF (Alt+P) y miniaturas de la primera página, registradas
  para el usuario al abrir Pliego (Archivo → Integración con Windows para activarlo/desactivarlo);
  Pliego aparece en «Abrir con» y en Aplicaciones predeterminadas
- Imágenes: 8 tiradores (esquinas = proporcional, Mayús = libre; lados = estirar), teclas + y −,
  «Tamaño y posición…» en cm o %, girar 90°, voltear, recortar, reemplazar, duplicar (Ctrl+D),
  ajustar al ancho, centrar, traer al frente / enviar al fondo
- Clic derecho en la página: añadir texto, insertar o pegar imagen, firma manuscrita o firma con
  certificado justo ahí, seleccionar todo (Ctrl+A); con varios elementos, alinear
- Selección múltiple: arrastrar un rectángulo en zona vacía o Ctrl+clic; mover/escalar el grupo;
  flechas del teclado para ajustar (Mayús = 10 puntos)
- Herramienta «Seleccionar» por defecto: clic en una imagen o texto para seleccionarlo, arrastrar
  para moverlo, esquina para cambiar el tamaño (imágenes), Supr para borrar, doble clic para
  editar un texto, botón derecho para guardar/copiar la imagen o añadir texto
- Pegar imágenes del portapapeles (Ctrl+V), por ejemplo capturas de pantalla
- Reordenar páginas arrastrando las miniaturas; menú de botón derecho en las miniaturas
- Imprimir (Ctrl+P) y exportar páginas como imágenes PNG/JPG (96–300 ppp)
- Documentos recientes en la pantalla de inicio y en Archivo → Recientes

### Edición (tipo procesador de textos)
- Modo «Editar texto»: al pasar el ratón se marcan los párrafos; con un clic se edita directamente
  sobre la página, con barra de formato (negrita, cursiva, fuente, tamaño, color, alineación)
- Detecta párrafos de varias líneas y su alineación (izquierda, centrado, derecha, justificado);
  al aplicar, el texto se recoloca en líneas dentro del ancho del párrafo
- «Añadir texto»: clic en la página y escribir
- Deshacer / rehacer (Ctrl+Z / Ctrl+Y) para texto, imágenes y operaciones de páginas
- Fuentes al editar (como Acrobat): 1) la fuente original del PDF si ya contiene todas las letras
  (idéntico y sin aumentar el tamaño); 2) la misma fuente instalada en Windows, incrustada;
  3) una fuente estándar parecida. Cada palabra se coloca por separado (no depende del espacio)
- Limitación: un PDF no tiene flujo de documento; si un párrafo crece, no empuja lo de debajo

### Firma
- Firma manuscrita: se dibuja con el ratón/lápiz o se carga una imagen; se coloca con un clic
  o arrastrando un rectángulo del tamaño deseado
  (se guarda en `%LOCALAPPDATA%\Pliego\firma.png`)
- Firma digital con certificado del almacén de Windows (FNMT, DNIe, de empresa...):
  PAdES (`ETSI.CAdES.detached`, SHA-256, atributo signing-certificate-v2), sello visible opcional
  con la firma manuscrita, mediante actualización incremental (admite varias firmas en el mismo PDF)
- Lista solo los certificados que sirven para firmar (oculta los de pruebas como «localhost»);
  opción para ver también los caducados o sin clave. Detecta todos los certificados de Windows (usuario y equipo, DNIe/tarjetas con el lector puesto):
  persona física, representante de empresa, sello de empresa, empleado público; muestra en gris
  los que no sirven y por qué (caducado, sin clave privada, autofirmado…). Importar .pfx/.p12.
  Firmar → Certificados del equipo… los lista aunque no haya un PDF abierto
- El sello de un certificado de representante añade «en representación de EMPRESA»
- Sello visible limpio: «Firmado digitalmente por Nombre Apellidos» (NIF opcional) con la firma
  manuscrita encima; se puede dibujar la firma desde la propia ventana de firmar
- Sello de tiempo RFC 3161 opcional (por defecto http://timestamp.digicert.com)
- Validación a largo plazo (LTV, PAdES-B-LT): DSS con certificados y listas de revocación (CRL)
- Ver y comprobar las firmas de un documento (integridad, cambios posteriores, confianza del certificado)

## Requisitos para compilar

- Windows 10/11 x64
- .NET 10 SDK (`winget install Microsoft.DotNet.SDK.10`)

## Compilar y probar

- `build.cmd`: compila en Debug y ejecuta la autoprueba del motor.
  - Resultado de compilación: `build.log`
  - Resultado de las pruebas: `selftest\report.txt`
- `run.cmd`: abre la aplicación.

También se puede abrir `src\Pliego\Pliego.csproj` con Visual Studio 2022/2026 o VS Code.

## Estructura

```
src/Pliego/
  Pdf/PdfiumNative.cs     Llamadas a pdfium.dll (P/Invoke)
  Pdf/PdfDocument.cs      Documento: abrir, renderizar, buscar, editar páginas, guardar
  Pdf/PdfDocument.Editing.cs  Edición de texto e imágenes
  Pdf/ImageImport.cs      Imágenes -> páginas PDF
  Pdf/PdfSigner.cs        Firma PAdES incremental y verificación
  Pdf/Low/                Lector propio de la estructura PDF (xref, object streams)
  EditDialogs.cs          Diálogos de edición y firma
  MainWindow.xaml(.cs)    Interfaz principal
  PageItem.cs             Modelo de cada página en pantalla
  Dialogs.cs              Diálogo de texto/contraseña
  Diagnostics/SelfTest.cs Autoprueba (Pliego.exe --selftest <carpeta>)
```

## Licencias de terceros

- PDFium (Google): BSD-3-Clause / Apache-2.0
- Binarios de PDFium: paquete `bblanchon.PDFium.Win32` (pdfium-binaries)
- System.Security.Cryptography.Pkcs (Microsoft): MIT

## Pendiente (próximas fases)

Rellenar formularios, anotaciones (subrayar, notas, dibujar), mover/redimensionar objetos,
Word/Excel a PDF, OCR, imprimir, instalador MSI.
