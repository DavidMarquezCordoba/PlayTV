using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security;
using System.Text;
using System.Threading;

namespace PlayTV
{
    class MediaInfo
    {
        public string Path;
        public double Duration;
        public string VideoCodec;   // null si es solo audio
        public bool TenBit;
        public int Height;
        public string AudioCodec;   // null si no tiene audio
        public int AudioIndex;      // pista de audio elegida, empezando en 0
        public Rectangle Screen;    // solo al duplicar pantalla

        public bool IsScreen { get { return !Screen.IsEmpty; } }
    }

    // Decide si la tele puede reproducir el archivo tal cual o hay que convertirlo.
    class CastPlan
    {
        public bool Direct;
        public bool CopyVideo;
        public bool CopyAudio;

        static readonly string[] Containers = { ".mp4", ".m4v", ".mkv", ".avi", ".mov", ".ts", ".m2ts", ".webm", ".wmv", ".mpg", ".mpeg", ".mp3", ".m4a", ".flac", ".wav", ".aac", ".ogg", ".wma" };
        // Las Samsung desde 2018 no reproducen DTS ni TrueHD.
        static readonly string[] Audio = { "aac", "ac3", "eac3", "mp3", "mp2", "flac", "opus", "vorbis", "wmav2" };
        static readonly string[] Video = { "h264", "hevc", "vp9", "mpeg2video", "mpeg1video", "mpeg4", "msmpeg4v3", "vc1", "wmv3" };

        public static CastPlan For(MediaInfo media)
        {
            bool videoOk = media.VideoCodec == null ||
                (Video.Contains(media.VideoCodec) && !(media.VideoCodec == "h264" && media.TenBit) && media.Height <= 2160);
            bool audioOk = media.AudioCodec == null || Audio.Contains(media.AudioCodec) || media.AudioCodec.StartsWith("pcm_");
            bool containerOk = Containers.Contains(System.IO.Path.GetExtension(media.Path).ToLowerInvariant());

            var plan = new CastPlan();
            plan.Direct = videoOk && audioOk && containerOk;
            // Al convertir se usa MPEG-TS, que solo admite copiar estos códecs de vídeo.
            plan.CopyVideo = videoOk && (media.VideoCodec == "h264" || media.VideoCodec == "hevc" || media.VideoCodec == "mpeg2video");
            plan.CopyAudio = media.AudioCodec == "aac" || media.AudioCodec == "ac3" || media.AudioCodec == "eac3" || media.AudioCodec == "mp3";

            // Las Samsung piden los MP4 de mucho caudal en cientos de trozos, cada uno
            // con su conexión, y se cortan. Se envían como flujo continuo, sin recodificar.
            if (plan.Direct && plan.CopyVideo && (plan.CopyAudio || media.AudioCodec == null) && HeavyMp4(media))
                plan.Direct = false;
            return plan;
        }

        static bool HeavyMp4(MediaInfo media)
        {
            string extension = System.IO.Path.GetExtension(media.Path).ToLowerInvariant();
            if (extension != ".mp4" && extension != ".m4v" && extension != ".mov") return false;
            if (media.Duration <= 0 || !File.Exists(media.Path)) return false;
            if (File.Exists(System.IO.Path.ChangeExtension(media.Path, ".srt"))) return false; // los subtítulos aparte solo van en envío directo
            return new FileInfo(media.Path).Length * 8 / media.Duration > 15000000;
        }

        const string Downscale = "-vf \"scale='min(1920,iw)':'min(1080,ih)':force_original_aspect_ratio=decrease:force_divisible_by=2\" ";

        static string ScreenArguments(Rectangle area, bool sound)
        {
            return "-hide_banner -loglevel error " +
                   "-f gdigrab -framerate 25 -offset_x " + area.X + " -offset_y " + area.Y +
                   " -video_size " + area.Width + "x" + area.Height + " -i desktop " +
                   (sound ? "-f s16le -ar 48000 -ac 2 -i pipe:0 -map 0:v -map 1:a -c:a ac3 -b:a 192k " : "-map 0:v ") +
                   "-c:v libx264 -preset ultrafast -tune zerolatency -fps_mode cfr -r 25 -g 25 -b:v 8M -maxrate 10M -bufsize 5M -pix_fmt yuv420p " +
                   Downscale + "-flush_packets 1 -f mpegts pipe:1";
        }

