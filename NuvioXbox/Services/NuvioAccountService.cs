using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NuvioXbox.Helpers;
using NuvioXbox.Models;
using Windows.Storage;

namespace NuvioXbox.Services
{
    /// <summary>
    /// Nuvio account sign-in, profiles and per-profile addon sync against the
    /// hosted Nuvio backend (Supabase). Sign-in uses the TV device-code flow:
    /// the TV shows a code/QR, the user approves it on their phone, and the
    /// app exchanges the approved code for a session.
    /// </summary>
    public sealed class NuvioAccountService
    {
        public static readonly NuvioAccountService Instance = new NuvioAccountService();

        private const string BackendUrl = "https://api.nuvio.tv";
        // Public publishable (anon) client key for the hosted Nuvio backend.
        // This is a browser-public identifier, not a secret; row-level
        // security on the server protects account data.
        private const string PublishableKey =
            "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJyb2xlIjoiYW5vbiIsImlzcyI6InN1cGFiYXNlIiwiaWF0IjoxNzgxNTIxMzQ2LCJleHAiOjE5MzkyMDEzNDZ9.tmQaj682pwzehpqlgCDMnySOqiUvpgRbrE43T4VJpDI";
        private const string LinkUrl = "https://nuvio.tv/link";

        private readonly HttpClient _http = AppInfo.CreateHttpClient(TimeSpan.FromSeconds(30));
        private readonly SemaphoreSlim _refreshLock = new SemaphoreSlim(1, 1);
        private bool _initialized;
        private bool _applyingRemote;
        private int _pushVersion;

        private string _accessToken;
        private string _refreshToken;
        private long _expiresAtMs;
        private string _email;

        private string _deviceCode;
        private string _deviceNonce;
        private int _pollSeconds = 3;

        public event EventHandler AccountChanged;

        public bool IsSignedIn => !string.IsNullOrEmpty(_refreshToken);
        public string Email => _email;
        public List<NuvioProfile> Profiles { get; private set; } = new List<NuvioProfile>();
        public int ActiveProfileIndex { get; private set; } = 1;
        public bool ProfilePickedThisRun { get; set; }

        public NuvioProfile ActiveProfile =>
            Profiles.FirstOrDefault(p => p.ProfileIndex == ActiveProfileIndex);

        private NuvioAccountService() { }

        private static ApplicationDataContainer LocalSettings =>
            ApplicationData.Current.LocalSettings;

        public void Initialize()
        {
            if (_initialized) return;
            _initialized = true;

            var values = LocalSettings.Values;
            _accessToken = values["nuvio.accessToken"] as string;
            _refreshToken = values["nuvio.refreshToken"] as string;
            _email = values["nuvio.email"] as string;
            if (values["nuvio.expiresAtMs"] is long expires) _expiresAtMs = expires;
            if (values["nuvio.activeProfile"] is int active && active > 0) ActiveProfileIndex = active;

            string profilesJson = values["nuvio.profiles"] as string;
            if (!string.IsNullOrWhiteSpace(profilesJson))
            {
                try
                {
                    Profiles = JsonConvert.DeserializeObject<List<NuvioProfile>>(profilesJson)
                               ?? new List<NuvioProfile>();
                }
                catch
                {
                    Profiles = new List<NuvioProfile>();
                }
            }

            SettingsService.Instance.AddonsChanged += OnLocalAddonsChanged;
        }

        // ---------- Sign-in ----------

        public async Task<DeviceLoginInfo> StartDeviceLoginAsync()
        {
            _deviceNonce = Guid.NewGuid().ToString();
            var rows = await RpcAsync("start_device_login_session", new JObject
            {
                ["p_device_nonce"] = _deviceNonce,
                ["p_redirect_base_url"] = LinkUrl,
                ["p_device_name"] = "Nuvio DR (Xbox)",
                ["p_device_type"] = "tv"
            }, anonymous: true) as JArray;

            var started = rows?.FirstOrDefault() as JObject;
            _deviceCode = started?.Value<string>("device_code");
            string userCode = started?.Value<string>("user_code");
            if (string.IsNullOrEmpty(_deviceCode) || string.IsNullOrEmpty(userCode))
                throw new InvalidOperationException("Could not start sign-in.");

            int poll = started.Value<int?>("poll_interval_seconds") ?? 3;
            _pollSeconds = Math.Min(10, Math.Max(2, poll));

            string code = new string(userCode.ToUpperInvariant()
                .Where(char.IsLetterOrDigit).ToArray());
            if (code.Length > 6) code = code.Substring(0, 6);

            return new DeviceLoginInfo
            {
                UserCode = code.Length > 3 ? code.Substring(0, 3) + "-" + code.Substring(3) : code,
                VerificationUrl = started.Value<string>("verification_uri_complete"),
                LinkUrl = LinkUrl
            };
        }

