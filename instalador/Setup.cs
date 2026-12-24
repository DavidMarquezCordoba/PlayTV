// Instalador de PlayTV: lleva la aplicación dentro como payload.zip.
// Volver a ejecutarlo sobre una instalación existente la actualiza.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Instalador de PlayTV")]
[assembly: AssemblyProduct("PlayTV")]
[assembly: AssemblyVersion("1.5.0.0")]

static class Setup
{
    const string Version = "1.5";
    static readonly string[] Types = {
        ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm", ".ts", ".m2ts", ".mts", ".mpg", ".mpeg", ".vob", ".m4v", ".3gp", ".ogv", ".rmvb", ".divx",
        ".mp3", ".flac", ".wav", ".aac", ".m4a", ".ogg", ".opus", ".wma", ".ac3", ".dts", ".mka", ".ape" };

    [DllImport("shell32.dll")]
    static extern void SHChangeNotify(int eventId, int flags, IntPtr item1, IntPtr item2);

    static string DefaultFolder
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\PlayTV"); }
    }

    static string StartMenuLink
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "PlayTV.lnk"); }
    }

    static string DesktopLink
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "PlayTV.lnk"); }
    }

    [STAThread]
    static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        // /copiar=CARPETA: solo extrae los archivos (sin accesos directos ni registro).
        string copyTo = args.Where(a => a.StartsWith("/copiar=")).Select(a => a.Substring(8)).FirstOrDefault();

        try
        {
            using (var payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip"))
            {
                if (copyTo != null) { Extract(payload, copyTo); return 0; }
                Install(payload);
            }
            return 0;
        }
        catch (Exception error)
        {
            if (copyTo != null) return 1;
            MessageBox.Show("No se pudo completar:\n" + error.Message, "PlayTV", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    static void Extract(Stream payload, string folder)
    {
        using (var zip = new ZipArchive(payload, ZipArchiveMode.Read))
            foreach (var entry in zip.Entries)
            {
                if (entry.Name.Length == 0) continue;
                string target = Path.Combine(folder, entry.FullName.Replace('/', '\\'));
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                entry.ExtractToFile(target, true);
            }
    }

    static void Install(Stream payload)
    {
        string folder = DefaultFolder;
        string exe = Path.Combine(folder, "PlayTV.exe");
        bool update = File.Exists(exe);
        string action = update ? "Actualizar" : "Instalar";

        var form = new Form
        {
            Text = action + " PlayTV " + Version, ClientSize = new Size(440, 194), Font = new Font("Segoe UI", 9f),
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, StartPosition = FormStartPosition.CenterScreen,
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath)
        };
        var text = new Label { Left = 16, Top = 14, Width = 408, Height = 48, Text = (update ? "Se actualizará PlayTV en:\n" : "Se instalará para tu usuario (sin permisos de administrador) en:\n") + folder, AutoEllipsis = true };
        var menu = new CheckBox { Left = 16, Top = 68, Width = 408, Text = "Añadir \"Reproducir con PlayTV\" al clic derecho", Checked = true };
        var desktop = new CheckBox { Left = 16, Top = 92, Width = 408, Text = "Crear acceso directo en el escritorio", Checked = true };
        var open = new CheckBox { Left = 16, Top = 116, Width = 408, Text = "Abrir PlayTV al terminar", Checked = true };
        var install = new Button { Left = 236, Top = 152, Width = 90, Height = 28, Text = action, DialogResult = DialogResult.OK };
        var cancel = new Button { Left = 334, Top = 152, Width = 90, Height = 28, Text = "Cancelar", DialogResult = DialogResult.Cancel };
        form.Controls.AddRange(new Control[] { text, menu, desktop, open, install, cancel });
        form.AcceptButton = install;
        form.CancelButton = cancel;
        if (form.ShowDialog() != DialogResult.OK) return;

        while (Process.GetProcessesByName("PlayTV").Length > 0)
            if (MessageBox.Show("PlayTV está abierto. Ciérralo y pulsa Reintentar.", "PlayTV",
                    MessageBoxButtons.RetryCancel, MessageBoxIcon.Information) != DialogResult.Retry) return;

        Cursor.Current = Cursors.WaitCursor;
        Extract(payload, folder);
        Shortcut(StartMenuLink, exe);
        if (desktop.Checked) Shortcut(DesktopLink, exe);

        using (var classes = Registry.CurrentUser.CreateSubKey(@"Software\Classes"))
        {
            var keys = Register(classes, exe, menu.Checked);
            WriteRemovalFile(Path.Combine(folder, "quitar-menu.reg"), keys);
        }
        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); // que el Explorador refresque iconos y menús

        if (open.Checked) Process.Start(exe);
        else MessageBox.Show("PlayTV " + Version + " quedó listo. Lo encuentras en el menú Inicio.", "PlayTV");
    }

    // Aparece en "Abrir con" y en el clic derecho sin quitarle los tipos de
    // archivo a otro reproductor. Devuelve las claves creadas.
    static List<string> Register(RegistryKey classes, string exe, bool contextMenu)
    {
        string command = "\"" + exe + "\" \"%1\"";
        string icon = "\"" + exe + "\",0";
        var keys = new List<string>();

        const string app = @"Applications\PlayTV.exe";
        keys.Add(app);
        using (var key = classes.CreateSubKey(app)) key.SetValue("FriendlyAppName", "PlayTV");
        using (var key = classes.CreateSubKey(app + @"\shell\open\command")) key.SetValue("", command);
        using (var key = classes.CreateSubKey(app + @"\SupportedTypes"))
            foreach (var type in Types) key.SetValue(type, "");

        foreach (var type in Types)
        {
            string openWith = type + @"\OpenWithList\PlayTV.exe";
            keys.Add(openWith);
            classes.CreateSubKey(openWith).Dispose();

            if (!contextMenu) continue;
            string verb = @"SystemFileAssociations\" + type + @"\shell\PlayTV";
            keys.Add(verb);
            using (var key = classes.CreateSubKey(verb))
            {
                key.SetValue("MUIVerb", "Reproducir con PlayTV");
                key.SetValue("Icon", icon);
            }
            using (var key = classes.CreateSubKey(verb + @"\command")) key.SetValue("", command);
        }
        return keys;
    }

    // Archivo que, al abrirlo, borra del registro lo que añadió el instalador.
    static void WriteRemovalFile(string path, List<string> keys)
    {
        var text = new StringBuilder("Windows Registry Editor Version 5.00\r\n\r\n");
        foreach (var key in keys) text.Append("[-HKEY_CURRENT_USER\\Software\\Classes\\" + key + "]\r\n");
        File.WriteAllText(path, text.ToString(), Encoding.Unicode);
    }

    static void Shortcut(string link, string target)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        dynamic shortcut = shell.CreateShortcut(link);
        shortcut.TargetPath = target;
        shortcut.WorkingDirectory = Path.GetDirectoryName(target);
        shortcut.Save();
    }
}