        public string FfmpegArguments(MediaInfo media, double start)
        {
            if (media.IsScreen) return ScreenArguments(media.Screen, media.AudioCodec != null);
            var args = new StringBuilder("-hide_banner -loglevel error -nostdin ");
            if (start > 0) args.Append("-ss " + start.ToString("0.###", CultureInfo.InvariantCulture) + " ");
            args.Append("-i \"" + media.Path + "\" ");
            if (media.VideoCodec != null)
            {
                args.Append("-map 0:V:0 ");
                if (CopyVideo) args.Append("-c:v copy ");
                else args.Append("-c:v libx264 -preset veryfast -crf 20 -maxrate 20M -bufsize 40M -pix_fmt yuv420p " + Downscale);
            }
            if (media.AudioCodec != null)
            {
                args.Append("-map 0:a:" + media.AudioIndex + " ");
                args.Append(CopyAudio ? "-c:a copy " : "-c:a ac3 -b:a 448k -ac " + "2 ");
            }
            args.Append("-sn -f mpegts pipe:1");
            return args.ToString();
        }
    }

    // Servidor HTTP mínimo: solo entrega el archivo que se está enviando, solo a
    // la tele elegida y solo mientras dura el envío.
    class MediaServer : IDisposable
    {
        readonly TcpListener listener;
        readonly IPAddress allowed;
        readonly MediaInfo media;
        readonly CastPlan plan;
        readonly double start;
        readonly string ffmpeg;
        readonly string subtitle;
        readonly string token = Guid.NewGuid().ToString("N");
        readonly List<Process> converters = new List<Process>();
        readonly List<TcpClient> clients = new List<TcpClient>();
        volatile bool closed;

        public string Url;
        public string SubtitleUrl;
        public string Metadata;

        public MediaServer(MediaInfo media, CastPlan plan, double start, string ffmpeg, string tvIp)
        {
            this.media = media;
            this.plan = plan;
            this.start = start;
            this.ffmpeg = ffmpeg;
            allowed = IPAddress.Parse(tvIp);

            string srt = System.IO.Path.ChangeExtension(media.Path, ".srt");
            if (plan.Direct && media.VideoCodec != null && File.Exists(srt)) subtitle = srt;

            string local;
            using (var probe = new UdpClient())
            {
                probe.Connect(allowed, 9);
                local = ((IPEndPoint)probe.Client.LocalEndPoint).Address.ToString();
            }

            listener = new TcpListener(IPAddress.Any, 0);
            listener.Start();
            string root = "http://" + local + ":" + ((IPEndPoint)listener.LocalEndpoint).Port + "/" + token + "/";
            Url = root + "media" + Extension;
            if (subtitle != null) SubtitleUrl = root + "subs.srt";
            Metadata = BuildMetadata();

            new Thread(Accept) { IsBackground = true }.Start();
        }

        string Extension { get { return plan.Direct ? System.IO.Path.GetExtension(media.Path).ToLowerInvariant() : ".ts"; } }

        string Mime
        {
            get
            {
                switch (Extension)
                {
                    case ".mkv": return "video/x-mkv";
                    case ".avi": return "video/x-msvideo";
                    case ".mov": return "video/quicktime";
                    case ".webm": return "video/webm";
                    case ".wmv": return "video/x-ms-wmv";
                    case ".ts": case ".m2ts": return "video/mp2t";
                    case ".mpg": case ".mpeg": return "video/mpeg";
                    case ".mp3": return "audio/mpeg";
                    case ".m4a": return "audio/mp4";
                    case ".aac": return "audio/aac";
                    case ".flac": return "audio/flac";
                    case ".wav": return "audio/wav";
                    case ".ogg": return "audio/ogg";
                    case ".wma": return "audio/x-ms-wma";
                    default: return "video/mp4";
                }
            }
        }

