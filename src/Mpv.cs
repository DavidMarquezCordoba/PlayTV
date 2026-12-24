using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace PlayTV
{
    // Controla mpv.exe (el motor de vídeo) a través de su canal IPC en JSON.
    class Mpv : IDisposable
    {
        public event Action<string, object> PropertyChanged;
        public event Action<string> Message;
        public event Action FileLoaded;
        public event Action<string> LoadFailed;
        public event Action Exited;

        Process process;
        NamedPipeClientStream pipe;
        readonly object writeLock = new object();
        readonly Dictionary<int, TaskCompletionSource<object>> pending = new Dictionary<int, TaskCompletionSource<object>>();
        int nextId;
        string inputConf;

        const string Bindings =
            "SPACE script-message toggle-pause\n" +
            "MBTN_LEFT_DBL script-message fullscreen\n" +
            "f script-message fullscreen\n" +
            "F11 script-message fullscreen\n" +
            "ESC script-message exit-fullscreen\n" +
            "MBTN_LEFT script-message toggle-pause\n" +
            "LEFT repeatable script-message frame-back\n" +
            "RIGHT repeatable script-message frame-next\n" +
            "Ctrl+LEFT repeatable script-message back\n" +
            "Ctrl+RIGHT repeatable script-message forward\n" +
            "UP script-message volume-up\n" +
            "DOWN script-message volume-down\n" +
            "WHEEL_UP script-message volume-up\n" +
            "WHEEL_DOWN script-message volume-down\n" +
            "m script-message mute\n" +
            "o script-message open\n" +
            "PGUP script-message previous\n" +
            "PGDWN script-message next\n" +
            "j cycle sub\n" +
            "a cycle audio\n";

        public async Task Start(string exe, IntPtr window)
        {
            string name = "playtv-" + Process.GetCurrentProcess().Id;
            inputConf = Path.Combine(Path.GetTempPath(), name + ".conf");
            File.WriteAllText(inputConf, Bindings);

            var info = new ProcessStartInfo(exe);
            info.Arguments = string.Join(" ", new[] {
                "--wid=" + window.ToInt64(),
                "--no-config", "--idle=yes", "--keep-open=yes", "--force-window=yes",
                "--osc=no", "--no-terminal", "--hwdec=auto-safe",
                "--input-default-bindings=no",
                "--input-conf=\"" + inputConf + "\"",
                "--sub-auto=fuzzy", "--volume-max=130",
                "--input-ipc-server=\\\\.\\pipe\\" + name
            });
            info.UseShellExecute = false;
            process = Process.Start(info);
            process.EnableRaisingEvents = true;
            process.Exited += delegate { var h = Exited; if (h != null) h(); };

            pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            await Task.Run(() => pipe.Connect(10000));
            var reader = ReadLoop();

            foreach (var p in new[] { "time-pos", "duration", "pause", "volume", "mute", "path", "idle-active" })
                Command("observe_property", 1, p);
        }

        public void Command(params object[] args)
        {
            Send(new Dictionary<string, object> { { "command", args } });
        }

        public Task<object> Query(string property)
        {
            var source = new TaskCompletionSource<object>();
            int id = Interlocked.Increment(ref nextId);
            lock (pending) pending[id] = source;
            Send(new Dictionary<string, object> {
                { "command", new object[] { "get_property", property } },
                { "request_id", id }
            });
            return source.Task;
        }

        void Send(object message)
        {
            if (pipe == null || !pipe.IsConnected) return;
            byte[] bytes = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(message) + "\n");
            try { lock (writeLock) pipe.Write(bytes, 0, bytes.Length); }
            catch (IOException) { }
        }

        async Task ReadLoop()
        {
            var buffer = new byte[8192];
            var line = new MemoryStream();
            try
            {
                while (true)
                {
                    int read = await pipe.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
                    if (read == 0) break;
                    for (int i = 0; i < read; i++)
                    {
                        if (buffer[i] != '\n') { line.WriteByte(buffer[i]); continue; }
                        Handle(Encoding.UTF8.GetString(line.ToArray()));
                        line.SetLength(0);
                    }
                }
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
        }

        void Handle(string json)
        {
            var data = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(json) as Dictionary<string, object>;
            if (data == null) return;
            object value;

            if (data.ContainsKey("request_id") && data.ContainsKey("error"))
            {
                int id = Convert.ToInt32(data["request_id"]);
                TaskCompletionSource<object> source;
                lock (pending)
                {
                    if (!pending.TryGetValue(id, out source)) return;
                    pending.Remove(id);
                }
                data.TryGetValue("data", out value);
                source.TrySetResult(value);
                return;
            }

            if (!data.ContainsKey("event")) return;
            switch ((string)data["event"])
            {
                case "property-change":
                    data.TryGetValue("data", out value);
                    var changed = PropertyChanged;
                    if (changed != null) changed((string)data["name"], value);
                    break;
                case "client-message":
                    var args = data["args"] as object[];
                    var message = Message;
                    if (args != null && args.Length > 0 && message != null) message((string)args[0]);
                    break;
                case "file-loaded":
                    var loaded = FileLoaded;
                    if (loaded != null) loaded();
                    break;
                case "end-file":
                    var failed = LoadFailed;
                    if (failed != null && data.TryGetValue("reason", out value) && (string)value == "error")
                        failed(data.ContainsKey("file_error") ? (string)data["file_error"] : "error");
                    break;
            }
        }

        public void Dispose()
        {
            Exited = null;
            Command("quit");
            if (process != null && !process.WaitForExit(2000)) process.Kill();
            if (pipe != null) pipe.Dispose();
            if (inputConf != null) try { File.Delete(inputConf); } catch (IOException) { }
        }
    }
}
