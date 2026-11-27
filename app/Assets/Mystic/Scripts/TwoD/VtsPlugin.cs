using System;
using System.Collections.Generic;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Mystic
{
    /// <summary>
    /// Sends Mystic's face tracking to VTube Studio through its public plugin API, so a Live2D model loaded in VTube
    /// Studio moves with Mystic's tracking. VTube Studio draws the model; Mystic contains no Live2D code for this.
    ///
    /// API (github.com/DenchiSoft/VTubeStudio): a WebSocket on localhost (port 8001 by default; the user switches the
    /// API on in VTube Studio's settings). The first connection asks for a token and VTube Studio shows an Allow/Deny
    /// popup; the token is kept and reused. Then InjectParameterDataRequest sets the model's tracking inputs
    /// (FaceAngleX, EyeOpenLeft, MouthOpen...). VTube Studio counts a parameter as lost if it isn't re-sent within a
    /// second. Only parameters VTube Studio reports (InputParameterListRequest) are sent.
    /// </summary>
    [DefaultExecutionOrder(10)] // after AvatarDriver, which processes the tracking
    public class VtsPlugin : MonoBehaviour
    {
        public AvatarDriver driver;
        public TrackerReceiver receiver;
        public LipSync lipSync;

        public bool vtsEnabled;
        public int vtsPort = 8001;

        [Header("Direction")]
        [Tooltip("Off: the model follows you like a mirror image (as in VTube Studio). On: like a puppet facing you.")]
        public bool flipLeftRight;
        public bool flipNod;
        public bool flipTilt;
        [Range(0f, 2f)] public float eyeGain = 1f;

        const string PluginName = "Mystic";
        const string PluginDeveloper = "Mao";
        const string TokenKey = "Mystic.VtsToken";
        const float SendInterval = 1f / 30f;

        public enum State { Off, Connecting, WaitingForAllow, Sending, Error }

        public State Current { get; private set; } = State.Off;
        public string Message { get; private set; } = "";
        public int ParametersSent { get; private set; }
        public string ModelName { get; private set; } = "";
        /// <summary>True while connected and allowed; AvatarDriver keeps processing tracking even with no avatar loaded.</summary>
        public bool Sending => Current == State.Sending;

        readonly VtsInputs _inputs = new VtsInputs();
        CancellationTokenSource _cts;
        ClientWebSocket _ws;
        bool _runningEnabled;
        int _runningPort;
        float _lastCompute;

        void Update()
        {
            bool want = vtsEnabled && isActiveAndEnabled;
            if (want != _runningEnabled || (want && vtsPort != _runningPort))
            {
                Stop();
                if (want) Begin();
            }
        }

        void OnDisable() => Stop();
        void OnApplicationQuit() => Stop();

        /// <summary>Forgets the saved token, so the next connection asks VTube Studio for permission again.</summary>
        public void ForgetPermission()
        {
            PlayerPrefs.DeleteKey(TokenKey);
            PlayerPrefs.Save();
            if (_runningEnabled) { Stop(); Begin(); }
        }

        void Begin()
        {
            _runningEnabled = true;
            _runningPort = vtsPort;
            _cts = new CancellationTokenSource();
            Run(_cts.Token);
        }

        void Stop()
        {
            _runningEnabled = false;
            if (_cts != null) { _cts.Cancel(); _cts.Dispose(); _cts = null; }
            if (_ws != null) { try { _ws.Abort(); } catch { } _ws.Dispose(); _ws = null; }
            Current = State.Off;
            Message = "";
            ParametersSent = 0;
            ModelName = "";
        }

        // Runs on Unity's main thread (awaits resume there), so reading the tracking is safe.
        async void Run(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await Session(ct);
                }
                catch (OperationCanceledException) { return; }
                catch (ObjectDisposedException) { return; }
                catch (VtsError e) when (e.Final)
                {
                    // Don't retry: every retry would pop up the permission dialog again.
                    Current = State.Error;
                    Message = e.Message;
                    return;
                }
                catch (Exception e)
                {
                    if (ct.IsCancellationRequested) return;
                    Current = State.Error;
                    Message = Describe(e);
                    Debug.LogWarning($"[Mystic] VTube Studio: {Message}");
                }
                if (_ws != null) { try { _ws.Abort(); } catch { } _ws.Dispose(); _ws = null; }
                try { await Task.Delay(3000, ct); }
                catch (OperationCanceledException) { return; }
            }
        }

        string Describe(Exception e)
        {
            if (e is VtsError v) return v.Message;
            if (e is WebSocketException)
                return $"Can't reach VTube Studio on port {_runningPort}. Is it running, with the API switched on " +
                       "(VTube Studio settings > Start API)? Retrying...";
            return e.Message;
        }

        async Task Session(CancellationToken ct)
        {
            Current = State.Connecting;
            Message = $"Connecting to VTube Studio on port {_runningPort}...";
            var ws = new ClientWebSocket();
            _ws = ws;
            await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{_runningPort}"), ct);

            var token = PlayerPrefs.GetString(TokenKey, "");
            if (token.Length > 0 && !await Authenticate(ws, token, ct)) token = "";
            if (token.Length == 0)
            {
                Current = State.WaitingForAllow;
                Message = "Switch to VTube Studio and click Allow on the Mystic plugin popup.";
                var r = await Request(ws, "AuthenticationTokenRequest",
                    new JObject { ["pluginName"] = PluginName, ["pluginDeveloper"] = PluginDeveloper }, ct);
                token = (string)r["data"]?["authenticationToken"] ?? "";
                if (token.Length == 0) throw new VtsError("VTube Studio didn't give a token.");
                PlayerPrefs.SetString(TokenKey, token);
                PlayerPrefs.Save();
                if (!await Authenticate(ws, token, ct)) throw new VtsError("VTube Studio refused the new token.");
            }

            // Which tracking inputs this VTube Studio has (defaults plus other plugins' custom ones).
            var known = new HashSet<string>(StringComparer.Ordinal);
            var list = await Request(ws, "InputParameterListRequest", null, ct);
            ModelName = (string)list["data"]?["modelName"] ?? "";
            foreach (var key in new[] { "defaultParameters", "customParameters" })
                if (list["data"]?[key] is JArray arr)
                    foreach (var p in arr)
                        if ((string)p["name"] is string n) known.Add(n);

            Current = State.Sending;
            Message = "";
            Debug.Log($"[Mystic] VTube Studio: connected (model '{ModelName}'), {known.Count} tracking inputs available");
            _lastCompute = Time.unscaledTime;
            while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                // No tracker data at all: send nothing, so VTube Studio treats the inputs as lost after a second.
                if (driver != null && driver.State != AvatarDriver.TrackerState.NoData)
                {
                    float now = Time.unscaledTime;
                    _inputs.Compute(driver, receiver, lipSync, Mathf.Max(now - _lastCompute, 1e-3f),
                                    flipLeftRight, flipNod, flipTilt, eyeGain);
                    _lastCompute = now;

                    var values = new JArray();
                    foreach (var kv in _inputs.Values)
                        if (known.Contains(kv.Key) && !float.IsNaN(kv.Value))
                            values.Add(new JObject { ["id"] = kv.Key, ["value"] = Mathf.Clamp(kv.Value, -1e6f, 1e6f) });
                    ParametersSent = values.Count;

                    bool faceFound = driver.State == AvatarDriver.TrackerState.Tracking && !driver.TrackingLost;
                    await Request(ws, "InjectParameterDataRequest", new JObject
                    {
                        ["faceFound"] = faceFound,
                        ["mode"] = "set",
                        ["parameterValues"] = values,
                    }, ct);
                }
                await Task.Delay(TimeSpan.FromSeconds(SendInterval), ct);
            }
            if (!ct.IsCancellationRequested) throw new VtsError("VTube Studio closed the connection. Reconnecting...");
        }

        static async Task<bool> Authenticate(ClientWebSocket ws, string token, CancellationToken ct)
        {
            try
            {
                var r = await Request(ws, "AuthenticationRequest", new JObject
                {
                    ["pluginName"] = PluginName,
                    ["pluginDeveloper"] = PluginDeveloper,
                    ["authenticationToken"] = token,
                }, ct);
                return (bool?)r["data"]?["authenticated"] ?? false;
            }
            catch (VtsError)
            {
                return false;
            }
        }

        sealed class VtsError : Exception
        {
            public readonly bool Final;
            public VtsError(string message, bool final = false) : base(message) { Final = final; }
        }

        static int _requestId;

        static async Task<JObject> Request(ClientWebSocket ws, string type, JObject data, CancellationToken ct)
        {
            var msg = new JObject
            {
                ["apiName"] = "VTubeStudioPublicAPI",
                ["apiVersion"] = "1.0",
                ["requestID"] = "mystic-" + (++_requestId),
                ["messageType"] = type,
            };
            if (data != null) msg["data"] = data;
            var bytes = Encoding.UTF8.GetBytes(msg.ToString(Newtonsoft.Json.Formatting.None));
            await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct);

            var buffer = new byte[16 * 1024];
            using (var ms = new MemoryStream())
            {
                WebSocketReceiveResult res;
                do
                {
                    res = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
                    if (res.MessageType == WebSocketMessageType.Close) throw new VtsError("VTube Studio closed the connection.");
                    ms.Write(buffer, 0, res.Count);
                } while (!res.EndOfMessage);

                var reply = JObject.Parse(Encoding.UTF8.GetString(ms.ToArray()));
                if ((string)reply["messageType"] == "APIError")
                {
                    int id = (int?)reply["data"]?["errorID"] ?? -1;
                    string text = (string)reply["data"]?["message"] ?? "unknown error";
                    // 50: the user clicked Deny on the permission popup.
                    if (id == 50) throw new VtsError("Permission denied in VTube Studio. Click 'Ask VTube Studio again' to retry.", true);
                    throw new VtsError($"VTube Studio error {id}: {text}");
                }
                return reply;
            }
        }
    }
}