        string Features
        {
            get
            {
                return (plan.Direct ? "DLNA.ORG_OP=01;DLNA.ORG_CI=0" : "DLNA.ORG_OP=00;DLNA.ORG_CI=1") +
                       ";DLNA.ORG_FLAGS=01700000000000000000000000000000";
            }
        }

        string BuildMetadata()
        {
            string title = SecurityElement.Escape(System.IO.Path.GetFileNameWithoutExtension(media.Path));
            string kind = media.VideoCodec == null ? "object.item.audioItem.musicTrack" : "object.item.videoItem";
            var xml = new StringBuilder();
            xml.Append("<DIDL-Lite xmlns=\"urn:schemas-upnp-org:metadata-1-0/DIDL-Lite/\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" ");
            xml.Append("xmlns:upnp=\"urn:schemas-upnp-org:metadata-1-0/upnp/\" xmlns:sec=\"http://www.sec.co.kr/\">");
            xml.Append("<item id=\"0\" parentID=\"-1\" restricted=\"1\"><dc:title>" + title + "</dc:title>");
            xml.Append("<upnp:class>" + kind + "</upnp:class>");
            xml.Append("<res protocolInfo=\"http-get:*:" + Mime + ":" + Features + "\"");
            if (plan.Direct) xml.Append(" size=\"" + new FileInfo(media.Path).Length + "\"");
            if (media.Duration > 0) xml.Append(" duration=\"" + Renderer.Format(media.Duration) + "\"");
            xml.Append(">" + Url + "</res>");
            if (SubtitleUrl != null)
            {
                xml.Append("<sec:CaptionInfoEx sec:type=\"srt\">" + SubtitleUrl + "</sec:CaptionInfoEx>");
                xml.Append("<res protocolInfo=\"http-get:*:text/srt:*\">" + SubtitleUrl + "</res>");
            }
            xml.Append("</item></DIDL-Lite>");
            return xml.ToString();
        }

        void Accept()
        {
            while (!closed)
            {
                TcpClient client;
                try { client = listener.AcceptTcpClient(); }
                catch (SocketException) { return; }
                catch (InvalidOperationException) { return; }

                var address = ((IPEndPoint)client.Client.RemoteEndPoint).Address;
                if (!address.Equals(allowed) && !IPAddress.IsLoopback(address)) { client.Close(); continue; }
                lock (clients) clients.Add(client);
                new Thread(() => Serve(client)) { IsBackground = true }.Start();
            }
        }

        void Serve(TcpClient client)
        {
            try
            {
                using (client)
                {
                    var stream = client.GetStream();
                    stream.ReadTimeout = 15000;
                    string request = ReadLine(stream);
                    var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    string line;
                    while ((line = ReadLine(stream)).Length > 0 && headers.Count < 100)
                    {
                        int colon = line.IndexOf(':');
                        if (colon > 0) headers[line.Substring(0, colon).Trim()] = line.Substring(colon + 1).Trim();
                    }

                    var parts = request.Split(' ');
                    bool head = parts[0] == "HEAD";
                    if (parts.Length < 2 || (!head && parts[0] != "GET")) { Reply(stream, "405 Method Not Allowed", "Content-Length: 0\r\n"); return; }

                    if (parts[1] == "/" + token + "/subs.srt" && subtitle != null)
                        SendFile(stream, subtitle, "text/srt", headers, head);
                    else if (parts[1] != "/" + token + "/media" + Extension)
                        Reply(stream, "404 Not Found", "Content-Length: 0\r\n");
                    else if (plan.Direct)
                        SendFile(stream, media.Path, Mime, headers, head);
                    else
                        SendConverted(stream, head);
                }
            }
            catch (IOException) { } // la tele cierra conexiones a menudo al saltar o parar
            catch (SocketException) { }
            catch (ObjectDisposedException) { }
            finally { lock (clients) clients.Remove(client); }
        }

        static string ReadLine(Stream stream)
        {
            var text = new StringBuilder();
            int b;
            while ((b = stream.ReadByte()) >= 0 && b != '\n' && text.Length < 8192)
                if (b != '\r') text.Append((char)b);
            return text.ToString();
        }

        static void Reply(Stream stream, string status, string headers)
        {
            byte[] bytes = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\n" + headers + "Connection: close\r\n\r\n");
            stream.Write(bytes, 0, bytes.Length);
        }

        string CommonHeaders(string mime, Dictionary<string, string> request)
        {
            var text = new StringBuilder();
            text.Append("Content-Type: " + mime + "\r\n");
            text.Append("transferMode.dlna.org: " + (mime == "text/srt" ? "Interactive" : "Streaming") + "\r\n");
            text.Append("contentFeatures.dlna.org: " + Features + "\r\n");
            if (SubtitleUrl != null) text.Append("CaptionInfo.sec: " + SubtitleUrl + "\r\n");
            if (request != null && request.ContainsKey("getMediaInfo.sec"))
                text.Append("MediaInfo.sec: SEC_Duration=" + (long)(media.Duration * 1000) + ";\r\n");
            return text.ToString();
        }

        void SendFile(Stream stream, string path, string mime, Dictionary<string, string> headers, bool head)
        {
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                long size = file.Length, from = 0, to = size - 1;
                string range;
                bool partial = headers.TryGetValue("Range", out range) && range.StartsWith("bytes=") && ParseRange(range.Substring(6), size, ref from, ref to);
                if (from >= size && size > 0) { Reply(stream, "416 Range Not Satisfiable", "Content-Range: bytes */" + size + "\r\nContent-Length: 0\r\n"); return; }

                string extra = "Accept-Ranges: bytes\r\nContent-Length: " + (to - from + 1) + "\r\n";
                if (partial) extra += "Content-Range: bytes " + from + "-" + to + "/" + size + "\r\n";
                Reply(stream, partial ? "206 Partial Content" : "200 OK", CommonHeaders(mime, headers) + extra);
                if (head) return;

                file.Position = from;
                var buffer = new byte[256 * 1024];
                long left = to - from + 1;
                while (left > 0 && !closed)
                {
                    int read = file.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
                    if (read == 0) break;
                    stream.Write(buffer, 0, read);
                    left -= read;
                }
            }
        }

