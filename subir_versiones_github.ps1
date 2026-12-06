# Publica cada versión de Pliego como «Release» en GitHub (una página por versión con su instalador
# y la aplicación en .zip). Usa la sesión de GitHub que ya guarda Git en este equipo (no pide ni muestra contraseñas).
#
#   powershell -ExecutionPolicy Bypass -File subir_versiones_github.ps1 [-Solo v0.9.2]
#
# Resultado en releases.log. Si una versión ya está publicada, solo sube los archivos que le falten.
param([string]$Solo = "")

$ErrorActionPreference = "Stop"
# owner/repo sale de github_url.txt (no se sube a Git)
$raizRepo = Split-Path -Parent $MyInvocation.MyCommand.Path
$repo = ((Get-Content (Join-Path $raizRepo "github_url.txt") -Raw).Trim() -replace '^https://github.com/', '' -replace '\.git$', '')
$raiz = Split-Path -Parent $MyInvocation.MyCommand.Path
$log = Join-Path $raiz "releases.log"
$versiones = Join-Path ([Environment]::GetFolderPath("UserProfile")) "Downloads\Pliego_Versiones"
"[$(Get-Date -Format 'dd/MM/yyyy HH:mm:ss')] Publicando versiones en GitHub" | Out-File $log -Encoding utf8

function Log($texto) { $texto | Out-File $log -Append -Encoding utf8 }

# Sesión de GitHub guardada por Git (Administrador de credenciales de Git)
$respuesta = "protocol=https`nhost=github.com`n`n" | git credential fill 2>$null
$token = ($respuesta | Where-Object { $_ -like "password=*" }) -replace "^password=", ""
if (-not $token) { Log "SIN_SESION: abre GitHub con Git una vez (git_subir.cmd) y vuelve a probar"; exit 1 }
$cabeceras = @{ Authorization = "token $token"; Accept = "application/vnd.github+json"; "User-Agent" = "Pliego" }

function Api($metodo, $ruta, $cuerpo = $null) {
    $url = "https://api.github.com/repos/$repo$ruta"
    if ($cuerpo -eq $null) { return Invoke-RestMethod -Method $metodo -Uri $url -Headers $cabeceras }
    $json = [Text.Encoding]::UTF8.GetBytes(($cuerpo | ConvertTo-Json -Depth 5))
    return Invoke-RestMethod -Method $metodo -Uri $url -Headers $cabeceras -Body $json -ContentType "application/json; charset=utf-8"
}

# Comandos de git sin que un aviso por la salida de error pare el script
function GitSeguro([string[]]$argumentos) {
    $antes = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    try { $salida = & git.exe -C $raiz @argumentos 2>$null; if ($LASTEXITCODE -ne 0) { return $null }; return "$salida".Trim() }
    finally { $ErrorActionPreference = $antes }
}

function Commit($tag) { return GitSeguro @("rev-list", "-n", "1", $tag) }

