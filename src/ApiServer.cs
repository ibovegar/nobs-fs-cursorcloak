// A tiny HTTP API on 127.0.0.1:47815 for the CursorCloak page in Nobs SimTools (the sim's
// panel browser can reach localhost). Nothing listens on the network.
//
//   GET  /api/status      state, settings, the vibration peak and the recent trail (the diagram)
//   POST /api/settings    a partial settings object (JSON); answers with the status
//   POST /api/calibrate   starts the 5 s calibration; answers with the status
//   POST /api/mouse       {"off": true|false}: turn the mouse off (when it may be) or on
//   POST /api/wake-button/pick   the next controller button pressed (10 s) becomes the wake button
//
// Each request is answered and the connection closed. Requests come from the panel only while
// its page is open (a few per second), so one short-lived worker per request is plenty.
// Guarded against web pages: the Host must be localhost, and a browser's Origin must be the
// sim's panel (coui://) or a local page.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace NobsCursorCloak
{
    internal sealed class ApiServer : IDisposable
    {
        public const int Port = 47815;
        /// <summary>The trail sent to the panel: this long, at most this many points.</summary>
        private const int TrailMs = 700;
        private const int TrailPoints = 40;
        private const int MaxBodyBytes = 16 * 1024;

        private readonly FilterHost host;
        private readonly SettingsStore store;
        private readonly string version;
        private TcpListener listener;
        private Thread acceptThread;
        private volatile bool stopping;
        private int lastRequestAt;
        private volatile bool anyRequest;

        public ApiServer(FilterHost host, SettingsStore store, string version)
        {
            this.host = host;
            this.store = store;
            this.version = version;
        }

        /// <summary>The error when the port could not be opened, else null.</summary>
        public string StartError { get; private set; }

        /// <summary>SimTools asked within the last 3 s (its page is open).</summary>
        public bool ClientConnected
        {
            get { return anyRequest && unchecked(Environment.TickCount - lastRequestAt) < 3000; }
        }

        public void Start()
        {
            try
            {
                listener = new TcpListener(IPAddress.Loopback, Port);
                listener.Start(16);
            }
            catch (Exception e)
            {
                StartError = "Port " + Port + " is in use: " + e.Message;
                Log.Line(StartError);
                listener = null;
                return;
            }
            acceptThread = new Thread(AcceptLoop);
            acceptThread.Name = "CursorCloak API";
            acceptThread.IsBackground = true;
            acceptThread.Start();
        }

        private void AcceptLoop()
        {
            while (!stopping)
            {
                TcpClient client;
                try
                {
                    client = listener.AcceptTcpClient();
                }
                catch
                {
                    if (stopping) return;
                    continue;
                }
                ThreadPool.QueueUserWorkItem(_ => Handle(client));
            }
        }

        private void Handle(TcpClient client)
        {
            using (client)
            {
                try
                {
                    client.ReceiveTimeout = 2000;
                    client.SendTimeout = 2000;
                    var stream = client.GetStream();
                    var request = Request.Read(stream);
                    if (request == null) return;
                    Respond(stream, request);
                }
                catch (Exception e)
                {
                    Log.Line("API request failed: " + e.Message);
                }
            }
        }

        private void Respond(Stream stream, Request request)
        {
            string origin = request.Header("origin");
            if (!IsLocalHost(request.Header("host")) || !IsAllowedOrigin(origin))
            {
                Log.Line("API refused a request (host " + request.Header("host") + ", origin " + origin + ")");
                Write(stream, 403, null, "{\"error\":\"forbidden\"}");
                return;
            }

            lastRequestAt = Environment.TickCount;
            anyRequest = true;

            if (request.Method == "OPTIONS")
            {
                Write(stream, 204, origin, null);
                return;
            }

            string path = request.Path;
            if (request.Method == "GET" && path == "/api/status")
            {
                Write(stream, 200, origin, StatusJson());
            }
            else if (request.Method == "POST" && path == "/api/settings")
            {
                var patch = Parse(request.Body);
                if (patch == null)
                {
                    Write(stream, 400, origin, "{\"error\":\"expected a JSON object\"}");
                    return;
                }
                store.Update(s => s.Apply(patch));
                Write(stream, 200, origin, StatusJson());
            }
            else if (request.Method == "POST" && path == "/api/calibrate")
            {
                host.Calibrate();
                Write(stream, 200, origin, StatusJson());
            }
            else if (request.Method == "POST" && path == "/api/mouse")
            {
                var body = Parse(request.Body);
                object off;
                if (body == null || !body.TryGetValue("off", out off) || !(off is bool))
                {
                    Write(stream, 400, origin, "{\"error\":\"expected {\\\"off\\\": true|false}\"}");
                    return;
                }
                host.SetMouseOff((bool)off);
                Write(stream, 200, origin, StatusJson());
            }
            else if (request.Method == "POST" && path == "/api/wake-button/pick")
            {
                host.PickWakeButton();
                Write(stream, 200, origin, StatusJson());
            }
            else
            {
                Write(stream, 404, origin, "{\"error\":\"not found\"}");
            }
        }

        private static Dictionary<string, object> Parse(string body)
        {
            try
            {
                return new JavaScriptSerializer().DeserializeObject(body ?? "") as Dictionary<string, object>;
            }
            catch
            {
                return null;
            }
        }

        public string StatusJson()
        {
            var status = host.Status();
            var d = new Dictionary<string, object>();
            d["app"] = "nobs-cursorcloak";
            d["version"] = version;
            d["state"] = status.State;
            d["hookActive"] = status.HookActive;
            d["simInFront"] = status.SimInFront;
            d["vibrationPx"] = Math.Round(status.VibrationPx, 1);
            d["blocked"] = status.Blocked;
            d["passed"] = status.Passed;
            d["calibrating"] = status.Calibrating;
            d["calibrationRemainingMs"] = status.CalibrationRemainingMs;
            d["calibrationResult"] = status.CalibrationResult;
            d["settings"] = store.Current.ToDictionary();

            var limits = new Dictionary<string, object>();
            limits["radiusMin"] = Limits.RadiusMin;
            limits["radiusMax"] = Limits.RadiusMax;
            limits["rangePx"] = Limits.DiagramRangePx;
            limits["hideAfterMin"] = Limits.HideAfterMin;
            limits["hideAfterMax"] = Limits.HideAfterMax;
            limits["recentreMin"] = Limits.RecentreMin;
            limits["recentreMax"] = Limits.RecentreMax;
            limits["mouseOffAfterMin"] = Limits.MouseOffAfterMin;
            limits["mouseOffAfterMax"] = Limits.MouseOffAfterMax;
            d["limits"] = limits;

            // The VR layer (filtering inside MSFS): off, waiting, filtering, failed. Since 0.3.0.
            d["vrLayer"] = status.Layer;

            // Turning the mouse off (settings.mouseOff); absent in versions before 0.3.0.
            var mouse = new Dictionary<string, object>();
            mouse["off"] = status.MouseOff;
            mouse["helper"] = status.Helper;
            mouse["helperInstalled"] = status.HelperInstalled;
            mouse["helperVersion"] = status.HelperVersion;
            mouse["helperError"] = status.HelperError;
            mouse["blocker"] = status.MouseOffBlocker;
            mouse["wakePresent"] = status.WakePresent;
            mouse["picking"] = status.PickingWakeButton;
            mouse["pickRemainingMs"] = status.PickRemainingMs;
            mouse["mice"] = status.Mice;
            d["mouse"] = mouse;

            // [x, y, passed (0/1), age ms], oldest first, x/y in px with one decimal.
            var trail = new List<object>();
            foreach (var p in host.Trail(TrailMs, TrailPoints))
            {
                trail.Add(new object[] { Math.Round(p.X, 1), Math.Round(p.Y, 1), p.Passed ? 1 : 0, p.AgeMs });
            }
            d["trail"] = trail;
            return new JavaScriptSerializer().Serialize(d);
        }

        private static bool IsLocalHost(string host)
        {
            if (string.IsNullOrEmpty(host)) return true;
            string name = host;
            int colon = host.LastIndexOf(':');
            if (colon > 0 && host.IndexOf(']') < colon) name = host.Substring(0, colon);
            return name == "127.0.0.1" || name == "localhost" || name == "[::1]";
        }

        /// <summary>No Origin (not a browser), the sim's panel (coui://), or a local page.</summary>
        private static bool IsAllowedOrigin(string origin)
        {
            if (string.IsNullOrEmpty(origin) || origin == "null") return true;
            if (origin.StartsWith("coui://", StringComparison.OrdinalIgnoreCase)) return true;
            if (origin.StartsWith("file://", StringComparison.OrdinalIgnoreCase)) return true;
            Uri uri;
            if (!Uri.TryCreate(origin, UriKind.Absolute, out uri)) return false;
            return uri.Scheme == "http" && (uri.Host == "localhost" || uri.Host == "127.0.0.1");
        }

        private static void Write(Stream stream, int code, string origin, string json)
        {
            byte[] body = json == null ? new byte[0] : Encoding.UTF8.GetBytes(json);
            var head = new StringBuilder();
            head.Append("HTTP/1.1 ").Append(code).Append(' ').Append(Reason(code)).Append("\r\n");
            head.Append("Content-Type: application/json; charset=utf-8\r\n");
            head.Append("Content-Length: ").Append(body.Length.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
            head.Append("Cache-Control: no-store\r\n");
            head.Append("Access-Control-Allow-Origin: ").Append(string.IsNullOrEmpty(origin) ? "*" : origin).Append("\r\n");
            head.Append("Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n");
            head.Append("Access-Control-Allow-Headers: Content-Type\r\n");
            head.Append("Connection: close\r\n\r\n");
            byte[] headBytes = Encoding.ASCII.GetBytes(head.ToString());
            stream.Write(headBytes, 0, headBytes.Length);
            if (body.Length > 0) stream.Write(body, 0, body.Length);
            stream.Flush();
        }

        private static string Reason(int code)
        {
            switch (code)
            {
                case 200: return "OK";
                case 204: return "No Content";
                case 400: return "Bad Request";
                case 403: return "Forbidden";
                case 404: return "Not Found";
                default: return "Error";
            }
        }

        public void Dispose()
        {
            stopping = true;
            if (listener != null) listener.Stop();
        }

        /// <summary>One HTTP/1.1 request: request line, headers and a Content-Length body.</summary>
        private sealed class Request
        {
            public string Method;
            public string Path;
            public string Body;
            private readonly Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            public string Header(string name)
            {
                string value;
                return headers.TryGetValue(name, out value) ? value : null;
            }

            public static Request Read(Stream stream)
            {
                var request = new Request();
                string line = ReadLine(stream);
                if (string.IsNullOrEmpty(line)) return null;
                string[] parts = line.Split(' ');
                if (parts.Length < 2) return null;
                request.Method = parts[0].ToUpperInvariant();
                string target = parts[1];
                int query = target.IndexOf('?');
                request.Path = query >= 0 ? target.Substring(0, query) : target;

                for (int i = 0; i < 64; i++)
                {
                    line = ReadLine(stream);
                    if (line == null) return null;
                    if (line.Length == 0) break;
                    int colon = line.IndexOf(':');
                    if (colon > 0) request.headers[line.Substring(0, colon).Trim()] = line.Substring(colon + 1).Trim();
                }

                int length;
                string lengthHeader = request.Header("content-length");
                if (lengthHeader != null && int.TryParse(lengthHeader, out length) && length > 0)
                {
                    if (length > MaxBodyBytes) return null;
                    var buffer = new byte[length];
                    int read = 0;
                    while (read < length)
                    {
                        int n = stream.Read(buffer, read, length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    request.Body = Encoding.UTF8.GetString(buffer, 0, read);
                }
                return request;
            }

            private static string ReadLine(Stream stream)
            {
                var bytes = new List<byte>(128);
                while (bytes.Count < 8192)
                {
                    int b = stream.ReadByte();
                    if (b < 0) return bytes.Count == 0 ? null : Encoding.ASCII.GetString(bytes.ToArray());
                    if (b == '\n') break;
                    if (b != '\r') bytes.Add((byte)b);
                }
                return Encoding.ASCII.GetString(bytes.ToArray());
            }
        }
    }
}
