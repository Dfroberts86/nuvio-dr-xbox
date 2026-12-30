using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Windows.Networking;
using Windows.Networking.Connectivity;
using Windows.Networking.Sockets;
using Windows.Storage.Streams;

namespace NuvioXbox.Services
{
    /// <summary>
    /// Tiny LAN web server for managing addons from a phone.
    /// The Addons page shows a QR code for http://{xbox-ip}:{port}/{token}/
    /// Scanning it opens a page served by the Xbox itself - no cloud relay.
    /// The token is regenerated every time the page opens, and the server
    /// only runs while the Addons page is on screen.
    /// </summary>
    public sealed class RemoteManagerService
    {
        public static readonly RemoteManagerService Instance = new RemoteManagerService();

        private StreamSocketListener _listener;
        private string _token;
        private bool _phoneSeen;

        public string Url { get; private set; }
        public bool IsRunning => _listener != null;

        /// <summary>Raised (on a background thread) when a phone first loads the page.</summary>
        public event EventHandler PhoneConnected;

        private RemoteManagerService()
        {
        }

        public async Task<string> StartAsync()
        {
            if (_listener != null)
                return Url;

            _token = Guid.NewGuid().ToString("N").Substring(0, 8);
            _phoneSeen = false;
            string ip = GetLanIpAddress();
            if (ip == null)
                return null;

            for (int port = 8713; port <= 8717; port++)
            {
                var listener = new StreamSocketListener();
                try
                {
                    listener.ConnectionReceived += OnConnectionReceived;
                    await listener.BindServiceNameAsync(port.ToString());
                    _listener = listener;
                    Url = "http://" + ip + ":" + port + "/" + _token + "/";
                    try { P2PDiagnostics.Log($"[remote] listener started {ip}:{port}"); } catch { }
                    return Url;
                }
                catch (Exception ex)
                {
                    try { P2PDiagnostics.Log($"[remote] bind failed port={port}: {ex.Message}"); } catch { }
                    listener.Dispose();
                }
            }
            return null;
        }

        public void Stop()
        {
            if (_listener != null)
            {
                try { P2PDiagnostics.Log("[remote] listener stopped"); } catch { }
                _listener.Dispose();
                _listener = null;
            }
            Url = null;
        }

        private static string GetLanIpAddress()
        {
            string fallback = null;
            foreach (HostName host in NetworkInformation.GetHostNames())
            {
                if (host.Type != HostNameType.Ipv4 || host.IPInformation == null)
                    continue;
                string ip = host.CanonicalName;
                if (ip.StartsWith("192.168.") || ip.StartsWith("10.") || ip.StartsWith("172."))
                    return ip;
                if (fallback == null)
                    fallback = ip;
            }
            return fallback;
        }

        private async void OnConnectionReceived(
            StreamSocketListener sender,
            StreamSocketListenerConnectionReceivedEventArgs args)
        {
            using (StreamSocket socket = args.Socket)
            {
                try
                {
                    await HandleRequestAsync(socket);
                }
                catch
                {
                    // A bad request must never take the app down.
                }
            }
        }

        private async Task HandleRequestAsync(StreamSocket socket)
        {
            var reader = new DataReader(socket.InputStream)
            {
                InputStreamOptions = InputStreamOptions.Partial
            };

            var buffer = new List<byte>();
            int headerEnd = -1;
            int contentLength = 0;
            string method = null;
            string path = null;

            for (int i = 0; i < 40; i++)
            {
                uint loaded = await reader.LoadAsync(8192);
                if (loaded == 0)
                    break;
                var chunk = new byte[loaded];
                reader.ReadBytes(chunk);
                buffer.AddRange(chunk);
                if (buffer.Count > 131072)
                    return;

                if (headerEnd < 0)
                {
                    headerEnd = IndexOfHeaderEnd(buffer);
                    if (headerEnd >= 0)
                    {
                        string headers = Encoding.ASCII.GetString(buffer.Take(headerEnd).ToArray());
                        string[] lines = headers.Split(new[] { "\r\n" }, StringSplitOptions.None);
                        string[] first = lines[0].Split(' ');
                        if (first.Length < 2)
                            return;
                        method = first[0];
                        path = first[1];
                        foreach (string line in lines)
                        {
                            if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                                int.TryParse(line.Substring(15).Trim(), out contentLength);
                        }
                    }
                }

                if (headerEnd >= 0 && buffer.Count >= headerEnd + 4 + contentLength)
                    break;
            }

            if (method == null || path == null)
                return;

            int queryIndex = path.IndexOf('?');
            if (queryIndex >= 0)
                path = path.Substring(0, queryIndex);

            string body = string.Empty;
            if (contentLength > 0 && headerEnd >= 0)
            {
                int available = Math.Min(contentLength, buffer.Count - (headerEnd + 4));
                if (available > 0)
                    body = Encoding.UTF8.GetString(buffer.Skip(headerEnd + 4).Take(available).ToArray());
            }

            string prefix = "/" + _token;
            if (path != prefix && !path.StartsWith(prefix + "/"))
            {
                await WriteResponseAsync(socket, 404, "text/plain", "Not found");
                return;
            }

            if (!_phoneSeen)
            {
                _phoneSeen = true;
                PhoneConnected?.Invoke(this, EventArgs.Empty);
            }

            string route = path.Substring(prefix.Length);
            try { P2PDiagnostics.Log($"[remote] {method} {route}"); } catch { }
            if (method == "GET" && (route == "" || route == "/"))
            {
                await WriteResponseAsync(socket, 200, "text/html; charset=utf-8", PageHtml);
            }
            else if (method == "GET" && route == "/api/addons")
            {
                await WriteResponseAsync(socket, 200, "application/json", await BuildAddonListJsonAsync());
            }
            else if (method == "POST" && route.StartsWith("/api/"))
            {
                string json = await HandleApiPostAsync(route, body);
                await WriteResponseAsync(socket, 200, "application/json", json);
            }
            else
            {
                await WriteResponseAsync(socket, 404, "text/plain", "Not found");
            }
        }