        /// <summary>Polls until the user approves the code, then signs in.</summary>
        public async Task WaitForDeviceLoginAsync(CancellationToken cancellationToken)
        {
            for (int attempt = 0; attempt < 120; attempt++)
            {
                await Task.Delay(TimeSpan.FromSeconds(_pollSeconds), cancellationToken);

                string status = null;
                try
                {
                    var rows = await RpcAsync("poll_tv_login_session", new JObject
                    {
                        ["p_code"] = _deviceCode,
                        ["p_device_nonce"] = _deviceNonce
                    }, anonymous: true) as JArray;
                    status = (rows?.FirstOrDefault() as JObject)?.Value<string>("status")
                        ?.ToLowerInvariant();
                }
                catch (OperationCanceledException) { throw; }
                catch
                {
                    continue;
                }

                if (status == "pending") continue;
                if (status != "approved")
                    throw new InvalidOperationException("This code expired. Try again.");

                var data = await RequestJsonAsync(HttpMethod.Post,
                    BackendUrl + "/functions/v1/tv-logins-exchange",
                    new JObject
                    {
                        ["code"] = _deviceCode,
                        ["device_nonce"] = _deviceNonce
                    }, token: null) as JObject;

                SaveSession(data);
                await AfterSignInAsync();
                return;
            }

            throw new InvalidOperationException("This code expired. Try again.");
        }

        public async Task SignInWithEmailAsync(string email, string password)
        {
            var data = await RequestJsonAsync(HttpMethod.Post,
                BackendUrl + "/auth/v1/token?grant_type=password",
                new JObject
                {
                    ["email"] = (email ?? string.Empty).Trim(),
                    ["password"] = password ?? string.Empty
                }, token: null) as JObject;

            SaveSession(data);
            await AfterSignInAsync();
        }

        public async Task SignOutAsync()
        {
            if (IsSignedIn && !string.IsNullOrEmpty(_accessToken))
            {
                try
                {
                    await RequestJsonAsync(HttpMethod.Post,
                        BackendUrl + "/auth/v1/logout", null, _accessToken);
                }
                catch
                {
                    // Best effort; local sign-out proceeds either way.
                }
            }

            _accessToken = null;
            _refreshToken = null;
            _email = null;
            _expiresAtMs = 0;
            Profiles = new List<NuvioProfile>();
            ActiveProfileIndex = 1;
            ProfilePickedThisRun = false;

            var values = LocalSettings.Values;
            values.Remove("nuvio.accessToken");
            values.Remove("nuvio.refreshToken");
            values.Remove("nuvio.expiresAtMs");
            values.Remove("nuvio.email");
            values.Remove("nuvio.profiles");
            values.Remove("nuvio.activeProfile");

            await SettingsService.Instance.SwitchProfileAsync(1);
            AccountChanged?.Invoke(this, EventArgs.Empty);
        }

        private async Task AfterSignInAsync()
        {
            try { await PullProfilesAsync(); } catch { }
            if (Profiles.Count > 0 && Profiles.All(p => p.ProfileIndex != ActiveProfileIndex))
            {
                ActiveProfileIndex = Profiles[0].ProfileIndex;
                LocalSettings.Values["nuvio.activeProfile"] = ActiveProfileIndex;
            }
            await SettingsService.Instance.SwitchProfileAsync(ActiveProfileIndex);
            try { await PullProfileAddonsAsync(); } catch { }
            try { await PullAndMergeWatchProgressAsync(); } catch { }
            try { await CollectionService.Instance.ReloadForActiveProfileAsync(); } catch { }
            AccountChanged?.Invoke(this, EventArgs.Empty);
        }

