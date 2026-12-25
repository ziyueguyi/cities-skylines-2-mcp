using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace CS2MCP
{
    // UI bindings call Send/Stop and drain events on the game thread.
    public sealed class ChatPanel : IDisposable
    {
        public readonly string SessionId;
        public readonly List<JObject> History = new List<JObject>();
        private readonly ConcurrentQueue<JObject> incoming = new ConcurrentQueue<JObject>();
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        public string Draft { get; set; } = "";
        public string Provider { get; set; } = "CODEX";
        public bool GameBridgeOk { get; private set; }
        public string Status { get; private set; } = "connecting";
        public string OperationId { get; private set; }
        public bool Busy { get; private set; }
        public bool Connected { get; private set; }

        public Task SendDraft(string cityId)
        {
            if (!Connected || Busy || string.IsNullOrWhiteSpace(Draft)) return Task.CompletedTask;
            var message = Draft;
            Draft = "";
            Busy = true;
            Status = "sending";
            return Send(message, Provider, cityId);
        }

        private readonly string baseUrl = "http://127.0.0.1:" +
            (int.TryParse(Environment.GetEnvironmentVariable("CS2_AGENT_PORT"), out int port)
                && port > 0 && port <= 65535 ? port : 8650);

        public ChatPanel(string sessionId)
        {
            // Use the city name as the session id so /announce progress from the
            // external agent lands in the same conversation the panel subscribes to.
            SessionId = string.IsNullOrWhiteSpace(sessionId) ? Guid.NewGuid().ToString("N") : sessionId;
            Task.Run(Listen);
        }

        private HttpWebRequest Request(string path)
        {
            var request = (HttpWebRequest)WebRequest.Create(baseUrl + path);
            request.Proxy = null;
            request.AllowAutoRedirect = false;
            request.Timeout = 15000;
            var token = Environment.GetEnvironmentVariable("CS2_AGENT_TOKEN");
            if (!string.IsNullOrEmpty(token)) request.Headers["X-CS2-Agent-Token"] = token;
            return request;
        }

        private void Listen()
        {
            while (!lifetime.IsCancellationRequested)
            {
                try
                {
                    var request = Request("/events?sessionId=" + SessionId);
                    request.ReadWriteTimeout = 600000;
                    using (lifetime.Token.Register(request.Abort))
                    using (var response = request.GetResponse())
                    using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                    {
                        incoming.Enqueue(new JObject { ["type"] = "connected" });
                        string line;
                        while ((line = reader.ReadLine()) != null)
                            if (line.StartsWith("data: ", StringComparison.Ordinal))
                                incoming.Enqueue(JObject.Parse(line.Substring(6)));
                    }
                }
                catch (Exception error)
                {
                    if (lifetime.IsCancellationRequested) return;
                    incoming.Enqueue(new JObject { ["type"] = "disconnected", ["error"] = error.Message });
                }
                incoming.Enqueue(new JObject { ["type"] = "reconnecting" });
                if (lifetime.Token.WaitHandle.WaitOne(2000)) return;
            }
        }

        public Task Send(string message, string provider, string cityId)
        {
            if (string.IsNullOrWhiteSpace(message)) throw new ArgumentException(nameof(message));
            return Post("/chat", new JObject {
                ["message"] = message, ["provider"] = provider, ["cityId"] = cityId
            });
        }

        public Task Stop() => Post("/stop", new JObject());

        public bool SelectionPending { get; private set; }
        public string SelectionStatus { get; private set; } = "No selection";

        public Task SetSelection(string vertices, string entities, bool enabled)
        {
            if (Busy || SelectionPending) return Task.CompletedTask;
            var polygon = new JArray();
            var picked = new JArray();
            if (enabled)
            {
                foreach (var pair in vertices.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var parts = pair.Split(',');
                    if (parts.Length != 2 ||
                        !double.TryParse(parts[0], System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out double x) ||
                        !double.TryParse(parts[1], System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out double z))
                    {
                        SelectionStatus = "Use x,z pairs separated by spaces";
                        return Task.CompletedTask;
                    }
                    polygon.Add(new JObject { ["x"] = x, ["z"] = z });
                }
                foreach (var entity in entities.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                    picked.Add(entity);
            }
            SelectionPending = true;
            return Post("/selection", new JObject {
                ["mode"] = enabled ? "polygon" : "none", ["stayInside"] = enabled,
                ["polygon"] = polygon, ["entities"] = picked
            });
        }

        private Task Post(string path, JObject payload)
        {
            payload["sessionId"] = SessionId;
            var bytes = Encoding.UTF8.GetBytes(payload.ToString());
            return Task.Run(() =>
            {
                try
                {
                    var request = Request(path);
                    request.Method = "POST";
                    request.ContentType = "application/json";
                    request.ContentLength = bytes.Length;
                    using (lifetime.Token.Register(request.Abort))
                    {
                        using (var stream = request.GetRequestStream()) stream.Write(bytes, 0, bytes.Length);
                        using (request.GetResponse()) { }
                    }
                }
                catch (Exception error)
                {
                    incoming.Enqueue(new JObject {
                        ["type"] = path == "/selection" ? "selection_error" : "error",
                        ["error"] = error.Message
                    });
                }
            });
        }

        public void Update()
        {
            for (int i = 0; i < 32 && incoming.TryDequeue(out var item); i++)
            {
                History.Add(item);
                var type = (string)item["type"];
                if (type == "selection_changed")
                {
                    SelectionPending = false;
                    var selection = item["selection"];
                    SelectionStatus = (bool)selection["stayInside"]
                        ? "Stay inside: " + ((JArray)selection["polygon"]).Count + " vertices, " +
                          ((JArray)selection["entities"]).Count + " picked"
                        : "No selection";
                }
                else if (type == "selection_error")
                {
                    SelectionPending = false;
                    SelectionStatus = "Selection rejected";
                }
                else if (type == "session_state")
                {
                    SelectionPending = false;
                    Busy = (bool)item["busy"];
                    OperationId = (string)item["operationId"];
                    Status = Busy ? "running" : "connected";
                    if (item["provider"] != null && !string.IsNullOrEmpty((string)item["provider"]))
                        Provider = (string)item["provider"];
                    GameBridgeOk = item["bridge"] != null && (bool)item["bridge"];
                }
                else if (type == "operation_started")
                {
                    OperationId = (string)item["operationId"];
                    Busy = true;
                    Status = "running";
                }
                else if (type == "completed" || type == "error" || type == "stop_requested")
                {
                    Busy = false;
                    Status = type;
                }
                else if (type == "connected" || type == "reconnecting" || type == "disconnected")
                {
                    Connected = type == "connected";
                    if (!Busy) Status = type;
                }
            }
            if (History.Count > 500) History.RemoveRange(0, History.Count - 500);
        }

        public void Dispose() => lifetime.Cancel();
    }
}
