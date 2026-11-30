using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Pliego.Setup;

/// <summary>Ventana del instalador: bienvenida → progreso → terminado.</summary>
internal sealed class SetupForm : Form
{
    private static readonly Color Accent = Color.FromArgb(0x1F, 0x4E, 0x79);
    private readonly bool _uninstall;
    private readonly Label _title = new() { AutoSize = false, ForeColor = Color.White, Font = new Font("Segoe UI Semibold", 18f), Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(20, 0, 0, 0) };
    private readonly Label _text = new() { AutoSize = false, Font = new Font("Segoe UI", 10f), Location = new Point(24, 96), Size = new Size(470, 120) };
    private readonly CheckBox _desktop = new() { Text = "Crear un acceso directo en el escritorio", Checked = true, AutoSize = true, Font = new Font("Segoe UI", 9.5f), Location = new Point(26, 222) };
    private readonly CheckBox _default = new() { Text = "Abrir los PDF con Pliego (programa predeterminado)", Checked = true, AutoSize = true, Font = new Font("Segoe UI", 9.5f), Location = new Point(26, 248) };
    private readonly CheckBox _launch = new() { Text = "Abrir Pliego al terminar", Checked = true, AutoSize = true, Font = new Font("Segoe UI", 9.5f), Location = new Point(26, 222), Visible = false };
    private readonly ProgressBar _progress = new() { Location = new Point(26, 230), Size = new Size(466, 18), Visible = false };
    private readonly Label _status = new() { AutoSize = false, Font = new Font("Segoe UI", 9f), ForeColor = Color.DimGray, Location = new Point(26, 254), Size = new Size(466, 20), Visible = false };
    private readonly Button _ok = new() { Size = new Size(110, 32), Location = new Point(262, 300), Font = new Font("Segoe UI", 9.5f) };
    private readonly Button _cancel = new() { Text = "Cancelar", Size = new Size(110, 32), Location = new Point(382, 300), Font = new Font("Segoe UI", 9.5f) };
    private bool _busy, _finished;
    private readonly CancellationTokenSource _cts = new();

    private readonly bool _update;

    public SetupForm(bool uninstall, bool update = false)
    {
        _uninstall = uninstall;
        _update = update;
        Text = uninstall ? "Desinstalar Pliego" : "Instalar Pliego";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = true;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(520, 350);
        BackColor = Color.White;
        Font = new Font("Segoe UI", 9f);
        AutoScaleMode = AutoScaleMode.Dpi;
        try
        {
            Icon = Icon.ExtractAssociatedIcon(System.Reflection.Assembly.GetExecutingAssembly().Location);
        }
        catch (Exception)
        {
            // sin icono
        }

        var header = new Panel { Dock = DockStyle.Top, Height = 72, BackColor = Accent };
        header.Controls.Add(_title);
        Controls.Add(header);
        Controls.AddRange(new Control[] { _text, _desktop, _default, _launch, _progress, _status, _ok, _cancel });
        AcceptButton = _ok;

        if (uninstall)
        {
            _title.Text = "Desinstalar Pliego";
            _text.Text = $"Se quitará Pliego de este equipo ({Installer.InstallDir}), con sus accesos directos y la vista previa de PDF " +
                         "en el Explorador.\n\nTus documentos PDF no se tocan.";
            _desktop.Visible = false;
            _default.Visible = false;
            _ok.Text = "Desinstalar";
        }
        else
        {
            _title.Text = $"Pliego {Installer.Version}";
            bool runtime = Installer.HasDesktopRuntime();
            _text.Text = "Ver, editar, organizar y firmar documentos PDF.\n\n" +
                         $"Se instalará en {Installer.InstallDir}." +
                         (runtime ? "" : "\n\nTambién se descargará e instalará .NET 10 de Microsoft (unos 60 MB), que Pliego necesita.") +
                         "\n\nLos PDF se verán en la vista previa del Explorador (Alt+P) y Pliego saldrá en «Abrir con».";
            _ok.Text = "Instalar";
            if (update)
            {
                // Actualización pedida desde Pliego: sin opciones, empieza sola y al terminar vuelve a abrir Pliego
                _title.Text = $"Actualizando Pliego a la {Installer.Version}";
                _text.Text = "Pliego se está actualizando. Tus documentos y ajustes no se tocan.\n\nAl terminar se abrirá Pliego de nuevo.";
                _desktop.Checked = Installer.HasDesktopShortcut;
                _desktop.Visible = _default.Visible = false;
                _default.Checked = false;
                _launch.Checked = true;
                _ok.Enabled = false;
                Shown += async (_, _) => await RunUpdateAsync();
            }
        }

        _ok.Click += async (_, _) => await OkClickedAsync();
        _cancel.Click += (_, _) =>
        {
            if (_busy) _cts.Cancel();
            else Close();
        };
        FormClosing += (_, e) =>
        {
            if (_busy) e.Cancel = true;
        };
    }