$lista = @(
    @{ Tag = "v0.6.0"; Carpeta = "v0.6_2026-11-28_2305"; Titulo = "Pliego 0.6"; Base = "dc25935";
       Texto = "Primera versión estable (28/11/2026). Ver y organizar PDF, editar texto como en Word, imágenes (mover, tamaño, recortar, girar), clic derecho, firma manuscrita y con certificado (sello de tiempo, LTV), imprimir.`n`n**Esta versión es anterior al repositorio**: su código no está en Git (la etiqueta apunta al primer commit, que es la 0.7). Aquí solo está la aplicación." },
    @{ Tag = "v0.7.0"; Carpeta = "v0.7_2026-11-29_1423"; Titulo = "Pliego 0.7";
       Texto = "Menú tipo cinta con pestañas e iconos, pantalla de inicio con tarjetas, rellenar formularios PDF, lista de firma solo con certificados válidos, vista previa y miniaturas de PDF en el Explorador, «Abrir con Pliego», icono propio. Sin instalador (aplicación en .zip)." },
    @{ Tag = "v0.8.0"; Carpeta = "v0.8_2026-11-29_1432"; Titulo = "Pliego 0.8";
       Texto = "Pestaña Comentar (resaltar, subrayar, tachar, notas, formas, dibujo a mano), tablas, números de página, marca de agua, interfaz ampliable e instalador PliegoSetup.exe." },
    @{ Tag = "v0.9.0"; Carpeta = "v0.9_2026-11-29_1614"; Titulo = "Pliego 0.9";
       Texto = "Sello de firma nuevo, pestaña Formato de texto al editar, duplicar texto, zoom escribiendo el porcentaje, ventana de imprimir propia, instalador con «Abrir con» y opción de predeterminado.`n`n**Problema conocido:** la vista previa del Explorador puede dejarlo colgado. Corregido en la 0.9.2." },
    @{ Tag = "v0.9.1"; Carpeta = "v0.9.1_2026-11-29_2025"; Titulo = "Pliego 0.9.1";
       Texto = "Editar una palabra conserva su formato exacto, duplicar tal cual, convertir Word/Excel/PowerPoint a PDF, sello que se adapta al recuadro.`n`n**Problema conocido:** la vista previa del Explorador (hecha con .NET) aún puede dejarlo pensando unos segundos. Corregido en la 0.9.2 con una vista previa nativa." },
    @{ Tag = "v0.9.2"; Carpeta = "v0.9.2_2026-11-29_2156"; Titulo = "Pliego 0.9.2";
       Texto = "Vista previa del Explorador nativa (sin .NET), rellenar como en papel (✓ ✗ ● y fecha), Office a PDF solo en el menú Archivo." },
    @{ Tag = "v0.9.3"; Carpeta = "v0.9.3_2026-11-29_2337"; Titulo = "Pliego 0.9.3";
       Texto = "Sello de firma sobrio (como Adobe o Autofirma) y las firmas visibles y los formularios se ven en la vista previa y las miniaturas del Explorador." },
    @{ Tag = "v0.9.4"; Carpeta = "v0.9.4_2026-11-30_0056"; Titulo = "Pliego 0.9.4";
       Texto = "El instalador actualiza aunque el Explorador esté usando la vista previa o las miniaturas de Pliego." },
    @{ Tag = "v0.9.5"; Carpeta = "v0.9.5_2026-11-30_2014"; Titulo = "Pliego 0.9.5";
       Texto = "Herramientas como Acrobat Pro: OCR, tachado definitivo, contraseña AES-256, comparar y exportar a Word. Predeterminado guiado en Windows 10 y 11." },
    @{ Tag = "v0.9.6"; Carpeta = "v0.9.6_2026-11-30_2235"; Titulo = "Pliego 0.9.6";
       Texto = "Aviso de versión nueva, sugerencia de OCR al abrir escaneos, permiso de rellenar/comentar al proteger y correcciones." },
    @{ Tag = "v0.9.7"; Carpeta = "v0.9.7_2026-11-30_2255"; Titulo = "Pliego 0.9.7";
       Texto = "Edición de texto más fiable, predeterminado desde el instalador en Windows 10 y vista previa general restaurable." },
    @{ Tag = "v0.9.8"; Carpeta = "v0.9.8_2026-12-01_0045"; Titulo = "Pliego 0.9.8";
       Texto = "Actualización automática desde Pliego, con vuelta a la versión anterior si la instalación falla." },
    @{ Tag = "v0.9.9"; Carpeta = "v0.9.9_2026-12-02_0020"; Titulo = "Pliego 0.9.9";
       Texto = "Sello de firma formal (como los oficiales), firma manuscrita dibujada, escrita o desde foto, revisión PAdES." },
    @{ Tag = "v0.9.10"; Carpeta = "v0.9.10_2026-12-05_1400"; Titulo = "Pliego 0.9.10";
       Texto = "**Correcciones de las pruebas en Windows 10** (también mejoran Windows 11)`n`n- Editar texto: sin «ÿ» ni letras perdidas; símbolos y otros alfabetos (→ ✓ € ½, cirílico, chino…) con fuentes de Windows incrustadas solo en parte.`n- Números de página y marcas de agua en todos los PDF.`n- Resaltar, subrayar y tachar con un arrastre fino; notas, formas y dibujos visibles en cualquier lector e impresora.`n- **Impresión en vectores**: texto nítido y trabajos mucho más pequeños, con los formularios rellenados.`n- OCR de escaneos girados; los PDF protegidos avisan de lo que no permiten; un mismo PDF en una sola ventana.`n- TIFF de varias páginas, búsqueda con páginas de distinto tamaño, recientes con «_».`n`nLa 0.9.11 corrige lo que se encontró al probar esta versión: es mejor instalar la 0.9.11." },
    @{ Tag = "v0.9.11"; Carpeta = "v0.9.11_2026-12-06_1425"; Titulo = "Pliego 0.9.11";
       Texto = "Combinar e insertar PDF sin cerrarse, conservando formularios, enlaces internos y marcadores; permisos de los PDF protegidos también en atajos y menús; Windows 10: «Abrir los PDF con Pliego» directo a Configuración." },
    @{ Tag = "v0.9.12"; Carpeta = "v0.9.12_2026-12-06_1440"; Titulo = "Pliego 0.9.12"; Texto = "" }
)

