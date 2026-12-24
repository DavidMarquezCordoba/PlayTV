using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: AssemblyTitle("PlayTV")]
[assembly: AssemblyProduct("PlayTV")]
[assembly: AssemblyVersion("1.5.0.0")]

namespace PlayTV
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new PlayerForm(args));
        }
    }

    // Barra deslizante plana (la de Windows no permite tema oscuro).
    class Slider : Control
    {
        double value, maximum = 1;
        bool dragging;
        public event Action<double> Committed;

        public Slider()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            SetStyle(ControlStyles.Selectable, false);
            Cursor = Cursors.Hand;
        }

        public double Maximum { get { return maximum; } set { maximum = Math.Max(value, 0.001); Invalidate(); } }

        public double Value
        {
            get { return value; }
            set { if (!dragging) { this.value = Math.Max(0, Math.Min(value, maximum)); Invalidate(); } }
        }

        public bool Dragging { get { return dragging; } }

        void Drag(int x)
        {
            int pad = Height / 3;
            value = Math.Max(0, Math.Min(1.0, (x - pad) / (double)Math.Max(1, Width - 2 * pad))) * maximum;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { dragging = true; Drag(e.X); } }
        protected override void OnMouseMove(MouseEventArgs e) { if (dragging) Drag(e.X); }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (!dragging) return;
            dragging = false;
            if (Committed != null) Committed(value);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            int pad = Height / 3, width = Width - 2 * pad, line = Math.Max(3, Height / 5), y = (Height - line) / 2;
            int filled = (int)(width * value / maximum);
            using (var back = new SolidBrush(Color.FromArgb(70, 70, 78))) e.Graphics.FillRectangle(back, pad, y, width, line);
            using (var front = new SolidBrush(Color.FromArgb(76, 160, 255)))
            {
                e.Graphics.FillRectangle(front, pad, y, filled, line);
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                int knob = Height * 3 / 5;
                e.Graphics.FillEllipse(front, pad + filled - knob / 2, (Height - knob) / 2, knob, knob);
            }
        }
    }

    class FlatButton : Button
    {
        public FlatButton()
        {
            SetStyle(ControlStyles.Selectable, false);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            FlatAppearance.MouseOverBackColor = Color.FromArgb(52, 52, 60);
            ForeColor = Color.Gainsboro;
            TabStop = false;
        }
    }

    class PlayerForm : Form
    {
        static readonly string[] MediaExtensions = {
            ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm", ".ts", ".m2ts", ".mts", ".mpg", ".mpeg", ".vob", ".m4v", ".3gp", ".ogv", ".rmvb", ".divx",
            ".mp3", ".flac", ".wav", ".aac", ".m4a", ".ogg", ".opus", ".wma", ".ac3", ".dts", ".mka", ".ape" };

        readonly Mpv mpv = new Mpv();
        readonly Panel video = new Panel();
        readonly Label overlay = new Label();
        readonly Panel bar = new Panel();
        readonly Slider seek = new Slider();
        readonly Slider volume = new Slider();
        readonly Label time = new Label();
        readonly Label title = new Label();
        readonly ToolTip tips = new ToolTip();
        readonly Timer poll = new Timer { Interval = 1000 };
        FlatButton play, mute, cast, full;

        readonly string[] arguments;
        string current;
        double position, localDuration;
        bool paused, muted, idle = true;
        double localVolume = 100;

        // Estado del envío a la tele
        Renderer tv;
        MediaServer server;
        CastPlan plan;
        MediaInfo info;
        double offset, tvPosition;
        string tvState = "";
        bool tvStarted, tvBusy;
        int stoppedCount;
        double pendingSeek;
        List<Renderer> renderers = new List<Renderer>();

        FormBorderStyle previousBorder;
        FormWindowState previousState;
        bool fullscreen;

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        public PlayerForm(string[] args)
        {
            arguments = args;
            Text = "PlayTV";
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            ClientSize = new Size(960, 600);
            MinimumSize = new Size(640, 360);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(24, 24, 28);
            ForeColor = Color.Gainsboro;
            Font = new Font("Segoe UI", 9f);
            AllowDrop = true;
            BuildControls();

            DragEnter += (s, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
            DragDrop += (s, e) => { var files = e.Data.GetData(DataFormats.FileDrop) as string[]; if (files != null) Open(files[0]); };
            Shown += async (s, e) => await StartEngine();
            FormClosing += (s, e) => { StopCasting(); mpv.Dispose(); };
            poll.Tick += async (s, e) => await PollTv();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int dark = 1;
            DwmSetWindowAttribute(Handle, 20, ref dark, 4);
        }

        // ---------- Interfaz ----------

        void BuildControls()
        {
            video.Dock = DockStyle.Fill;
            video.BackColor = Color.Black;
            overlay.Dock = DockStyle.Fill;
            overlay.BackColor = Color.Black;
            overlay.TextAlign = ContentAlignment.MiddleCenter;
            overlay.Font = new Font("Segoe UI", 14f);
            overlay.Text = "Arrastra un vídeo aquí\no pulsa O para abrir";

            overlay.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) TogglePause(); };

            bar.Dock = DockStyle.Bottom;
            bar.Size = new Size(960, 88); // antes de anclar controles a la derecha
            seek.SetBounds(8, 4, 944, 22);
            seek.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            seek.Committed += SeekTo;
            bar.Controls.Add(seek);

            int x = 8;
            AddButton(ref x, "\uE8E5", "Abrir archivo (O)", () => Browse());
            AddButton(ref x, "\uE892", "Anterior (Re Pág)", () => Step(-1));
            play = AddButton(ref x, "\uE768", "Reproducir / pausa (Espacio)", () => TogglePause());
            AddButton(ref x, "\uE71A", "Detener", () => StopAll());
            AddButton(ref x, "\uE893", "Siguiente (Av Pág)", () => Step(1));
            time.SetBounds(x + 8, 40, 150, 24);
            time.AutoSize = false;
            bar.Controls.Add(time);

            title.SetBounds(8, 68, 700, 18);
            title.AutoEllipsis = true;
            title.UseMnemonic = false;
            title.ForeColor = Color.Gray;
            title.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            bar.Controls.Add(title);

            var credit = new LinkLabel { Text = "Desarrollado por @davidcormavideo", TextAlign = ContentAlignment.TopRight, ForeColor = Color.Gray, UseMnemonic = false, TabStop = false };
            credit.LinkArea = new LinkArea(credit.Text.IndexOf('@'), credit.Text.Length - credit.Text.IndexOf('@'));
            credit.LinkColor = Color.FromArgb(110, 170, 255);
            credit.ActiveLinkColor = Color.White;
            credit.LinkBehavior = LinkBehavior.HoverUnderline;
            credit.LinkClicked += (s, e) =>
            {
                try { System.Diagnostics.Process.Start("https://www.instagram.com/davidcormavideo/"); }
                catch (Exception ex) { MessageBox.Show(this, "No se pudo abrir el navegador: " + ex.Message, "PlayTV"); }
            };
            credit.SetBounds(724, 68, 228, 18);
            credit.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            bar.Controls.Add(credit);

            int right = 952;
            cast = AddRightButton(ref right, "\uE7F4  Enviar a TV", "Enviar a un televisor de tu red", 140, async () => await ShowCastMenu());
            cast.Font = new Font("Segoe MDL2 Assets", 10f);
            cast.BackColor = Color.FromArgb(40, 96, 170);
            cast.FlatAppearance.MouseOverBackColor = Color.FromArgb(52, 120, 210);
            full = AddRightButton(ref right, "\uE740", "Pantalla completa (F)", 40, () => ToggleFullscreen());
            AddRightButton(ref right, "\uE7F0", "Subtítulos (J)", 40, () => ShowTrackMenu("sub"));
            AddRightButton(ref right, "\uE8D6", "Pista de audio (A)", 40, () => ShowTrackMenu("audio"));

            volume.SetBounds(right - 108, 41, 100, 22);
            volume.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            volume.Maximum = 100;
            volume.Value = 100;
            volume.Committed += v => SetVolume(v);
            bar.Controls.Add(volume);
            right -= 108;
            mute = AddRightButton(ref right, "\uE767", "Silenciar (M)", 40, () => mpv.Command("cycle", "mute"));

            Controls.Add(overlay);
            Controls.Add(video);
            Controls.Add(bar);
            overlay.BringToFront();
            UpdateTime();
        }

        FlatButton Button(string text, string tip, Action action)
        {
            var button = new FlatButton { Text = text, Font = new Font("Segoe MDL2 Assets", 11f), UseMnemonic = false };
            button.Click += (s, e) => action();
            tips.SetToolTip(button, tip);
            bar.Controls.Add(button);
            return button;
        }

        FlatButton AddButton(ref int x, string text, string tip, Action action)
        {
            var button = Button(text, tip, action);
            button.SetBounds(x, 34, 40, 34);
            x += 42;
            return button;
        }

        FlatButton AddRightButton(ref int right, string text, string tip, int width, Action action)
        {
            var button = Button(text, tip, action);
            right -= width;
            button.SetBounds(right, 34, width, 34);
            button.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            right -= 2;
            return button;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keys)
        {
            switch (keys)
            {
                case Keys.Space: TogglePause(); return true;
                case Keys.F: case Keys.F11: ToggleFullscreen(); return true;
                case Keys.Escape: if (fullscreen) ToggleFullscreen(); return true;
                case Keys.Left: FrameStep(-1); return true;
                case Keys.Right: FrameStep(1); return true;
                case Keys.Control | Keys.Left: SeekTo(Position - 5); return true;
                case Keys.Control | Keys.Right: SeekTo(Position + 5); return true;
                case Keys.Up: SetVolume(volume.Value + 5); return true;
                case Keys.Down: SetVolume(volume.Value - 5); return true;
                case Keys.M: mpv.Command("cycle", "mute"); return true;
                case Keys.O: Browse(); return true;
                case Keys.PageUp: Step(-1); return true;
                case Keys.PageDown: Step(1); return true;
                case Keys.J: mpv.Command("cycle", "sub"); return true;
                case Keys.A: mpv.Command("cycle", "audio"); return true;
            }
            return base.ProcessCmdKey(ref msg, keys);
        }

        // Un fotograma adelante o atrás (deja el vídeo en pausa). La tele no sabe
        // hacerlo, así que mientras se envía las flechas saltan 5 segundos.
        void FrameStep(int direction)
        {
            if (tv != null) SeekTo(Position + 5 * direction);
            else if (!idle) mpv.Command(direction > 0 ? "frame-step" : "frame-back-step");
        }

        void ToggleFullscreen()
        {
            fullscreen = !fullscreen;
            if (fullscreen)
            {
                previousBorder = FormBorderStyle;
                previousState = WindowState;
                WindowState = FormWindowState.Normal;
                FormBorderStyle = FormBorderStyle.None;
                Bounds = Screen.FromControl(this).Bounds;
            }
            else
            {
                FormBorderStyle = previousBorder;
                WindowState = previousState;
            }
            bar.Visible = !fullscreen;
            full.Text = fullscreen ? "\uE73F" : "\uE740";
        }

        double Position { get { return tv != null ? tvPosition : position; } }
        double duration { get { return tv != null ? info.Duration : localDuration; } }
        bool SharingScreen { get { return tv != null && info.IsScreen; } }

        void UpdateTime()
        {
            seek.Maximum = duration;
            seek.Value = Position;
            time.Text = Renderer.Format(seek.Dragging ? seek.Value : Position) + " / " + Renderer.Format(duration);
            bool playing = tv != null ? tvState == "PLAYING" || tvState == "TRANSITIONING" : !paused && !idle;
            play.Text = playing ? "\uE769" : "\uE768";
        }

        void UpdateOverlay()
        {
            if (SharingScreen)
                overlay.Text = "Duplicando tu pantalla en " + tv.Name + (info.AudioCodec != null ? " (con sonido)" : " (sin sonido)") + "\n\nLa tele la muestra con unos segundos de retraso.\nPara terminar: botón Detener.";
            else if (tv != null)
                overlay.Text = "Reproduciendo en " + tv.Name + "\n" + Path.GetFileName(current) +
                               (plan == null || plan.Direct ? "" :
                                   plan.CopyVideo && plan.CopyAudio ? "\n\n(envío continuo para evitar cortes: salta con la barra del PC)"
                                   : "\n\n(convirtiendo sobre la marcha: usa la barra del PC para saltar)");
            else
                overlay.Text = "Arrastra un vídeo aquí\no pulsa O para abrir";
            overlay.Visible = tv != null || idle;
        }

        // ---------- Motor ----------

        static string Tool(string name)
        {
            string home = AppDomain.CurrentDomain.BaseDirectory;
            var folders = new[] { Path.Combine(home, "bin"), home }
                .Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'));
            foreach (var folder in folders)
            {
                if (folder.Trim().Length == 0 || folder.IndexOfAny(Path.GetInvalidPathChars()) >= 0) continue;
                string candidate = Path.Combine(folder.Trim(), name);
                if (File.Exists(candidate)) return candidate;
            }
            return null;
        }

        async Task StartEngine()
        {
            string exe = Tool("mpv.exe");
            if (exe == null)
            {
                Error("No encuentro el motor de vídeo (bin\\mpv.exe).\nEjecuta obtener-motor.ps1 y vuelve a abrir la aplicación.");
                Close();
                return;
            }
            mpv.PropertyChanged += (name, value) => OnUi(() => Changed(name, value));
            mpv.Message += message => OnUi(() => Command(message));
            mpv.FileLoaded += () => OnUi(async () => await Loaded());
            mpv.LoadFailed += reason => OnUi(() => Error("No se pudo abrir el archivo (" + reason + ")."));
            mpv.Exited += () => OnUi(() => Close());
            try { await mpv.Start(exe, video.Handle); }
            catch (Exception error) { Error("No se pudo iniciar el motor de vídeo: " + error.Message); Close(); return; }
            var file = arguments.FirstOrDefault(File.Exists);
            if (file != null) Open(file);
        }

        void OnUi(Action action)
        {
            if (IsHandleCreated && !IsDisposed) try { BeginInvoke(action); } catch (InvalidOperationException) { }
        }

        void Changed(string name, object value)
        {
            switch (name)
            {
                case "time-pos": position = value == null ? 0 : Convert.ToDouble(value); break;
                case "duration": localDuration = value == null ? 0 : Convert.ToDouble(value); break;
                case "pause": paused = value != null && (bool)value; break;
                case "volume": if (value != null) { localVolume = Convert.ToDouble(value); if (tv == null) volume.Value = localVolume; } break;
                case "mute": muted = value != null && (bool)value; mute.Text = muted ? "\uE74F" : "\uE767"; break;
                case "idle-active": idle = value != null && (bool)value; UpdateOverlay(); break;
                case "path":
                    var path = value as string;
                    if (path == null) break;
                    current = path;
                    title.Text = Path.GetFileName(path);
                    Text = Path.GetFileName(path) + " - PlayTV";
                    break;
            }
            UpdateTime();
        }

        void Command(string message)
        {
            switch (message)
            {
                case "toggle-pause": TogglePause(); break;
                case "fullscreen": ToggleFullscreen(); break;
                case "exit-fullscreen": if (fullscreen) ToggleFullscreen(); break;
                case "frame-back": FrameStep(-1); break;
                case "frame-next": FrameStep(1); break;
                case "back": SeekTo(Position - 5); break;
                case "forward": SeekTo(Position + 5); break;
                case "volume-up": SetVolume(volume.Value + 5); break;
                case "volume-down": SetVolume(volume.Value - 5); break;
                case "mute": mpv.Command("cycle", "mute"); break;
                case "open": Browse(); break;
                case "previous": Step(-1); break;
                case "next": Step(1); break;
            }
        }

        void Browse()
        {
            using (var dialog = new OpenFileDialog())
            {
                dialog.Filter = "Vídeo y audio|" + string.Join(";", MediaExtensions.Select(e => "*" + e)) + "|Todos los archivos|*.*";
                if (dialog.ShowDialog(this) == DialogResult.OK) Open(dialog.FileName);
            }
        }

        void Open(string path)
        {
            mpv.Command("set_property", "pause", tv != null && !SharingScreen);
            mpv.Command("loadfile", path);
        }

        void Step(int direction)
        {
            if (current == null || !File.Exists(current)) return;
            var files = Directory.GetFiles(Path.GetDirectoryName(Path.GetFullPath(current)))
                .Where(f => MediaExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
                .OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase).ToList();
            int index = files.FindIndex(f => string.Equals(f, Path.GetFullPath(current), StringComparison.OrdinalIgnoreCase)) + direction;
            if (index >= 0 && index < files.Count) Open(files[index]);
        }

        async Task Loaded()
        {
            // Un archivo soltado sobre el vídeo lo abre mpv directamente: también pasa por aquí.
            if (tv == null || SharingScreen) return;
            mpv.Command("set_property", "pause", true);
            await StartCasting(tv, 0);
        }

        void TogglePause()
        {
            if (tv == null)
            {
                if (idle) Browse();
                else mpv.Command("cycle", "pause");
                return;
            }
            if (SharingScreen) return;
            var target = tv;
            bool playing = tvState == "PLAYING";
            tvState = playing ? "PAUSED_PLAYBACK" : "PLAYING";
            UpdateTime();
            RunOnTv(() => { if (playing) target.Pause(); else target.Play(); });
        }

        async void SeekTo(double seconds)
        {
            if (SharingScreen) return;
            seconds = Math.Max(0, duration > 0 ? Math.Min(seconds, duration - 1) : seconds);
            if (tv == null) { mpv.Command("seek", seconds, "absolute"); return; }
            var target = tv;
            tvPosition = seconds;
            UpdateTime();
            if (plan.Direct) RunOnTv(() => target.Seek(seconds));
            else if (!tvBusy) await StartCasting(target, seconds); // la conversión se reinicia en el punto pedido
        }

        void SetVolume(double value)
        {
            value = Math.Max(0, Math.Min(100, value));
            volume.Value = value;
            if (tv == null) { mpv.Command("set_property", "volume", value); return; }
            var target = tv;
            RunOnTv(() => target.SetVolume((int)value));
        }

        void StopAll()
        {
            if (tv != null) StopCasting();
            mpv.Command("stop");
            current = null;
            position = localDuration = 0;
            title.Text = "";
            Text = "PlayTV";
            UpdateTime();
        }

        async void RunOnTv(Action action)
        {
            try { await Task.Run(action); }
            catch (Exception error) { title.Text = error.Message; }
        }

        // ---------- Pistas ----------

        async void ShowTrackMenu(string type)
        {
            if (idle) return;
            var tracks = await mpv.Query("track-list") as object[];
            if (tracks == null) return;
            var menu = new ContextMenuStrip();
            if (type == "sub")
            {
                menu.Items.Add("Sin subtítulos", null, (s, e) => mpv.Command("set_property", "sid", "no"));
                menu.Items.Add("Cargar archivo de subtítulos...", null, (s, e) =>
                {
                    using (var dialog = new OpenFileDialog { Filter = "Subtítulos|*.srt;*.ass;*.ssa;*.sub;*.vtt" })
                        if (dialog.ShowDialog(this) == DialogResult.OK) mpv.Command("sub-add", dialog.FileName);
                });
            }
            foreach (var track in tracks.Cast<Dictionary<string, object>>().Where(t => (string)t["type"] == type))
            {
                int id = Convert.ToInt32(track["id"]);
                string label = id + ". " + string.Join(" - ", new[] { "lang", "title", "codec" }.Where(track.ContainsKey).Select(k => (string)track[k]));
                var item = new ToolStripMenuItem(label.Replace("&", "&&")) { Checked = (bool)track["selected"] };
                item.Click += async (s, e) =>
                {
                    mpv.Command("set_property", type == "sub" ? "sid" : "aid", id);
                    if (tv != null && !SharingScreen && type == "audio") await StartCasting(tv, tvPosition);
                };
                menu.Items.Add(item);
            }
            menu.Show(Cursor.Position);
        }

        // ---------- Envío a la tele ----------

        async Task ShowCastMenu()
        {
            if (tv != null)
            {
                var active = new ContextMenuStrip();
                if (!SharingScreen)
                    active.Items.Add("Seguir viendo en el PC", null, (s, e) =>
                    {
                        double at = tvPosition;
                        StopCasting();
                        mpv.Command("seek", at, "absolute");
                        mpv.Command("set_property", "pause", false);
                    });
                active.Items.Add("Detener el envío a " + tv.Name.Replace("&", "&&"), null, (s, e) => StopCasting());
                active.Show(cast, new Point(cast.Width, 0), ToolStripDropDownDirection.AboveLeft);
                return;
            }
            if (renderers.Count == 0) await Search();

            var menu = new ContextMenuStrip();
            foreach (var renderer in renderers)
            {
                var chosen = renderer;
                var name = chosen.Name.Replace("&", "&&");
                var send = menu.Items.Add("Enviar este vídeo a " + name, null, async (s, e) => await StartCasting(chosen, position));
                send.Enabled = current != null;
                menu.Items.Add("Duplicar mi pantalla en " + name + " (sin sonido)", null, async (s, e) => await StartCasting(chosen, 0, true));
                // Capturar el sonido del PC es opcional: en algún equipo ha dejado el audio de Windows sin funcionar.
                menu.Items.Add("Duplicar CON sonido en " + name + " (puede fallar el audio del PC)", null, async (s, e) => await StartCasting(chosen, 0, true, true));
            }
            if (renderers.Count == 0) menu.Items.Add("No encontré ninguna tele (¿está encendida?)").Enabled = false;
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Buscar de nuevo", null, async (s, e) => { renderers.Clear(); await ShowCastMenu(); });
            menu.Items.Add("Escribir la IP de la tele...", null, async (s, e) => await AskIp());
            // La duplicación nativa de Windows (Miracast) necesita Wi-Fi.
            if (NetworkInterface.GetAllNetworkInterfaces().Any(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211))
                menu.Items.Add("Pantalla inalámbrica de Windows (Win+K)", null, (s, e) => Process.Start("ms-settings-connectabledevices:devicecast"));
            menu.Show(cast, new Point(cast.Width, 0), ToolStripDropDownDirection.AboveLeft);
        }

        async Task Search()
        {
            cast.Enabled = false;
            var before = title.Text;
            title.Text = "Buscando televisores en tu red...";
            try
            {
                renderers = await Task.Run(() => Renderer.Discover(3000));
                title.Text = before;
            }
            catch (Exception error) { title.Text = error.Message; }
            cast.Enabled = true;
        }

        async Task AskIp()
        {
            var box = new TextBox { Left = 12, Top = 36, Width = 256 };
            var ok = new Button { Text = "Conectar", Left = 178, Top = 70, Width = 90, DialogResult = DialogResult.OK };
            using (var dialog = new Form { Text = "IP de la tele", ClientSize = new Size(280, 108), FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent, MaximizeBox = false, MinimizeBox = false, AcceptButton = ok })
            {
                dialog.Controls.Add(new Label { Text = "En la tele: Ajustes > General > Red", Left = 12, Top = 12, AutoSize = true });
                dialog.Controls.Add(box);
                dialog.Controls.Add(ok);
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
            }
            System.Net.IPAddress address;
            if (!System.Net.IPAddress.TryParse(box.Text.Trim(), out address)) { Error("Esa IP no es válida."); return; }
            var found = await Task.Run(() => Renderer.FromIp(address.ToString()));
            if (found == null) { Error("No hay ninguna tele compatible en esa IP."); return; }
            renderers.Add(found);
            await ShowCastMenu();
        }
        async Task<MediaInfo> ReadInfo()
        {
            var media = new MediaInfo { Path = Path.GetFullPath(current) };
            var total = await mpv.Query("duration");
            media.Duration = total == null ? 0 : Convert.ToDouble(total);
            var tracks = (await mpv.Query("track-list") as object[] ?? new object[0]).Cast<Dictionary<string, object>>().ToList();

            var picture = tracks.FirstOrDefault(t => (string)t["type"] == "video" && !Flag(t, "albumart") && !Flag(t, "image"));
            if (picture != null)
            {
                media.VideoCodec = Text_(picture, "codec");
                media.Height = picture.ContainsKey("demux-h") ? Convert.ToInt32(picture["demux-h"]) : 0;
                var format = (await mpv.Query("video-params/pixelformat") as string ?? "") + " " +
                             (await mpv.Query("video-params/hw-pixelformat") as string ?? "") + " " + Text_(picture, "codec-profile");
                media.TenBit = format.Contains("p10") || format.Contains("p010") || format.Contains("High 10");
            }

            var sounds = tracks.Where(t => (string)t["type"] == "audio" && !Flag(t, "external")).ToList();
            if (sounds.Count > 0)
            {
                media.AudioIndex = Math.Max(0, sounds.FindIndex(t => Flag(t, "selected")));
                media.AudioCodec = Text_(sounds[media.AudioIndex], "codec");
            }
            return media;
        }

        static bool Flag(Dictionary<string, object> track, string key) { return track.ContainsKey(key) && (bool)track[key]; }
        static string Text_(Dictionary<string, object> track, string key) { return track.ContainsKey(key) ? (string)track[key] : ""; }

        async Task StartCasting(Renderer target, double start, bool screen = false, bool sound = false)
        {
            if (tvBusy || (!screen && current == null)) return;
            if (!screen && !File.Exists(current)) { Error("Solo se pueden enviar a la tele archivos de tu PC o de tu red."); return; }
            tvBusy = true;
            cast.Enabled = false;
            poll.Stop();
            title.Text = "Conectando con " + target.Name + "...";
            string failure = null;
            try
            {
                var media = screen
                    ? new MediaInfo { Path = "Pantalla del PC", VideoCodec = "screen", AudioCodec = sound ? "pcm_s16le" : null, Screen = Screen.FromControl(this).Bounds }
                    : await ReadInfo();
                var next = screen ? new CastPlan() : CastPlan.For(media);
                string ffmpeg = Tool("ffmpeg.exe");
                if (!next.Direct && ffmpeg == null)
                    throw new IOException("Para esto hace falta bin\\ffmpeg.exe.\nEjecuta obtener-motor.ps1.");

                if (server != null) server.Dispose();
                server = new MediaServer(media, next, next.Direct ? 0 : start, ffmpeg, target.Ip);
                offset = next.Direct ? 0 : start;
                pendingSeek = next.Direct && start > 5 ? start : 0;

                if (!screen) mpv.Command("set_property", "pause", true);
                var uri = server.Url;
                var metadata = server.Metadata;
                int level = await Task.Run(() =>
                {
                    try { target.Stop(); } catch (IOException) { } // no había nada sonando
                    target.SetUri(uri, metadata);
                    target.Play();
                    try { return target.Volume(); } catch (IOException) { return -1; }
                });

                info = media;
                plan = next;
                tv = target;
                tvPosition = start;
                tvState = "TRANSITIONING";
                tvStarted = false;
                stoppedCount = 0;
                if (level >= 0) volume.Value = level;
                title.Text = screen ? "Pantalla del PC" : Path.GetFileName(current);
                poll.Start();
            }
            catch (Exception error) { failure = error.Message; }
            tvBusy = false;
            cast.Enabled = true;
            if (failure != null) { StopCasting(); title.Text = Path.GetFileName(current) ?? ""; Error(failure); }
            UpdateOverlay();
            UpdateTime();
        }

        async Task PollTv()
        {
            if (tv == null || tvBusy) return;
            var target = tv;
            poll.Stop();
            string state = null;
            double at = 0;
            try
            {
                await Task.Run(() => { state = target.State(); at = target.Position(); });
            }
            catch (Exception error) { title.Text = "Sin respuesta de la tele: " + error.Message; }
            if (tv != target || tvBusy) return;

            if (state != null)
            {
                tvState = state;
                if (state == "PLAYING")
                {
                    tvStarted = true;
                    if (pendingSeek > 0)
                    {
                        double to = pendingSeek;
                        pendingSeek = 0;
                        RunOnTv(() => target.Seek(to));
                        at = to;
                    }
                }
                if ((state == "PLAYING" || state == "PAUSED_PLAYBACK") && pendingSeek == 0) tvPosition = offset + at;
                stoppedCount = state == "STOPPED" || state == "NO_MEDIA_PRESENT" ? stoppedCount + 1 : 0;
                // La película terminó o se cerró desde el mando de la tele.
                if (tvStarted && stoppedCount >= 3)
                {
                    if (!SharingScreen) mpv.Command("seek", tvPosition, "absolute");
                    StopCasting();
                    return;
                }
            }
            UpdateTime();
            poll.Start();
        }

        void StopCasting()
        {
            poll.Stop();
            var target = tv;
            tv = null;
            if (target != null)
            {
                // Se espera un poco para que la orden llegue también al cerrar la aplicación.
                Task.Run(() => { try { target.Stop(); } catch (Exception) { } }).Wait(1500);
                volume.Value = localVolume;
            }
            if (server != null) { server.Dispose(); server = null; }
            UpdateOverlay();
            UpdateTime();
        }

        void Error(string message)
        {
            MessageBox.Show(this, message, "PlayTV", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