    private async Task RunUpdateAsync()
    {
        // Pliego se cierra al lanzar la actualización: se le da un momento
        _status.Visible = true;
        _status.Text = "Esperando a que se cierre Pliego…";
        for (int i = 0; i < 40 && Installer.IsPliegoRunning(); i++) await Task.Delay(500);
        if (Installer.IsPliegoRunning())
        {
            _ok.Enabled = true;
            _status.Text = "Cierra Pliego (guardando tus cambios) y pulsa Instalar.";
            return;
        }
        await OkClickedAsync();
        // Haya ido bien o no (si falló, se volvió a la versión anterior y ya se ha avisado), Pliego se vuelve a abrir
        if (File.Exists(Installer.AppExe))
        {
            try { Installer.LaunchAsUser(); } catch (Exception) { /* se abre desde el menú Inicio */ }
        }
        _busy = false;
        Close();
    }

    private async Task OkClickedAsync()
    {
        if (_finished)
        {
            bool launched = false;
            if (!_uninstall && _default.Checked)
            {
                try
                {
                    if (Installer.IsWindows11) Installer.OpenDefaultAppsAsUser();
                    else
                    {
                        Installer.RequestDefaultThroughPliego();
                        launched = true;
                    }
                }
                catch (Exception)
                {
                    // se puede hacer desde Pliego: Archivo → Integración con Windows
                }
            }
            if (!_uninstall && _launch.Checked && !launched)
            {
                try
                {
                    Installer.LaunchAsUser();
                }
                catch (Exception)
                {
                    // se puede abrir desde el menú Inicio
                }
            }
            Close();
            return;
        }

        if (Installer.IsPliegoRunning())
        {
            MessageBox.Show(this, "Pliego está abierto. Ciérralo (guardando tus cambios) y vuelve a pulsar el botón.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (_uninstall && MessageBox.Show(this, "¿Seguro que quieres desinstalar Pliego?", Text,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;

        _busy = true;
        _ok.Enabled = false;
        _desktop.Visible = false;
        _default.Visible = false;
        _progress.Visible = _status.Visible = true;
        bool desktop = _desktop.Checked;
        void Report(int percent, string message) => BeginInvoke(new Action(() =>
        {
            _progress.Value = Math.Max(0, Math.Min(100, percent));
            _status.Text = message;
        }));

        try
        {
            if (_uninstall) await Task.Run(() => Installer.Uninstall(Report));
            else await Task.Run(() => Installer.Install(desktop, Report, _cts.Token));
            _finished = true;
            _progress.Value = 100;
            if (_uninstall)
            {
                _text.Text = "Pliego se ha desinstalado.";
                _status.Text = "";
            }
            else
            {
                _text.Text = "Pliego está instalado.\n\nLo tienes en el menú Inicio" + (desktop ? " y en el escritorio" : "") +
                             " y en el clic derecho de los PDF («Abrir con Pliego»).\n\n" +
                             (_default.Checked
                                 ? (Installer.IsWindows11
                                     ? "Al pulsar Terminar se abrirá la configuración de Windows: pulsa «Establecer como predeterminado» y listo (Windows exige que lo confirmes tú)."
                                     : "Al pulsar Terminar se abrirá Pliego y una ventana de Windows con la lista de programas: elige «Pliego» y pulsa «Aceptar» (Windows exige que lo confirmes tú).")
                                 : "Si más adelante quieres que los PDF se abran siempre con Pliego: Archivo → Integración con Windows.");
                _progress.Visible = _status.Visible = false;
                _text.Height = 160;
                _launch.Top = 264;
                _launch.Visible = true;
            }
            _ok.Text = "Terminar";
            _cancel.Visible = false;
        }
        catch (OperationCanceledException)
        {
            _status.Text = "Cancelado.";
            _ok.Text = _uninstall ? "Desinstalar" : "Instalar";
        }
        catch (Exception ex)
        {
            _status.Text = "No se pudo completar.";
            MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            _ok.Text = "Reintentar";
        }
        finally
        {
            _busy = false;
            _ok.Enabled = true;
        }
    }
}