$ok = $true
foreach ($v in $lista) {
    if ($Solo -and $v.Tag -ne $Solo) { continue }
    $carpeta = Join-Path $versiones $v.Carpeta
    $instalador = Join-Path $carpeta "instalador\PliegoSetup.exe"
    $app = Join-Path $carpeta "aplicacion"
    if ($v.Tag -eq $lista[-1].Tag) {
        $instalador = Join-Path $raiz "instalador\PliegoSetup.exe"
        $app = Join-Path $raiz "publish\app"
        $notas = Join-Path $raiz "selftest\notas_actual.md"
        if (Test-Path $notas) { $v.Texto = [IO.File]::ReadAllText($notas, [Text.Encoding]::UTF8) }  # texto simple (Get-Content añade propiedades que GitHub rechaza)
    }
    if (-not (Test-Path $app) -and -not (Test-Path $instalador)) { Log "SALTADA $($v.Tag): no están sus archivos"; continue }
    try {
        $release = $null
        try { $release = Api GET "/releases/tags/$($v.Tag)" } catch { $release = $null }
        if (-not $release) {
            $cuerpo = @{ tag_name = $v.Tag; name = $v.Titulo; body = $v.Texto; draft = $false; prerelease = $false }
            if (-not (Commit $v.Tag)) {
                $base = if ($v.Base) { GitSeguro @("rev-parse", $v.Base) } else { GitSeguro @("rev-parse", "HEAD") }
                $cuerpo.target_commitish = $base
            }
            $release = Api POST "/releases" $cuerpo
            Log "CREADA $($v.Tag)"
        } else { Log "YA_EXISTE $($v.Tag)" }

        $archivos = @()
        if (Test-Path $instalador) { $archivos += @{ Ruta = $instalador; Nombre = "PliegoSetup-$($v.Tag.TrimStart('v')).exe" } }
        # La versión más reciente lleva además "PliegoSetup.exe": así el enlace .../releases/latest/download/PliegoSetup.exe
        # del README siempre descarga la última
        if ((Test-Path $instalador) -and $v.Tag -eq $lista[-1].Tag) { $archivos += @{ Ruta = $instalador; Nombre = "PliegoSetup.exe" } }
        if (Test-Path $app) {
            $zip = Join-Path $env:TEMP "Pliego-$($v.Tag.TrimStart('v'))-aplicacion.zip"
            if (Test-Path $zip) { Remove-Item $zip -Force }
            Compress-Archive -Path (Join-Path $app "*") -DestinationPath $zip -CompressionLevel Optimal
            $archivos += @{ Ruta = $zip; Nombre = "Pliego-$($v.Tag.TrimStart('v'))-aplicacion.zip" }
        }
        $existentes = @($release.assets | ForEach-Object { $_.name })
        foreach ($a in $archivos) {
            if ($existentes -contains $a.Nombre) { Log "  ya estaba $($a.Nombre)"; continue }
            $url = "https://uploads.github.com/repos/$repo/releases/$($release.id)/assets?name=$([Uri]::EscapeDataString($a.Nombre))"
            Invoke-RestMethod -Method POST -Uri $url -Headers $cabeceras -InFile $a.Ruta -ContentType "application/octet-stream" | Out-Null
            Log "  subido $($a.Nombre) ($([math]::Round((Get-Item $a.Ruta).Length / 1MB, 1)) MB)"
        }
    } catch {
        $ok = $false
        $detalle = if ($_.ErrorDetails) { " " + $_.ErrorDetails.Message } else { "" }
        Log "ERROR $($v.Tag): $($_.Exception.Message)$detalle"
    }
}
if ($ok) { Log "RELEASES_OK" } else { Log "RELEASES_CON_ERRORES" }