        private static int IndexOfHeaderEnd(List<byte> buffer)
        {
            for (int i = 0; i + 3 < buffer.Count; i++)
            {
                if (buffer[i] == 13 && buffer[i + 1] == 10 && buffer[i + 2] == 13 && buffer[i + 3] == 10)
                    return i;
            }
            return -1;
        }

        private async Task<string> BuildAddonListJsonAsync()
        {
            var manifests = await AddonService.Instance.GetInstalledAddonsAsync(false);
            var array = new JArray();
            foreach (var cfg in SettingsService.Instance.Addons)
            {
                var manifest = manifests.FirstOrDefault(m =>
                    string.Equals(m.BaseUrl, cfg.Url, StringComparison.OrdinalIgnoreCase));
                array.Add(new JObject
                {
                    ["url"] = cfg.Url,
                    ["name"] = manifest?.Name ?? "Unavailable Addon",
                    ["version"] = manifest != null ? "v" + manifest.Version : "",
                    ["description"] = manifest?.Description ?? "",
                    ["enabled"] = cfg.Enabled
                });
            }
            return array.ToString(Formatting.None);
        }

        private async Task<string> HandleApiPostAsync(string route, string body)
        {
            try
            {
                JObject data = string.IsNullOrWhiteSpace(body)
                    ? new JObject()
                    : JObject.Parse(body);
                string url = (string)data["url"];

                switch (route)
                {
                    case "/api/add":
                    {
                        if (string.IsNullOrWhiteSpace(url))
                            return Error("Paste an addon URL first.");
                        string canonical = SettingsService.CanonicalizeAddonUrl(url.Trim());
                        var manifest = await AddonService.Instance.FetchManifestAsync(canonical, forceRefresh: true);
                        if (manifest == null)
                            return Error("Could not fetch a valid Stremio manifest from that URL.");
                        bool added = await SettingsService.Instance.AddAddonAsync(canonical);
                        if (!added)
                            return Error(manifest.Name + " is already installed.");
                        return Ok("Installed " + manifest.Name + ".");
                    }
                    case "/api/remove":
                        await SettingsService.Instance.RemoveAddonAsync(url);
                        return Ok("Removed.");
                    case "/api/toggle":
                        await SettingsService.Instance.SetAddonEnabledAsync(url, (bool?)data["enabled"] ?? true);
                        return Ok("Saved.");
                    case "/api/move":
                        await SettingsService.Instance.MoveAddonAsync(url, (int?)data["delta"] ?? 0);
                        return Ok("Saved.");
                    default:
                        return Error("Unknown action.");
                }
            }
            catch (Exception ex)
            {
                return Error(ex.Message);
            }
        }

        private static string Ok(string message)
        {
            return new JObject { ["ok"] = true, ["message"] = message }.ToString(Formatting.None);
        }

        private static string Error(string message)
        {
            return new JObject { ["ok"] = false, ["message"] = message }.ToString(Formatting.None);
        }

        private static async Task WriteResponseAsync(
            StreamSocket socket, int status, string contentType, string body)
        {
            byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
            string statusText = status == 200 ? "OK" : "Not Found";
            string headers =
                "HTTP/1.1 " + status + " " + statusText + "\r\n" +
                "Content-Type: " + contentType + "\r\n" +
                "Content-Length: " + bodyBytes.Length + "\r\n" +
                "Cache-Control: no-store\r\n" +
                "Connection: close\r\n\r\n";
            var writer = new DataWriter(socket.OutputStream);
            writer.WriteBytes(Encoding.ASCII.GetBytes(headers));
            writer.WriteBytes(bodyBytes);
            await writer.StoreAsync();
            await writer.FlushAsync();
            writer.DetachStream();
        }

