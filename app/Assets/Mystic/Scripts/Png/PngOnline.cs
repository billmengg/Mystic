using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using UnityEngine;

namespace Mystic
{
    [Serializable] public class PngPerson { public string id = "", name = ""; }
    [Serializable] public class PngFriend : PngPerson { public bool sharing, online; public int version; }

    [Serializable]
    public class PngMe
    {
        public string id = "", name = "", code = "";
        public bool share;
        public List<string> pictures = new List<string>(), watchers = new List<string>();
        public List<PngFriend> friends = new List<PngFriend>();
        public List<PngPerson> incoming = new List<PngPerson>(), outgoing = new List<PngPerson>();
    }

    [Serializable] class PngLook { public int version; public List<PngExpression> expressions = new List<PngExpression>(); }
    [Serializable] class PngAccount { public string server = "", token = "", uploaded = ""; }

    class PngServerException : Exception
    {
        public readonly int Status;
        public PngServerException(int status, string message) : base(message) => Status = status;
    }

    /// <summary>
    /// Friends: signs in to the relay (relay/ in this repository), sends when you're talking and which expression
    /// you're on, uploads your pictures while sharing is on, and puts friends' PNGtubers on your screen.
    /// Everything runs on Unity's main thread; the awaits come back to it.
    /// </summary>
    public class PngOnline : MonoBehaviour
    {
        /// <summary>The deployed relay's address. Until there is one, release builds have no Friends tab.</summary>
        public const string DefaultRelay = "https://mystic-png-relay.mysticappvt.workers.dev";

        public PngConfig config;
        public PngAvatar avatar;
        public string suffix = "";
        public string serverOverride, testUser;

        public PngMe Me { get; private set; }
        public bool Connected => _socket != null && _socket.State == WebSocketState.Open;
        public bool SignedIn => _account.token.Length > 0 && _account.server == Server;
        public bool SigningIn => _signIn != null;
        public string Message { get; private set; } = "";
        public bool CanChangeServer => string.IsNullOrEmpty(serverOverride) && DefaultRelay.Length == 0;

