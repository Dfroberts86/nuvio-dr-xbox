using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NuvioXbox.Models;

namespace NuvioXbox.Services
{
    public sealed class DebridService
    {
        public static readonly DebridService Instance = new DebridService();
        private readonly HttpClient _http = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };

        private DebridService() { }

        /// <summary>
        /// Human-readable summary of the most recent provider failures. Cleared at the
        /// start of every <see cref="ResolveStreamToUrlAsync"/> call.
        /// </summary>
        public string LastResolveError { get; private set; }

        public bool HasAnyProviderConfigured()
        {
            var s = SettingsService.Instance.Settings;
            return !string.IsNullOrWhiteSpace(s.RealDebridApiKey)
                || !string.IsNullOrWhiteSpace(s.TorboxApiKey)
                || !string.IsNullOrWhiteSpace(s.PremiumizeApiKey);
        }

        public async Task<string> ResolveStreamToUrlAsync(StreamItem stream)
        {
            LastResolveError = null;
            if (stream == null) return null;
            if (!string.IsNullOrWhiteSpace(stream.PlayableHttpUrl))
                return stream.PlayableHttpUrl;

            string magnet = stream.MagnetUri;
            if (string.IsNullOrWhiteSpace(magnet))
            {
                LastResolveError = "Stream has no direct URL, magnet, or info hash.";
                return null;
            }

            var settings = SettingsService.Instance.Settings;
            var errors = new List<string>();

            async Task<string> TryProviderAsync(string name, string apiKey, Func<Task<string>> resolve)
            {
                if (string.IsNullOrWhiteSpace(apiKey)) return null;
                try
                {
                    var url = await resolve();
                    if (!string.IsNullOrWhiteSpace(url)) return url;
                    errors.Add($"{name}: no playable link");
                }
                catch (Exception ex)
                {
                    errors.Add($"{name}: {ex.Message}");
                }
                return null;
            }

            // Try every configured provider in order. A failed or uncached provider
            // (including auth errors and timeouts) hands off to the next one, then to P2P.
            string resolved = await TryProviderAsync("Real-Debrid", settings.RealDebridApiKey,
                () => ResolveViaRealDebridAsync(settings.RealDebridApiKey.Trim(), magnet, stream.EffectiveFileIdx));
            if (!string.IsNullOrWhiteSpace(resolved)) return resolved;

            resolved = await TryProviderAsync("TorBox", settings.TorboxApiKey,
                () => ResolveViaTorBoxAsync(settings.TorboxApiKey.Trim(), magnet, stream.EffectiveFileIdx));
            if (!string.IsNullOrWhiteSpace(resolved)) return resolved;

            resolved = await TryProviderAsync("Premiumize", settings.PremiumizeApiKey,
                () => ResolveViaPremiumizeAsync(settings.PremiumizeApiKey.Trim(), magnet));
            if (!string.IsNullOrWhiteSpace(resolved)) return resolved;

            LastResolveError = errors.Count > 0 ? string.Join("; ", errors) : "No debrid provider configured.";
            return null;
        }

