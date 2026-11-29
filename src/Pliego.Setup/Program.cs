using System;
using System.Linq;
using System.Windows.Forms;

namespace Pliego.Setup;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        bool uninstall = args.Any(a => a.Equals("/uninstall", StringComparison.OrdinalIgnoreCase));
        bool quiet = args.Any(a => a.Equals("/quiet", StringComparison.OrdinalIgnoreCase));

        if (quiet)
        {
            try
            {
                if (uninstall) Installer.Uninstall((_, _) => { });
                else Installer.Install(true, (_, _) => { }, default);
                return 0;
            }
            catch (Exception)
            {
                return 1;
            }
        }

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new SetupForm(uninstall));
        return 0;
    }
}