        /// <summary>The relay's address, or "" if none usable. Plain http is only accepted on this PC.</summary>
        public string Server
        {
            get
            {
                var text = !string.IsNullOrEmpty(serverOverride) ? serverOverride
                    : !string.IsNullOrEmpty(config.relayUrl) ? config.relayUrl : DefaultRelay;
                if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri)) return "";
                bool local = uri.IsLoopback;
                if (uri.Scheme != "https" && !(uri.Scheme == "http" && local)) return "";
                return uri.GetLeftPart(UriPartial.Authority);
            }
        }

        class Remote
        {
            public bool online, talking;
            public int expr;
        }

        class Shown
        {
            public PngAvatar avatar;
            public int version = -1;
            public bool loading;
            public float retryAt;
        }

        const int MaxOnScreen = 8, PictureLimit = 512 * 1024;
        static readonly Regex UserId = new Regex("^[a-z0-9]{1,40}$"), Hash = new Regex("^[0-9a-f]{64}$");

        readonly HttpClient _http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            { Timeout = TimeSpan.FromSeconds(20) };
        readonly Dictionary<string, Remote> _remote = new Dictionary<string, Remote>();
        readonly Dictionary<string, Shown> _shown = new Dictionary<string, Shown>();
        readonly SemaphoreSlim _sending = new SemaphoreSlim(1, 1);

        PngAccount _account = new PngAccount();
        ClientWebSocket _socket;
        CancellationTokenSource _session, _signIn;
        string _sentState, _watching, _lookSeen;
        float _nextState, _nextPing, _nextLookCheck, _lookChangedAt;
        bool _refreshing, _refreshAgain, _uploading;

        string AccountPath => Path.Combine(Application.persistentDataPath, $"png-account{suffix}.json");
        string CacheFolder => Path.Combine(Application.persistentDataPath, $"friends{suffix}");

        void Start()
        {
            try
            {
                if (File.Exists(AccountPath))
                    _account = JsonConvert.DeserializeObject<PngAccount>(File.ReadAllText(AccountPath)) ?? new PngAccount();
            }
            catch (Exception e) { Debug.LogWarning($"[Mystic PNG] Could not read the sign-in: {e.Message}"); }
            if (SignedIn) Run();
            else if (!string.IsNullOrEmpty(testUser) && Server.Length > 0) SignIn();
        }

        void OnDestroy() => Stop();

        // ------------------------------------------------------------------ sign-in

        static string Base64Url(byte[] bytes) =>
            Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        public async void SignIn()
        {
            if (_signIn != null) return;
            var server = Server;
            if (server.Length == 0) return;
            _signIn = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            Message = "";
            TcpListener listener = null;
            try
            {
                var random = new byte[32];
                using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(random);
                var verifier = Base64Url(random);
                string challenge;
                using (var sha = SHA256.Create()) challenge = Base64Url(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));

                string code;
                if (!string.IsNullOrEmpty(testUser) && new Uri(server).IsLoopback)
                {
                    // Test sign-in against a relay on this PC; no browser involved.
                    var reply = await _http.GetAsync(
                        $"{server}/auth/dev?port=5000&challenge={challenge}&name={Uri.EscapeDataString(testUser)}", _signIn.Token);
                    code = CodeIn(reply.Headers.Location?.Query);
                }
                else
                {
                    listener = new TcpListener(IPAddress.Loopback, 0);
                    listener.Start();
                    int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                    Application.OpenURL($"{server}/auth/start?port={port}&challenge={challenge}");
                    code = await Receive(listener, _signIn.Token);
                }
                if (code == null) throw new Exception("The sign-in didn't come back. Try again.");

                var body = JsonConvert.SerializeObject(new { code, verifier });
                var response = await _http.PostAsync(server + "/auth/token",
                    new StringContent(body, Encoding.UTF8, "application/json"), _signIn.Token);
                var text = await response.Content.ReadAsStringAsync();
                if (!response.IsSuccessStatusCode) throw new Exception("The server refused the sign-in. Try again.");
                var token = JsonConvert.DeserializeAnonymousType(text, new { token = "" }).token;
                _account = new PngAccount { server = server, token = token };
                SaveAccount();
                Run();
            }
            catch (Exception e)
            {
                Message = _signIn != null && _signIn.IsCancellationRequested ? "Sign-in cancelled." : "Couldn't sign in.";
                Debug.LogWarning($"[Mystic PNG] Sign-in failed: {e.Message}");
            }
            finally
            {
                listener?.Stop();
                _signIn?.Dispose();
                _signIn = null;
            }
        }

        public void CancelSignIn() => _signIn?.Cancel();

        static string CodeIn(string query)
        {
            var match = Regex.Match(query ?? "", "[?&]code=([A-Za-z0-9_-]{43})(&|$)");
            return match.Success ? match.Groups[1].Value : null;
        }

        // Waits for the browser to come back to 127.0.0.1 with the one-time code.
        static async Task<string> Receive(TcpListener listener, CancellationToken cancel)
        {
            using (cancel.Register(listener.Stop))
                while (true)
                {
                    using var client = await listener.AcceptTcpClientAsync();
                    using var stream = client.GetStream();
                    var buffer = new byte[2048];
                    var read = stream.ReadAsync(buffer, 0, buffer.Length);
                    if (await Task.WhenAny(read, Task.Delay(3000, cancel)) != read) continue;
                    var line = Encoding.ASCII.GetString(buffer, 0, read.Result).Split('\r', '\n')[0];
                    var code = line.StartsWith("GET /?") ? CodeIn(line.Split(' ')[1].Substring(1)) : null;
                    var page = code != null ? "Signed in. You can close this tab and go back to Mystic PNG." : "Not found.";
                    var reply = Encoding.UTF8.GetBytes($"HTTP/1.1 {(code != null ? "200 OK" : "404 Not Found")}\r\n" +
                        $"Content-Type: text/plain; charset=utf-8\r\nContent-Length: {page.Length}\r\nConnection: close\r\n\r\n{page}");
                    await stream.WriteAsync(reply, 0, reply.Length);
                    if (code != null) return code;
                }
        }

        void SaveAccount()
        {
            try { File.WriteAllText(AccountPath, JsonConvert.SerializeObject(_account)); }
            catch (Exception e) { Debug.LogWarning($"[Mystic PNG] Could not save the sign-in: {e.Message}"); }
        }

        public async void SignOut()
        {
            var request = Call(HttpMethod.Post, "/me/signout", new { });
            Forget();
            try { await request; } catch (Exception e) { Debug.LogWarning($"[Mystic PNG] Sign-out: {e.Message}"); }
        }

        public async void DeleteAccount()
        {
            try
            {
                await Call(HttpMethod.Delete, "/me");
                Forget();
                config.onScreen.Clear();
                Message = "Your account was deleted.";
            }
            catch (Exception e) { Failed(e); }
        }

        void Forget()
        {
            Stop();
            _account = new PngAccount();
            SaveAccount();
            Me = null;
            Message = "";
            try { if (Directory.Exists(CacheFolder)) Directory.Delete(CacheFolder, true); }
            catch (Exception e) { Debug.LogWarning($"[Mystic PNG] Could not clear friends' pictures: {e.Message}"); }
        }

        void Stop()
        {
            _session?.Cancel();
            _session = null;
            _socket?.Abort();
            _socket = null;
            _remote.Clear();
            foreach (var shown in _shown.Values)
                if (shown.avatar != null) Destroy(shown.avatar.gameObject);
            _shown.Clear();
        }

        // ------------------------------------------------------------------ requests

        async Task<byte[]> Send(HttpMethod method, string path, HttpContent content)
        {
            if (!SignedIn) throw new PngServerException(401, "Sign in first.");
            using var request = new HttpRequestMessage(method, _account.server + path) { Content = content };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _account.token);
            using var response = await _http.SendAsync(request);
            var bytes = await response.Content.ReadAsByteArrayAsync();
            if (response.IsSuccessStatusCode) return bytes;
            string error = null;
            try { error = JsonConvert.DeserializeAnonymousType(Encoding.UTF8.GetString(bytes), new { error = "" })?.error; }
            catch (JsonException) { }
            throw new PngServerException((int)response.StatusCode, error ?? "The server had a problem.");
        }

        async Task<string> Call(HttpMethod method, string path, object body = null)
        {
            var content = body == null ? null
                : new StringContent(JsonConvert.SerializeObject(body), Encoding.UTF8, "application/json");
            return Encoding.UTF8.GetString(await Send(method, path, content));
        }

        void Failed(Exception e)
        {
            if (e is PngServerException { Status: 401 })
            {
                Forget();
                Message = "You were signed out. Sign in again.";
                return;
            }
            Message = e is PngServerException ? e.Message : "Can't reach the friends server.";
            Debug.LogWarning($"[Mystic PNG] Friends: {e.Message}");
        }

        // An action that answers with the new account state.
        async void Act(HttpMethod method, string path, object body)
        {
            try
            {
                var text = await Call(method, path, body);
                Message = "";
                Apply(text);
            }
            catch (Exception e) { Failed(e); }
        }

        public void SetShare(bool share)
        {
            if (Me == null) return;
            Me.share = share;
            _sentState = null;
            _lookSeen = null;
            Act(HttpMethod.Put, "/me/share", new { share });
        }

        public void NewCode() => Act(HttpMethod.Post, "/me/newcode", new { });
        public void Request(string code) => Act(HttpMethod.Post, "/friends/request", new { code });
        public void Accept(string id) => Act(HttpMethod.Post, "/friends/accept", new { id });

        public void Remove(string id)
        {
            Show(id, false);
            Act(HttpMethod.Post, "/friends/remove", new { id });
        }

        async void Refresh()
        {
            if (_refreshing) { _refreshAgain = true; return; }
            _refreshing = true;
            try
            {
                do
                {
                    _refreshAgain = false;
                    Apply(await Call(HttpMethod.Get, "/me"));
                } while (_refreshAgain && SignedIn);
            }
            catch (Exception e) { Failed(e); }
            finally { _refreshing = false; }
        }

        void Apply(string json)
        {
            if (!SignedIn) return;
            Me = JsonConvert.DeserializeObject<PngMe>(json,
                new JsonSerializerSettings { ObjectCreationHandling = ObjectCreationHandling.Replace });
            _watching = null; // sharing may have changed: ask again for everyone on screen
        }

        // ------------------------------------------------------------------ live connection

        async void Run()
        {
            Stop();
            var session = _session = new CancellationTokenSource();
            int wait = 1;
            while (!session.IsCancellationRequested && SignedIn)
            {
                var socket = new ClientWebSocket();
                try
                {
                    socket.Options.SetRequestHeader("Authorization", "Bearer " + _account.token);
                    var uri = new Uri(Regex.Replace(_account.server, "^http", "ws") + "/live");
                    await socket.ConnectAsync(uri, session.Token);
                    if (session.IsCancellationRequested) break;
                    _socket = socket;
                    _sentState = _watching = null;
                    Message = "";
                    wait = 1;
                    Refresh();
                    await Listen(socket, session.Token);
                }
                catch (Exception e)
                {
                    if (session.IsCancellationRequested) break;
                    Debug.LogWarning($"[Mystic PNG] Friends connection: {e.Message}");
                    // A refused connection may mean the sign-in ended; asking over HTTP says which.
                    Refresh();
                }
                finally
                {
                    if (_socket == socket) _socket = null;
                    socket.Dispose();
                }
                if (session.IsCancellationRequested) break;
                _remote.Clear();
                try { await Task.Delay(wait * 1000, session.Token); } catch (OperationCanceledException) { break; }
                wait = Math.Min(wait * 2, 30);
            }
        }

        async Task Listen(ClientWebSocket socket, CancellationToken cancel)
        {
            var buffer = new byte[16 * 1024];
            while (socket.State == WebSocketState.Open)
            {
                int length = 0;
                WebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer, length, buffer.Length - length), cancel);
                    if (result.MessageType == WebSocketMessageType.Close) return;
                    length += result.Count;
                } while (!result.EndOfMessage && length < buffer.Length);
                var text = Encoding.UTF8.GetString(buffer, 0, length);
                if (text.Length > 0 && text[0] == '{') Handle(text);
            }
        }

        [Serializable]
        class Incoming
        {
            public string t = "", id = "";
            public bool online, talking;
            public int expr;
            public List<string> names;
        }

        void Handle(string text)
        {
            Incoming message;
            try { message = JsonConvert.DeserializeObject<Incoming>(text); }
            catch (JsonException) { return; }
            if (message.t == "state" && message.id != null)
                _remote[message.id] = new Remote { online = message.online, talking = message.talking, expr = message.expr };
            else if (message.t == "watchers" && Me != null && message.names != null) Me.watchers = message.names;
            else if (message.t == "refresh") Refresh();
        }

        async void Say(string text)
        {
            var socket = _socket;
            if (socket == null) return;
            await _sending.WaitAsync();
            try
            {
                if (socket.State == WebSocketState.Open)
                    await socket.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(text)),
                        WebSocketMessageType.Text, true, CancellationToken.None);
            }
            catch (Exception e) { Debug.LogWarning($"[Mystic PNG] Friends send: {e.Message}"); }
            finally { _sending.Release(); }
        }

        void Update()
        {
            if (Me == null || !SignedIn) return;
            float now = Time.unscaledTime;
            if (Connected)
            {
                if (now >= _nextPing)
                {
                    _nextPing = now + 25f;
                    Say("ping");
                }
                if (Me.share && now >= _nextState)
                {
                    var state = JsonConvert.SerializeObject(new { t = "state", talking = avatar.Talking, expr = config.current });
                    if (state != _sentState)
                    {
                        _sentState = state;
                        _nextState = now + 0.08f;
                        Say(state);
                    }
                }
                var wanted = new List<string>();
                foreach (var place in config.onScreen)
                    if (Me.friends.Exists(f => f.id == place.id && f.sharing)) wanted.Add(place.id);
                var watch = JsonConvert.SerializeObject(new { t = "watch", ids = wanted });
                if (watch != _watching)
                {
                    _watching = watch;
                    Say(watch);
                }
            }
            if (Me.share && now >= _nextLookCheck) CheckLook(now);
            Stage(now);
        }

        // ------------------------------------------------------------------ your pictures

        // Uploads the expressions once they've been left alone for a moment.
        void CheckLook(float now)
        {
            _nextLookCheck = now + 1f;
            var text = new StringBuilder(_account.server);
            foreach (var e in config.expressions)
            {
                text.Append('\n').Append(e.name);
                for (int slot = 0; slot < 4; slot++)
                {
                    var file = e.Get(slot);
                    var path = string.IsNullOrEmpty(file) ? null : Path.Combine(PngConfig.ImageFolder, file);
                    var stamp = path != null && File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks : 0;
                    text.Append('|').Append(file).Append(':').Append(stamp);
                }
            }
            var signature = text.ToString();
            if (signature != _lookSeen)
            {
                bool first = _lookSeen == null;
                _lookSeen = signature;
                _lookChangedAt = first ? now - 10f : now;
            }
            // With no pictures here, leave any that were set up on the website alone.
            bool hasPictures = config.expressions.Exists(e => e.Resolve(false, false).Length > 0);
            if (!hasPictures && Me.pictures.Count > 0 && _account.uploaded.Length == 0) return;
            if (signature != _account.uploaded && !_uploading && now - _lookChangedAt >= 3f) Upload(signature);
        }

        async void Upload(string signature)
        {
            _uploading = true;
            try
            {
                var have = new HashSet<string>(Me.pictures);
                var done = new Dictionary<string, string>(); // file name -> hash
                var expressions = new List<PngExpression>();
                foreach (var e in config.expressions.ToArray())
                {
                    var sent = new PngExpression { name = e.name };
                    for (int slot = 0; slot < 4; slot++)
                    {
                        var file = e.Get(slot);
                        if (string.IsNullOrEmpty(file)) continue;
                        if (!done.TryGetValue(file, out var hash))
                        {
                            var bytes = Prepare(Path.Combine(PngConfig.ImageFolder, file));
                            hash = bytes == null ? "" : Hex(bytes);
                            if (bytes != null && !have.Contains(hash))
                            {
                                await Send(HttpMethod.Put, "/me/pictures/" + hash, new ByteArrayContent(bytes));
                                have.Add(hash);
                            }
                            done[file] = hash;
                        }
                        sent.Set(slot, hash);
                    }
                    expressions.Add(sent);
                    if (expressions.Count == 9) break;
                }
                Apply(await Call(HttpMethod.Put, "/me/look", new { expressions }));
                _account.uploaded = signature;
                SaveAccount();
                Message = "";
            }
            catch (Exception e)
            {
                _lookChangedAt = Time.unscaledTime + 30f; // try again later, not every second
                Failed(e);
            }
            finally { _uploading = false; }
        }

        static string Hex(byte[] data)
        {
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
        }

        // The file as it is if it's small enough, else a smaller PNG copy. Null if it can't be read.
        static byte[] Prepare(string path)
        {
            if (!File.Exists(path)) return null;
            var bytes = File.ReadAllBytes(path);
            var source = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                if (!source.LoadImage(bytes)) return null;
                if (bytes.Length <= PictureLimit && source.width <= 800 && source.height <= 800) return bytes;
                foreach (int side in new[] { 800, 600, 450, 320, 220 })
                {
                    float scale = Mathf.Min(1f, (float)side / Mathf.Max(source.width, source.height));
                    int w = Mathf.Max(1, Mathf.RoundToInt(source.width * scale));
                    int h = Mathf.Max(1, Mathf.RoundToInt(source.height * scale));
                    var target = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                    var before = RenderTexture.active;
                    Graphics.Blit(source, target);
                    RenderTexture.active = target;
                    var small = new Texture2D(w, h, TextureFormat.RGBA32, false);
                    small.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                    RenderTexture.active = before;
                    RenderTexture.ReleaseTemporary(target);
                    var png = small.EncodeToPNG();
                    Destroy(small);
                    if (png.Length <= PictureLimit) return png;
                }
                return null;
            }
            finally { Destroy(source); }
        }

        // ------------------------------------------------------------------ friends on your screen

        public PngPlacement Placement(string id) => config.onScreen.Find(p => p.id == id);

        public void Show(string id, bool show)
        {
            var place = Placement(id);
            if (!show)
            {
                if (place != null) config.onScreen.Remove(place);
                return;
            }
            if (place != null) return;
            if (config.onScreen.Count >= MaxOnScreen)
            {
                Message = $"Up to {MaxOnScreen} friends can be on screen.";
                return;
            }
            // Alternate right and left of the middle.
            int n = config.onScreen.Count;
            config.onScreen.Add(new PngPlacement { id = id, x = (n % 2 == 0 ? 1f : -1f) * (0.45f + 0.12f * (n / 2)), scale = 0.7f });
        }

        /// <summary>Spreads you and everyone on screen evenly across the window.</summary>
        public void LineUp()
        {
            int count = config.onScreen.Count + 1;
            float aspect = (float)Screen.width / Mathf.Max(1, Screen.height);
            float scale = Mathf.Clamp(aspect / count / 0.8f, 0.1f, 1f);
            float At(int i) => ((i + 0.5f) / count - 0.5f) * aspect;
            config.x = At(0);
            config.y = 0f;
            config.scale = scale;
            for (int i = 0; i < config.onScreen.Count; i++)
            {
                config.onScreen[i].x = At(i + 1);
                config.onScreen[i].y = 0f;
                config.onScreen[i].scale = scale;
            }
        }

        // Keeps one avatar per friend on screen, hidden while they're offline or not sharing.
        void Stage(float now)
        {
            List<string> gone = null;
            foreach (var id in _shown.Keys)
                if (Placement(id) == null || !Me.friends.Exists(f => f.id == id)) (gone ??= new List<string>()).Add(id);
            if (gone != null)
                foreach (var id in gone)
                {
                    if (_shown[id].avatar != null) Destroy(_shown[id].avatar.gameObject);
                    _shown.Remove(id);
                }

            for (int i = 0; i < config.onScreen.Count; i++)
            {
                var place = config.onScreen[i];
                var friend = Me.friends.Find(f => f.id == place.id);
                if (friend == null || !UserId.IsMatch(friend.id)) continue;
                if (!_shown.TryGetValue(friend.id, out var shown)) _shown[friend.id] = shown = new Shown();
                if (friend.sharing && shown.version != friend.version && !shown.loading && now >= shown.retryAt)
                    Fetch(friend.id, friend.version, shown);
                if (shown.avatar == null) continue;

                _remote.TryGetValue(friend.id, out var remote);
                shown.avatar.place = place;
                shown.avatar.order = i + 1;
                shown.avatar.Hidden = !friend.sharing || remote == null || !remote.online;
                var look = shown.avatar.config;
                look.bounce = config.bounce;
                look.dimWhenQuiet = config.dimWhenQuiet;
                look.blink = config.blink;
                look.blinkEvery = config.blinkEvery;
                if (remote != null) shown.avatar.Select(remote.expr);
            }
        }

        async void Fetch(string id, int version, Shown shown)
        {
            shown.loading = true;
            try
            {
                var look = JsonConvert.DeserializeObject<PngLook>(await Call(HttpMethod.Get, $"/users/{id}/look"),
                    new JsonSerializerSettings { ObjectCreationHandling = ObjectCreationHandling.Replace });
                var folder = Path.Combine(CacheFolder, id);
                Directory.CreateDirectory(folder);
                var wanted = new HashSet<string>();
                foreach (var e in look.expressions)
                    for (int slot = 0; slot < 4; slot++)
                    {
                        var hash = e.Get(slot) ?? "";
                        if (!Hash.IsMatch(hash)) { e.Set(slot, ""); continue; } // it becomes a file name
                        wanted.Add(hash);
                        var path = Path.Combine(folder, hash);
                        if (File.Exists(path)) continue;
                        var bytes = await Send(HttpMethod.Get, $"/users/{id}/pictures/{hash}", null);
                        if (bytes.Length <= PictureLimit && Hex(bytes) == hash) File.WriteAllBytes(path, bytes);
                    }
                foreach (var path in Directory.GetFiles(folder))
                    if (!wanted.Contains(Path.GetFileName(path))) File.Delete(path);
                if (look.expressions.Count == 0) look.expressions.Add(new PngExpression());

                // Signed out or taken off screen while downloading.
                if (!_shown.TryGetValue(id, out var current) || current != shown) return;
                if (shown.avatar == null) shown.avatar = Create(id, folder);
                shown.avatar.config.expressions = look.expressions;
                shown.avatar.Reload();
                shown.version = version;
            }
            catch (Exception e)
            {
                shown.retryAt = Time.unscaledTime + 15f;
                Debug.LogWarning($"[Mystic PNG] Could not load a friend's PNGtuber: {e.Message}");
            }
            finally { shown.loading = false; }
        }

        PngAvatar Create(string id, string folder)
        {
            var go = new GameObject("Friend " + id);
            go.SetActive(false);
            var friend = go.AddComponent<PngAvatar>();
            friend.primary = false;
            friend.folder = folder;
            friend.config = new PngConfig { holdSeconds = 0f }; // their app already holds the mouth open
            friend.config.expressions.Add(new PngExpression());
            friend.level = () => _remote.TryGetValue(id, out var r) && r.talking ? 1f : 0f;
            friend.place = Placement(id);
            friend.Hidden = true;
            go.SetActive(true);
            return friend;
        }
    }
}
