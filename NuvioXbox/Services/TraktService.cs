using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace NuvioXbox.Services
{
    public sealed class TraktDeviceCodeInfo
    {
        public string DeviceCode { get; set; }
        public string UserCode { get; set; }
        public string VerificationUrl { get; set; }
        public int ExpiresIn { get; set; }
        public int Interval { get; set; }
    }

    public sealed class TraktService
    {
        public static readonly TraktService Instance = new TraktService();
        private readonly HttpClient _http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        private readonly SemaphoreSlim _refreshLock = new SemaphoreSlim(1, 1);

        private TraktService() { }

        public bool IsConfiguredAndSignedIn =>
            !string.IsNullOrWhiteSpace(SettingsService.Instance.Settings.TraktClientId) &&
            !string.IsNullOrWhiteSpace(SettingsService.Instance.Settings.TraktAccessToken);

        public async Task<TraktDeviceCodeInfo> RequestDeviceCodeAsync(string clientId)
        {
            var payload = JsonConvert.SerializeObject(new { client_id = clientId });
            var res = await _http.PostAsync(
                "https://api.trakt.tv/oauth/device/code",
                new StringContent(payload, Encoding.UTF8, "application/json"));
            if (!res.IsSuccessStatusCode) return null;

            var json = JObject.Parse(await res.Content.ReadAsStringAsync());
            return new TraktDeviceCodeInfo
            {
                DeviceCode = json.Value<string>("device_code"),
                UserCode = json.Value<string>("user_code"),
                VerificationUrl = json.Value<string>("verification_url"),
                ExpiresIn = json.Value<int?>("expires_in") ?? 600,
                Interval = json.Value<int?>("interval") ?? 5
            };
        }

        public async Task<bool> PollDeviceTokenAsync(string clientId, string clientSecret, string deviceCode)
        {
            var payload = JsonConvert.SerializeObject(new
            {
                code = deviceCode,
                client_id = clientId,
                client_secret = clientSecret
            });
            var res = await _http.PostAsync(
                "https://api.trakt.tv/oauth/device/token",
                new StringContent(payload, Encoding.UTF8, "application/json"));

            if (!res.IsSuccessStatusCode) return false;
            var json = JObject.Parse(await res.Content.ReadAsStringAsync());
            string access = json.Value<string>("access_token");
            string refresh = json.Value<string>("refresh_token");
            if (string.IsNullOrWhiteSpace(access)) return false;

            SettingsService.Instance.Settings.TraktClientId = clientId;
            SettingsService.Instance.Settings.TraktClientSecret = clientSecret;
            SettingsService.Instance.Settings.TraktAccessToken = access;
            SettingsService.Instance.Settings.TraktRefreshToken = refresh ?? string.Empty;
            await SettingsService.Instance.SaveSettingsAsync();
            return true;
        }

        public async Task ScrobbleAsync(string action, string contentType, string imdbId, int? season, int? episode, double progressPercent)
        {
            var settings = SettingsService.Instance.Settings;
            if (!settings.TraktScrobblingEnabled || !IsConfiguredAndSignedIn || string.IsNullOrWhiteSpace(imdbId))
                return;

            try
            {
                object body;
                if (string.Equals(contentType, "series", StringComparison.OrdinalIgnoreCase) && season.HasValue && episode.HasValue)
                {
                    body = new
                    {
                        show = new { ids = new { imdb = imdbId } },
                        episode = new { season = season.Value, number = episode.Value },
                        progress = Math.Min(100.0, Math.Max(0.0, progressPercent))
                    };
                }
                else
                {
                    body = new
                    {
                        movie = new { ids = new { imdb = imdbId } },
                        progress = Math.Min(100.0, Math.Max(0.0, progressPercent))
                    };
                }

                string endpoint = $"https://api.trakt.tv/scrobble/{action}";
                string jsonBody = JsonConvert.SerializeObject(body);
                var status = await SendScrobbleOnceAsync(endpoint, jsonBody, settings.TraktClientId, settings.TraktAccessToken);
                if (status == HttpStatusCode.Unauthorized && await RefreshAccessTokenAsync())
                {
                    await SendScrobbleOnceAsync(endpoint, jsonBody, settings.TraktClientId, SettingsService.Instance.Settings.TraktAccessToken);
                }
            }
            catch
            {
                // Non-fatal scrobble error
            }
        }

        private async Task<HttpStatusCode> SendScrobbleOnceAsync(string endpoint, string jsonBody, string clientId, string accessToken)
        {
            using (var req = new HttpRequestMessage(HttpMethod.Post, endpoint))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                req.Headers.Add("trakt-api-version", "2");
                req.Headers.Add("trakt-api-key", clientId);
                req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
                using (var res = await _http.SendAsync(req))
                {
                    return res.StatusCode;
                }
            }
        }

        public async Task<bool> RefreshAccessTokenAsync()
        {
            var settings = SettingsService.Instance.Settings;
            if (string.IsNullOrWhiteSpace(settings.TraktClientId) ||
                string.IsNullOrWhiteSpace(settings.TraktClientSecret) ||
                string.IsNullOrWhiteSpace(settings.TraktRefreshToken))
            {
                return false;
            }

            await _refreshLock.WaitAsync();
            try
            {
                var payload = JsonConvert.SerializeObject(new
                {
                    refresh_token = settings.TraktRefreshToken,
                    client_id = settings.TraktClientId,
                    client_secret = settings.TraktClientSecret,
                    redirect_uri = "urn:ietf:wg:oauth:2.0:oob",
                    grant_type = "refresh_token"
                });

                using (var res = await _http.PostAsync(
                    "https://api.trakt.tv/oauth/token",
                    new StringContent(payload, Encoding.UTF8, "application/json")))
                {
                    if (!res.IsSuccessStatusCode) return false;
                    var json = JObject.Parse(await res.Content.ReadAsStringAsync());
                    string access = json.Value<string>("access_token");
                    string refresh = json.Value<string>("refresh_token");
                    if (string.IsNullOrWhiteSpace(access)) return false;

                    settings.TraktAccessToken = access;
                    if (!string.IsNullOrWhiteSpace(refresh))
                    {
                        settings.TraktRefreshToken = refresh;
                    }
                    await SettingsService.Instance.SaveSettingsAsync();
                    return true;
                }
            }
            catch
            {
                return false;
            }
            finally
            {
                _refreshLock.Release();
            }
        }
    }
}