        private void SaveSession(JObject data)
        {
            if (data == null) throw new InvalidOperationException("Sign-in failed.");
            _accessToken = data.Value<string>("access_token");
            _refreshToken = data.Value<string>("refresh_token");
            long expiresIn = data.Value<long?>("expires_in") ?? 3600;
            _expiresAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + expiresIn * 1000;
            _email = (data["user"] as JObject)?.Value<string>("email") ?? _email;

            var values = LocalSettings.Values;
            values["nuvio.accessToken"] = _accessToken;
            values["nuvio.refreshToken"] = _refreshToken;
            values["nuvio.expiresAtMs"] = _expiresAtMs;
            values["nuvio.email"] = _email;
        }

        private async Task<string> AccessTokenAsync()
        {
            if (!IsSignedIn) throw new InvalidOperationException("Not signed in.");
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (!string.IsNullOrEmpty(_accessToken) && _expiresAtMs - now > 60000)
                return _accessToken;

            await _refreshLock.WaitAsync();
            try
            {
                if (!IsSignedIn) throw new InvalidOperationException("Not signed in.");
                now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if (!string.IsNullOrEmpty(_accessToken) && _expiresAtMs - now > 60000)
                    return _accessToken;

                var data = await RequestJsonAsync(HttpMethod.Post,
                    BackendUrl + "/auth/v1/token?grant_type=refresh_token",
                    new JObject { ["refresh_token"] = _refreshToken },
                    token: null) as JObject;
                SaveSession(data);
                return _accessToken;
            }
            catch (HttpRequestException)
            {
                // Refresh token rejected: session is gone, sign in again.
                _accessToken = null;
                _refreshToken = null;
                var values = LocalSettings.Values;
                values.Remove("nuvio.accessToken");
                values.Remove("nuvio.refreshToken");
                AccountChanged?.Invoke(this, EventArgs.Empty);
                throw;
            }
            finally
            {
                _refreshLock.Release();
            }
        }

        // ---------- Profiles ----------

        public async Task<List<NuvioProfile>> PullProfilesAsync()
        {
            var rows = await RpcAsync("sync_pull_profiles", new JObject()) as JArray;
            var profiles = new List<NuvioProfile>();
            if (rows != null)
            {
                foreach (var token in rows.OfType<JObject>())
                {
                    profiles.Add(new NuvioProfile
                    {
                        ProfileIndex = token.Value<int?>("profile_index") ?? 1,
                        Name = token.Value<string>("name"),
                        AvatarColorHex = token.Value<string>("avatar_color_hex"),
                        AvatarId = token.Value<string>("avatar_id"),
                        AvatarUrl = ImageUrlHelper.SanitizeHttpUrl(token.Value<string>("avatar_url")),
                        PinEnabled = token.Value<bool?>("pin_enabled") ?? false,
                        UsesPrimaryAddons = token.Value<bool?>("uses_primary_addons") ?? false
                    });
                }
            }

            if (profiles.Any(p => string.IsNullOrWhiteSpace(p.AvatarUrl) && !string.IsNullOrWhiteSpace(p.AvatarId)))
            {
                await ResolveProfileAvatarUrlsAsync(profiles);
            }

            profiles.Sort((a, b) => a.ProfileIndex.CompareTo(b.ProfileIndex));
            Profiles = profiles;
            LocalSettings.Values["nuvio.profiles"] = JsonConvert.SerializeObject(Profiles);
            AccountChanged?.Invoke(this, EventArgs.Empty);
            return Profiles;
        }

        private async Task ResolveProfileAvatarUrlsAsync(List<NuvioProfile> profiles)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string publicBase = BackendUrl + "/storage/v1/object/public/avatars/";

            try
            {
                var standardRows = await RpcAsync("get_avatar_catalog", new JObject()) as JArray;
                AddCatalogEntries(standardRows, publicBase, map);
            }
            catch
            {
            }

            if (profiles.Any(p => string.IsNullOrWhiteSpace(p.AvatarUrl)
                                  && !string.IsNullOrWhiteSpace(p.AvatarId)
                                  && !map.ContainsKey(p.AvatarId)))
            {
                try
                {
                    var memberRows = await RpcAsync("get_member_profile_avatar_catalog", new JObject()) as JArray;
                    AddCatalogEntries(memberRows, publicBase, map);
                }
                catch
                {
                }
            }

            foreach (var p in profiles)
            {
                if (string.IsNullOrWhiteSpace(p.AvatarUrl)
                    && !string.IsNullOrWhiteSpace(p.AvatarId)
                    && map.TryGetValue(p.AvatarId, out var resolved))
                {
                    p.AvatarUrl = resolved;
                }
            }
        }

