using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Xml;

namespace PlayTV
{
    // Una tele (o cualquier "MediaRenderer" DLNA) encontrada en la red.
    class Renderer
    {
        const string AvTransport = "urn:schemas-upnp-org:service:AVTransport:1";
        const string Rendering = "urn:schemas-upnp-org:service:RenderingControl:1";

        public string Name;
        public string Ip;
        string transportUrl;
        string renderingUrl;

        public void SetUri(string url, string metadata)
        {
            Transport("SetAVTransportURI", "<CurrentURI>" + Escape(url) + "</CurrentURI><CurrentURIMetaData>" + Escape(metadata) + "</CurrentURIMetaData>");
        }

        public void Play() { Transport("Play", "<Speed>1</Speed>"); }
        public void Pause() { Transport("Pause", ""); }
        public void Stop() { Transport("Stop", ""); }

        public void Seek(double seconds)
        {
            Transport("Seek", "<Unit>REL_TIME</Unit><Target>" + Format(seconds) + "</Target>");
        }

        // PLAYING, PAUSED_PLAYBACK, STOPPED, TRANSITIONING, NO_MEDIA_PRESENT
        public string State()
        {
            return Value(Transport("GetTransportInfo", ""), "CurrentTransportState");
        }

        public double Position()
        {
            string text = Value(Transport("GetPositionInfo", ""), "RelTime");
            TimeSpan time;
            return TimeSpan.TryParse(text, out time) ? time.TotalSeconds : 0;
        }

        public int Volume()
        {
            int volume;
            var reply = Soap(renderingUrl, Rendering, "GetVolume", "<InstanceID>0</InstanceID><Channel>Master</Channel>");
            return int.TryParse(Value(reply, "CurrentVolume"), out volume) ? volume : -1;
        }

        public void SetVolume(int volume)
        {
            Soap(renderingUrl, Rendering, "SetVolume", "<InstanceID>0</InstanceID><Channel>Master</Channel><DesiredVolume>" + volume + "</DesiredVolume>");
        }

        public static string Format(double seconds)
        {
            var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
            return string.Format("{0}:{1:00}:{2:00}", (int)t.TotalHours, t.Minutes, t.Seconds);
        }

        static string Escape(string text) { return SecurityElement.Escape(text); }

        XmlDocument Transport(string action, string args)
        {
            return Soap(transportUrl, AvTransport, action, "<InstanceID>0</InstanceID>" + args);
        }

        static XmlDocument Soap(string url, string service, string action, string args)
        {
            if (url == null) throw new IOException("La tele no ofrece este control.");
            string body = "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
                "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\">" +
                "<s:Body><u:" + action + " xmlns:u=\"" + service + "\">" + args + "</u:" + action + "></s:Body></s:Envelope>";
            byte[] bytes = Encoding.UTF8.GetBytes(body);

            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Proxy = null;
            request.Method = "POST";
            request.Timeout = 8000;
            request.ContentType = "text/xml; charset=\"utf-8\"";
            request.Headers.Add("SOAPACTION", "\"" + service + "#" + action + "\"");
            request.ServicePoint.Expect100Continue = false;
            request.ContentLength = bytes.Length;
            using (var stream = request.GetRequestStream()) stream.Write(bytes, 0, bytes.Length);

            try
            {
                using (var response = request.GetResponse())
                {
                    var document = new XmlDocument { XmlResolver = null };
                    document.Load(response.GetResponseStream());
                    return document;
                }
            }
            catch (WebException error)
            {
                string detail = error.Message;
                if (error.Response != null)
                    using (var reader = new StreamReader(error.Response.GetResponseStream()))
                    {
                        var match = Regex.Match(reader.ReadToEnd(), "<errorDescription>(.*?)</errorDescription>");
                        if (match.Success) detail = match.Groups[1].Value;
                    }
                throw new IOException("La tele rechazó \"" + action + "\": " + detail);
            }
        }

        static string Value(XmlNode node, string name)
        {
            var found = node.SelectSingleNode(".//*[local-name()='" + name + "']");
            return found == null ? "" : found.InnerText.Trim();
        }

        // ---------- Descubrimiento ----------

        public static Renderer Load(string location)
        {
            var request = (HttpWebRequest)WebRequest.Create(location);
            request.Proxy = null;
            request.Timeout = 4000;
            var document = new XmlDocument { XmlResolver = null };
            using (var response = request.GetResponse()) document.Load(response.GetResponseStream());

            var baseUri = new Uri(location);
            var renderer = new Renderer { Ip = baseUri.Host, Name = Value(document, "friendlyName") };
            foreach (XmlNode service in document.SelectNodes("//*[local-name()='service']"))
            {
                string type = Value(service, "serviceType");
                string control = Value(service, "controlURL");
                if (control.Length == 0) continue;
                if (type.Contains(":AVTransport:")) renderer.transportUrl = new Uri(baseUri, control).ToString();
                if (type.Contains(":RenderingControl:")) renderer.renderingUrl = new Uri(baseUri, control).ToString();
            }
            return renderer.transportUrl == null ? null : renderer;
        }

        // Para cuando la búsqueda automática falla: las Samsung publican su
        // descripción DLNA en el puerto 9197.
        public static Renderer FromIp(string ip)
        {
            foreach (var url in new[] { "http://" + ip + ":9197/dmr", "http://" + ip + ":7676/smp_2_" })
            {
                try { var found = Load(url); if (found != null) return found; }
                catch (WebException) { }
                catch (XmlException) { }
                catch (UriFormatException) { }
            }
            return null;
        }

        public static List<Renderer> Discover(int milliseconds)
        {
            var addresses = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Select(a => a.Address)
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
                .ToList();

            var locations = new HashSet<string>();
            Parallel.ForEach(addresses, address => Search(address, milliseconds, locations));

            var result = new List<Renderer>();
            foreach (var location in locations)
            {
                try
                {
                    var renderer = Load(location);
                    if (renderer != null && !result.Any(r => r.Ip == renderer.Ip && r.Name == renderer.Name)) result.Add(renderer);
                }
                catch (Exception) { } // un aparato con una descripción rota no debe ocultar al resto
            }
            return result.OrderBy(r => r.Name).ToList();
        }

        static void Search(IPAddress address, int milliseconds, HashSet<string> locations)
        {
            var target = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900);
            try
            {
                using (var udp = new UdpClient(new IPEndPoint(address, 0)))
                {
                    foreach (var type in new[] { "urn:schemas-upnp-org:device:MediaRenderer:1", AvTransport })
                    {
                        byte[] bytes = Encoding.ASCII.GetBytes(
                            "M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: " + type + "\r\n\r\n");
                        udp.Send(bytes, bytes.Length, target);
                        udp.Send(bytes, bytes.Length, target);
                    }
                    udp.Client.ReceiveTimeout = 500;
                    var end = DateTime.UtcNow.AddMilliseconds(milliseconds);
                    while (DateTime.UtcNow < end)
                    {
                        try
                        {
                            var from = new IPEndPoint(IPAddress.Any, 0);
                            string reply = Encoding.ASCII.GetString(udp.Receive(ref from));
                            var match = Regex.Match(reply, @"^LOCATION:\s*(\S+)", RegexOptions.IgnoreCase | RegexOptions.Multiline);
                            if (match.Success) lock (locations) locations.Add(match.Groups[1].Value);
                        }
                        catch (SocketException) { }
                    }
                }
            }
            catch (SocketException) { } // interfaz sin multicast (VPN, etc.)
        }
    }
}