        private const string PageHtml = @"<!DOCTYPE html>
<html lang='en'>
<head>
<meta charset='utf-8'>
<meta name='viewport' content='width=device-width, initial-scale=1'>
<title>Nuvio DR - Addons</title>
<style>
body{margin:0;padding:20px;background:#0d0d0d;color:#fff;font-family:-apple-system,'Segoe UI',Roboto,sans-serif}
h1{font-size:24px;margin:0 0 4px}
.sub{color:#b3b3b3;font-size:14px;margin-bottom:20px}
.card{background:#1e1e1e;border:1px solid #333;border-radius:12px;padding:14px;margin-bottom:12px}
.name{font-size:17px;font-weight:600}
.ver{color:#ff5252;font-size:13px;margin-left:8px}
.desc{color:#b3b3b3;font-size:13px;margin:6px 0}
.url{color:#808080;font-size:12px;word-break:break-all}
.row{display:flex;gap:8px;margin-top:12px;flex-wrap:wrap}
button{background:#2a2a2a;color:#fff;border:1px solid #444;border-radius:8px;padding:10px 14px;font-size:15px}
button.primary{background:#e53935;border-color:#e53935;font-weight:600}
button.on{background:#1b5e20;border-color:#2e7d32}
input{width:100%;box-sizing:border-box;background:#1e1e1e;color:#fff;border:1px solid #444;border-radius:8px;padding:12px;font-size:16px;margin-bottom:10px}
#status{min-height:20px;color:#ffcc80;font-size:14px;margin:12px 0}
</style>
</head>
<body>
<h1>Nuvio DR Addons</h1>
<div class='sub'>Changes apply on the Xbox right away.</div>
<input id='addUrl' type='url' placeholder='Paste manifest URL or stremio:// link' autocapitalize='off' autocorrect='off'>
<button class='primary' id='addBtn' style='width:100%'>Install Addon</button>
<div id='status'></div>
<div id='list'></div>
<script>
var statusEl=document.getElementById('status');
function setStatus(t){statusEl.textContent=t||'';}
function post(path,body){
  return fetch(path,{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(body)})
    .then(function(r){return r.json();});
}
function act(path,body){
  setStatus('Working...');
  post(path,body).then(function(res){
    setStatus(res.message);
    load();
  }).catch(function(){setStatus('Could not reach the Xbox. Is the Addons page still open?');});
}
function el(tag,cls,text){
  var e=document.createElement(tag);
  if(cls)e.className=cls;
  if(text!=null)e.textContent=text;
  return e;
}
function render(addons){
  var list=document.getElementById('list');
  list.innerHTML='';
  if(!addons.length){list.appendChild(el('div','sub','No addons installed.'));return;}
  addons.forEach(function(a){
    var card=el('div','card');
    var title=el('div');
    title.appendChild(el('span','name',a.name));
    title.appendChild(el('span','ver',a.version));
    card.appendChild(title);
    if(a.description)card.appendChild(el('div','desc',a.description));
    card.appendChild(el('div','url',a.url));
    var row=el('div','row');
    var toggle=el('button',a.enabled?'on':'',a.enabled?'On':'Off');
    toggle.onclick=function(){act('api/toggle',{url:a.url,enabled:!a.enabled});};
    var up=el('button','','Up');
    up.onclick=function(){act('api/move',{url:a.url,delta:-1});};
    var down=el('button','','Down');
    down.onclick=function(){act('api/move',{url:a.url,delta:1});};
    var remove=el('button','','Remove');
    remove.onclick=function(){if(confirm('Remove '+a.name+'?'))act('api/remove',{url:a.url});};
    row.appendChild(toggle);row.appendChild(up);row.appendChild(down);row.appendChild(remove);
    card.appendChild(row);
    list.appendChild(card);
  });
}
function load(){
  fetch('api/addons').then(function(r){return r.json();}).then(render)
    .catch(function(){setStatus('Could not reach the Xbox. Is the Addons page still open?');});
}
document.getElementById('addBtn').onclick=function(){
  var input=document.getElementById('addUrl');
  var url=input.value.trim();
  if(!url){setStatus('Paste an addon URL first.');return;}
  setStatus('Installing...');
  post('api/add',{url:url}).then(function(res){
    setStatus(res.message);
    if(res.ok)input.value='';
    load();
  }).catch(function(){setStatus('Could not reach the Xbox. Is the Addons page still open?');});
};
load();
</script>
</body>
</html>";
    }
}