        public async Task<bool> TestRealDebridAsync(string apiKey)
        {
            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, "https://api.real-debrid.com/rest/1.0/user"))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
                    var res = await _http.SendAsync(req);
                    return res.IsSuccessStatusCode;
                }
            }
            catch { return false; }
        }

        public async Task<bool> TestTorboxAsync(string apiKey)
        {
            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, "https://api.torbox.app/v1/api/user/me"))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
                    var res = await _http.SendAsync(req);
                    return res.IsSuccessStatusCode;
                }
            }
            catch { return false; }
        }

        public async Task<bool> TestPremiumizeAsync(string apiKey)
        {
            try
            {
                var res = await _http.GetAsync($"https://www.premiumize.me/api/account/info?apikey={Uri.EscapeDataString(apiKey.Trim())}");
                if (!res.IsSuccessStatusCode) return false;
                var json = JObject.Parse(await res.Content.ReadAsStringAsync());
                return string.Equals(json.Value<string>("status"), "success", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private async Task<string> ResolveViaRealDebridAsync(string apiKey, string magnet, int? fileIdx)
        {
            try
            {
                string torrentId;
                using (var addReq = new HttpRequestMessage(HttpMethod.Post, "https://api.real-debrid.com/rest/1.0/torrents/addMagnet"))
                {
                    addReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                    addReq.Content = new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("magnet", magnet) });
                    var addRes = await _http.SendAsync(addReq);
                    if (!addRes.IsSuccessStatusCode) return null;
                    var addJson = JObject.Parse(await addRes.Content.ReadAsStringAsync());
                    torrentId = addJson.Value<string>("id");
                    if (string.IsNullOrWhiteSpace(torrentId)) return null;
                }

                string filesArg = fileIdx.HasValue ? (fileIdx.Value + 1).ToString() : "all";
                using (var selReq = new HttpRequestMessage(HttpMethod.Post, $"https://api.real-debrid.com/rest/1.0/torrents/selectFiles/{torrentId}"))
                {
                    selReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                    selReq.Content = new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("files", filesArg) });
                    await _http.SendAsync(selReq);
                }

                for (int attempt = 0; attempt < 6; attempt++)
                {
                    using (var infoReq = new HttpRequestMessage(HttpMethod.Get, $"https://api.real-debrid.com/rest/1.0/torrents/info/{torrentId}"))
                    {
                        infoReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                        var infoRes = await _http.SendAsync(infoReq);
                        if (!infoRes.IsSuccessStatusCode) break;
                        var infoJson = JObject.Parse(await infoRes.Content.ReadAsStringAsync());
                        var links = infoJson["links"] as JArray;
                        if (links != null && links.Count > 0)
                        {
                            int linkIdx = (fileIdx.HasValue && fileIdx.Value >= 0 && fileIdx.Value < links.Count) ? fileIdx.Value : 0;
                            string restricted = links[linkIdx]?.ToString();
                            if (!string.IsNullOrWhiteSpace(restricted))
                            {
                                using (var unReq = new HttpRequestMessage(HttpMethod.Post, "https://api.real-debrid.com/rest/1.0/unrestrict/link"))
                                {
                                    unReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                                    unReq.Content = new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("link", restricted) });
                                    var unRes = await _http.SendAsync(unReq);
                                    if (unRes.IsSuccessStatusCode)
                                    {
                                        var unJson = JObject.Parse(await unRes.Content.ReadAsStringAsync());
                                        return unJson.Value<string>("download");
                                    }
                                }
                            }
                        }

                        // An uncached torrent stays in "downloading" while Real-Debrid
                        // fetches it from peers. Don't spend the whole poll window here;
                        // fall through quickly to the next provider or P2P streaming.
                        string status = infoJson.Value<string>("status") ?? string.Empty;
                        if (string.Equals(status, "downloading", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(status, "magnet_error", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(status, "error", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(status, "virus", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(status, "dead", StringComparison.OrdinalIgnoreCase))
                        {
                            break;
                        }
                    }
                    await Task.Delay(500);
                }
            }
            catch { }
            return null;
        }

        private async Task<string> ResolveViaTorBoxAsync(string apiKey, string magnet, int? fileIdx)
        {
            try
            {
                using (var form = new MultipartFormDataContent())
                {
                    form.Add(new StringContent(magnet), "magnet");
                    form.Add(new StringContent("true"), "add_only_if_cached");
                    form.Add(new StringContent("false"), "allow_zip");

                    using (var req = new HttpRequestMessage(HttpMethod.Post, "https://api.torbox.app/v1/api/torrents/createtorrent"))
                    {
                        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                        req.Content = form;
                        var res = await _http.SendAsync(req);
                        if (!res.IsSuccessStatusCode) return null;
                        var json = JObject.Parse(await res.Content.ReadAsStringAsync());
                        int? torrentId = json["data"]?.Value<int?>("torrent_id");
                        if (!torrentId.HasValue) return null;

                        string fileParam = fileIdx.HasValue ? $"&file_id={fileIdx.Value}" : "";
                        string dlEndpoint = $"https://api.torbox.app/v1/api/torrents/requestdl?token={Uri.EscapeDataString(apiKey)}&torrent_id={torrentId.Value}{fileParam}&zip_link=false";
                        using (var dlReq = new HttpRequestMessage(HttpMethod.Get, dlEndpoint))
                        {
                            dlReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                            var dlRes = await _http.SendAsync(dlReq);
                            if (dlRes.IsSuccessStatusCode)
                            {
                                var dlJson = JObject.Parse(await dlRes.Content.ReadAsStringAsync());
                                return dlJson.Value<string>("data");
                            }
                        }
                    }
                }
            }
            catch { }
            return null;
        }

        private async Task<string> ResolveViaPremiumizeAsync(string apiKey, string magnet)
        {
            try
            {
                var content = new FormUrlEncodedContent(new[]
                {
                    new KeyValuePair<string, string>("apikey", apiKey),
                    new KeyValuePair<string, string>("src", magnet)
                });
                var res = await _http.PostAsync("https://www.premiumize.me/api/transfer/directdl", content);
                if (!res.IsSuccessStatusCode) return null;
                var json = JObject.Parse(await res.Content.ReadAsStringAsync());
                var files = json["content"] as JArray;
                if (files == null || files.Count == 0) return null;
                var best = files.OfType<JObject>()
                    .OrderByDescending(f => f.Value<long?>("size") ?? 0)
                    .FirstOrDefault();
                return best?.Value<string>("link") ?? best?.Value<string>("stream_link");
            }
            catch { return null; }
        }
    }
}