        private static void AddCatalogEntries(JArray rows, string publicBase, Dictionary<string, string> map)
        {
            if (rows == null) return;
            foreach (var row in rows.OfType<JObject>())
            {
                string id = row.Value<string>("id");
                string storagePath = row.Value<string>("storage_path");
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(storagePath)) continue;

                string trimmed = storagePath.Trim();
                string url = (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                              || trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    ? trimmed
                    : publicBase + trimmed.TrimStart('/');
                string safe = ImageUrlHelper.SanitizeHttpUrl(url);
                if (safe != null) map[id] = safe;
            }
        }

        public async Task<PinVerifyResult> VerifyProfilePinAsync(int profileIndex, string pin)
        {
            var rows = await RpcAsync("verify_profile_pin", new JObject
            {
                ["p_profile_id"] = profileIndex,
                ["p_pin"] = pin ?? string.Empty
            }) as JArray;
            var row = rows?.FirstOrDefault() as JObject;
            return new PinVerifyResult
            {
                Unlocked = row?.Value<bool?>("unlocked") ?? false,
                Message = row?.Value<string>("message"),
                RetryAfterSeconds = row?.Value<int?>("retry_after_seconds") ?? 0
            };
        }

        public async Task SetActiveProfileAsync(int profileIndex)
        {
            ActiveProfileIndex = profileIndex;
            LocalSettings.Values["nuvio.activeProfile"] = profileIndex;
            await SettingsService.Instance.SwitchProfileAsync(profileIndex);
            AccountChanged?.Invoke(this, EventArgs.Empty);
            await PullProfileAddonsAsync();
            await PullAndMergeWatchProgressAsync();
            try { await CollectionService.Instance.ReloadForActiveProfileAsync(); } catch { }
        }

        private int AddonsProfileIndex()
        {
            var profile = ActiveProfile;
            return profile != null && profile.UsesPrimaryAddons ? 1 : ActiveProfileIndex;
        }

        // ---------- Per-profile addons ----------

        public async Task PullProfileAddonsAsync()
        {
            if (!IsSignedIn) return;
            string token = await AccessTokenAsync();
            string url = BackendUrl + "/rest/v1/addons" +
                         "?select=url,name,enabled,sort_order" +
                         "&profile_id=eq." + AddonsProfileIndex() +
                         "&order=sort_order.asc";
            var rows = await RequestJsonAsync(HttpMethod.Get, url, null, token) as JArray;
            if (rows == null || rows.Count == 0) return; // Keep local list.

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var addons = new List<InstalledAddonConfig>();
            foreach (var row in rows.OfType<JObject>())
            {
                string addonUrl = row.Value<string>("url");
                if (string.IsNullOrWhiteSpace(addonUrl)) continue;
                string canonical = SettingsService.CanonicalizeAddonUrl(addonUrl);
                if (string.IsNullOrWhiteSpace(canonical) || !seen.Add(canonical)) continue;
                addons.Add(new InstalledAddonConfig
                {
                    Url = canonical,
                    Enabled = row.Value<bool?>("enabled") ?? true
                });
            }

            if (addons.Count == 0) return;
            _applyingRemote = true;
            try
            {
                await SettingsService.Instance.ReplaceAddonsAsync(addons);
            }
            finally
            {
                _applyingRemote = false;
            }
        }

        // ---------- Collections cloud sync ----------

        /// <summary>
        /// Pulls the raw collections_json array for a profile (sync_pull_collections).
        /// Returns null when the profile has no collection row.
        /// </summary>
        public async Task<JArray> PullCollectionsRawAsync(int profileIndex)
        {
            if (!IsSignedIn) return null;
            var rows = await RpcAsync("sync_pull_collections", new JObject
            {
                ["p_profile_id"] = profileIndex
            }) as JArray;
            if (rows == null || rows.Count == 0) return null;
            var blob = rows.FirstOrDefault() as JObject;
            if (blob == null) return null;
            return blob["collections_json"] as JArray;
        }

        // ---------- Watch progress cloud sync (mirrors upstream
        // WatchProgressSyncService snapshot pull/push) ----------