        static bool ParseRange(string range, long size, ref long from, ref long to)
        {
            var parts = range.Split(',')[0].Split('-');
            if (parts.Length != 2) return false;
            long a, b;
            bool hasA = long.TryParse(parts[0], out a), hasB = long.TryParse(parts[1], out b);
            if (hasA) { from = a; if (hasB) to = Math.Min(b, size - 1); }
            else if (hasB) from = Math.Max(0, size - b);
            else return false;
            return from <= to || from >= size;
        }

        void SendConverted(Stream stream, bool head)
        {
            Reply(stream, "200 OK", CommonHeaders(Mime, null));
            if (head) return;

            var info = new ProcessStartInfo(ffmpeg, plan.FfmpegArguments(media, start));
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            info.RedirectStandardOutput = true;
            bool sound = media.IsScreen && media.AudioCodec != null; // solo si se pidió
            info.RedirectStandardInput = sound;
            Process process;
            lock (converters)
            {
                if (closed) return;
                process = Process.Start(info);
                converters.Add(process);
            }
            if (sound) new Thread(() => FeedAudio(process)) { IsBackground = true }.Start();
            try
            {
                var output = process.StandardOutput.BaseStream;
                var buffer = new byte[64 * 1024];
                int read;
                while (!closed && (read = output.Read(buffer, 0, buffer.Length)) > 0) stream.Write(buffer, 0, read);
            }
            finally
            {
                Kill(process);
                lock (converters) converters.Remove(process);
            }
        }

        void FeedAudio(Process process)
        {
            try
            {
                SystemAudio.CopyTo(process.StandardInput.BaseStream, () => !closed && !process.HasExited);
            }
            catch (IOException) { }             // ffmpeg se cerró
            catch (InvalidOperationException) { }
        }

        static void Kill(Process process)
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }

        public void Dispose()
        {
            closed = true;
            listener.Stop();
            lock (converters) foreach (var process in converters) Kill(process);
            lock (clients) foreach (var client in clients) client.Close();
        }
    }
}