        public async Task PullAndMergeWatchProgressAsync()
        {
            if (!IsSignedIn) return;
            try
            {
                int profileId = ActiveProfileIndex;
                var rows = await RpcAsync("sync_pull_watch_progress", new JObject
                {
                    ["p_profile_id"] = profileId
                }) as JArray;
                if (rows == null || rows.Count == 0) return;

                var remote = new List<WatchProgressItem>();
                foreach (var row in rows.OfType<JObject>())
                {
                    string contentId = row.Value<string>("content_id");
                    if (string.IsNullOrWhiteSpace(contentId)) continue;
                    long lastWatchedMs = row.Value<long?>("last_watched") ?? 0;
                    remote.Add(new WatchProgressItem
                    {
                        ContentId = contentId,
                        ContentType = row.Value<string>("content_type") ?? "movie",
                        VideoId = row.Value<string>("video_id") ?? string.Empty,
                        Season = row.Value<int?>("season"),
                        Episode = row.Value<int?>("episode"),
                        PositionMs = row.Value<long?>("position") ?? 0,
                        DurationMs = row.Value<long?>("duration") ?? 0,
                        LastWatchedUtc = lastWatchedMs > 0
                            ? DateTimeOffset.FromUnixTimeMilliseconds(lastWatchedMs)
                            : DateTimeOffset.UtcNow,
                        Title = string.Empty
                    });
                }

                var needsMeta = await SettingsService.Instance
                    .MergeRemoteWatchProgressAsync(remote, profileId);
                try { P2PDiagnostics.Log($"[sync] watch progress pulled={remote.Count} new={needsMeta.Count}"); } catch { }

                if (needsMeta.Count > 0)
                {
                    int enriched = 0;
                    foreach (var item in needsMeta.Take(20))
                    {
                        try
                        {
                            var meta = await AddonService.Instance.GetMetaAsync(item.ContentType, item.ContentId);
                            if (meta != null)
                            {
                                item.Title = meta.Name ?? item.Title;
                                item.Poster = meta.Poster ?? item.Poster;
                                item.Backdrop = meta.DisplayBackdrop ?? item.Backdrop;
                                enriched++;
                            }
                        }
                        catch { }
                    }
                    if (enriched > 0)
                    {
                        await SettingsService.Instance.SaveWatchProgressAsync();
                    }
                }
            }
            catch (Exception ex)
            {
                try { P2PDiagnostics.Log($"[sync] watch progress pull failed {ex.Message}"); } catch { }
            }
        }

        public async Task PushWatchProgressAsync(IEnumerable<WatchProgressItem> entries, int profileId)
        {
            try
            {
                if (!IsSignedIn || entries == null) return;

                var payload = new JArray();
                foreach (var p in entries)
                {
                    if (p == null || string.IsNullOrWhiteSpace(p.ContentId)) continue;
                    if (p.PositionMs <= 1 && p.DurationMs > 0 && p.DurationMs <= 1) continue;

                    var obj = new JObject
                    {
                        ["content_id"] = p.ContentId,
                        ["content_type"] = p.ContentType,
                        ["video_id"] = p.VideoId ?? string.Empty,
                        ["position"] = p.PositionMs,
                        ["duration"] = p.DurationMs,
                        ["last_watched"] = p.LastWatchedUtc.ToUnixTimeMilliseconds(),
                        ["progress_key"] = SettingsService.ProgressKeyFor(p)
                    };
                    if (p.Season.HasValue) obj["season"] = p.Season.Value;
                    if (p.Episode.HasValue) obj["episode"] = p.Episode.Value;
                    payload.Add(obj);
                }
                if (payload.Count == 0) return;

                await RpcAsync("sync_push_watch_progress", new JObject
                {
                    ["p_entries"] = payload,
                    ["p_profile_id"] = profileId,
                    ["p_origin_client_id"] = ClientId()
                });
            }
            catch (Exception ex)
            {
                try { P2PDiagnostics.Log($"[sync] watch progress push failed {ex.Message}"); } catch { }
            }
        }

        public async Task DeleteWatchProgressAsync(IEnumerable<string> keys, int profileId)
        {
            try
            {
                if (!IsSignedIn || keys == null) return;

                var payload = new JArray();
                foreach (var key in keys.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (!string.IsNullOrWhiteSpace(key)) payload.Add(key);
                }
                if (payload.Count == 0) return;

                await RpcAsync("sync_delete_watch_progress", new JObject
                {
                    ["p_keys"] = payload,
                    ["p_profile_id"] = profileId,
                    ["p_origin_client_id"] = ClientId()
                });
            }
            catch (Exception ex)
            {
                try { P2PDiagnostics.Log($"[sync] watch progress delete failed {ex.Message}"); } catch { }
            }
        }

        private void OnLocalAddonsChanged(object sender, EventArgs e)
        {
            if (_applyingRemote || !IsSignedIn) return;
            if (AddonsProfileIndex() != ActiveProfileIndex) return;
            int version = ++_pushVersion;
            var ignored = PushAddonsDebouncedAsync(version);
        }

        private async Task PushAddonsDebouncedAsync(int version)
        {
            try
            {
                await Task.Delay(1500);
                if (version != _pushVersion || !IsSignedIn) return;

                var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    foreach (var addon in await AddonService.Instance.GetInstalledAddonsAsync())
                    {
                        names[SettingsService.CanonicalizeAddonUrl(addon.BaseUrl)] = addon.Name;
                    }
                }
                catch { }

                var payload = new JArray();
                var local = SettingsService.Instance.Addons.ToList();
                for (int i = 0; i < local.Count; i++)
                {
                    string canonical = SettingsService.CanonicalizeAddonUrl(local[i].Url);
                    payload.Add(new JObject
                    {
                        ["url"] = canonical,
                        ["name"] = names.TryGetValue(canonical, out string name) ? name : null,
                        ["enabled"] = local[i].Enabled,
                        ["sort_order"] = i
                    });
                }

                await RpcAsync("sync_push_addons", new JObject
                {
                    ["p_profile_id"] = ActiveProfileIndex,
                    ["p_addons"] = payload,
                    ["p_origin_client_id"] = ClientId()
                });
            }
            catch
            {
                // Push is best effort; the next local change retries.
            }
        }

        private string ClientId()
        {
            var values = LocalSettings.Values;
            string id = values["nuvio.syncClientId"] as string;
            if (string.IsNullOrEmpty(id))
            {
                id = "nuvio-dr-xbox-" + Guid.NewGuid().ToString("N");
                values["nuvio.syncClientId"] = id;
            }
            return id;
        }

        // ---------- HTTP ----------

        private async Task<JToken> RpcAsync(string name, JObject parameters, bool anonymous = false)
        {
            string token = anonymous ? null : await AccessTokenAsync();
            return await RequestJsonAsync(HttpMethod.Post,
                BackendUrl + "/rest/v1/rpc/" + name, parameters, token);
        }

        private async Task<JToken> RequestJsonAsync(HttpMethod method, string url, JObject body, string token)
        {
            for (int attempt = 0; ; attempt++)
            {
                using (var request = new HttpRequestMessage(method, url))
                {
                    request.Headers.TryAddWithoutValidation("apikey", PublishableKey);
                    request.Headers.TryAddWithoutValidation("Authorization",
                        "Bearer " + (string.IsNullOrEmpty(token) ? PublishableKey : token));
                    request.Headers.TryAddWithoutValidation("X-Client-Info", "nuvio-dr-xbox/1.4");
                    if (body != null)
                    {
                        request.Content = new StringContent(
                            body.ToString(Formatting.None), Encoding.UTF8, "application/json");
                    }

                    using (var response = await _http.SendAsync(request))
                    {
                        string text = await response.Content.ReadAsStringAsync();

                        if ((int)response.StatusCode == 429 && attempt < 2)
                        {
                            int waitSeconds = 5;
                            if (response.Headers.RetryAfter?.Delta != null)
                                waitSeconds = (int)Math.Min(30,
                                    response.Headers.RetryAfter.Delta.Value.TotalSeconds);
                            await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, waitSeconds)));
                            continue;
                        }

                        if (!response.IsSuccessStatusCode)
                        {
                            string detail = text;
                            try
                            {
                                var error = JObject.Parse(text);
                                detail = error.Value<string>("message")
                                         ?? error.Value<string>("error_description")
                                         ?? error.Value<string>("error")
                                         ?? text;
                            }
                            catch { }
                            throw new HttpRequestException(
                                $"Nuvio server error {(int)response.StatusCode}: {detail}");
                        }

                        if (string.IsNullOrWhiteSpace(text)) return null;
                        return JToken.Parse(text);
                    }
                }
            }
        }
    }
}
