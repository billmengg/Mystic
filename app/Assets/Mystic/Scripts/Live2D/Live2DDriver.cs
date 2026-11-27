using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Mystic
{
    /// <summary>
    /// Drives a Live2D (Cubism) model from the tracker. AvatarDriver stays the single place that processes tracking
    /// (filters, calibration, motion gate, lost-face handling, blink and mouth thresholds), so those settings apply to
    /// Live2D models too. This turns its output into VTube Studio style inputs (FaceAngleX, EyeOpenLeft, MouthOpen...),
    /// maps them to the model's parameters using the model's own VTube Studio setup when it has one, adds breathing,
    /// expressions and microphone lip sync, and hands the parameter values to the Cubism runtime.
    /// </summary>
    [DefaultExecutionOrder(10)] // after AvatarDriver, which processes the tracking
    public class Live2DDriver : MonoBehaviour
    {
        public TrackerReceiver receiver;
        public AvatarDriver driver;
        public LipSync lipSync;

        [Header("Direction")]
        [Tooltip("Off: the model follows you like a mirror image (as in VTube Studio). On: like a puppet facing you.")]
        public bool flipLeftRight;
        public bool flipNod;
        public bool flipTilt;

        [Header("Mapping")]
        [Tooltip("Use the model's own VTube Studio setup (.vtube.json) when it has one.")]
        public bool useModelMapping = true;
        [Tooltip("Scales the smoothing the model's setup asks for.")]
        [Range(0f, 2f)] public float smoothingScale = 1f;
        [Range(0f, 2f)] public float eyeGain = 1f;

        /// <summary>Lets the camera frame the model once its size is known (after a couple of frames).</summary>
        public event Action<Bounds> Framed;

        public sealed class ExpressionSlot
        {
            public string Name;
            public Live2DExpressionDef Def;
            public bool On;
            public float Weight;
            public int Key; // 1-5 for the first five, else 0
        }

        public bool Active => _host != null && _host.Ready;
        public string ModelName { get; private set; } = "";
        public string MappingSource => _config != null ? _config.Source : "";
        public int MappedParameters => _active != null ? _active.Count : 0;
        public int UnsupportedHotkeys { get; private set; }
        public bool HasModelMapping => _config != null && _config.FromVtubeStudio;
        public IReadOnlyList<ExpressionSlot> Expressions => _slots;

        ILive2DHost _host;
        Live2DConfig _config;
        List<Live2DParamMap> _active;
        readonly List<ExpressionSlot> _slots = new List<ExpressionSlot>();
        readonly HashSet<string> _exprIds = new HashSet<string>();
        readonly VtsInputs _vts = new VtsInputs();
        readonly Dictionary<string, float> _targets = new Dictionary<string, float>();
        readonly Dictionary<string, float> _smooth = new Dictionary<string, float>();
        float _time;
        float _dt = 1f / 60f;

        // ---------------------------------------------------------------- loading

        /// <summary>Loads a Live2D model and starts driving it. Returns false (with a message) if that isn't possible.</summary>
        public bool Load(string model3Path, out string error)
        {
            Unload();
            var host = Live2DHostFactory.Create(model3Path, transform, ApplyToHost, out error);
            if (host == null) return false;

            _host = host;
            ModelName = Live2DConfig.StemOf(model3Path);
            _config = Live2DConfig.Load(model3Path);
            _active = PickMapping();

            // The model faces -Z like all Live2D content; Mystic's camera looks along -Z from +Z, so turn it around.
            _host.Root.localRotation = Quaternion.Euler(0f, 180f, 0f);

            BuildExpressions(model3Path);
            _smooth.Clear();
            Debug.Log($"[Mystic] Live2D model {ModelName}: {_host.ParameterIds.Count} parameters, {_active.Count} driven " +
                      $"({_config.Source}), {_slots.Count} expressions");
            StartCoroutine(FrameWhenReady());
            return true;
        }

        public void Unload()
        {
            StopAllCoroutines();
            if (_host != null) _host.Dispose();
            _host = null;
            _slots.Clear();
            _exprIds.Clear();
            _targets.Clear();
            _smooth.Clear();
            ModelName = "";
        }

        void OnDestroy() => Unload();

        List<Live2DParamMap> PickMapping()
        {
            var source = useModelMapping || !_config.FromVtubeStudio ? _config.Params : Live2DConfig.Defaults().Params;
            var list = new List<Live2DParamMap>();
            foreach (var m in source)
                if (_host.TryGetRange(m.Output, out _, out _, out _)) list.Add(m);
            if (list.Count == 0)
                foreach (var m in Live2DConfig.Defaults().Params)
                    if (_host.TryGetRange(m.Output, out _, out _, out _)) list.Add(m);
            return list;
        }

        /// <summary>Re-reads which mapping to use (after toggling useModelMapping).</summary>
        public void RefreshMapping()
        {
            if (!Active || _config == null) return;
            _active = PickMapping();
            _smooth.Clear();
        }

        void BuildExpressions(string model3Path)
        {
            _slots.Clear();
            _exprIds.Clear();
            UnsupportedHotkeys = 0;
            var dir = Path.GetDirectoryName(model3Path);
            var seen = new HashSet<string>();
            foreach (var h in _config.Hotkeys)
            {
                if (h.Action != "ToggleExpression") { if (h.Action != "RemoveAllExpressions") UnsupportedHotkeys++; continue; }
                if (string.IsNullOrEmpty(h.File) || !seen.Add(h.File)) continue;
                try
                {
                    var found = Directory.GetFiles(dir, h.File, SearchOption.AllDirectories);
                    if (found.Length == 0) continue;
                    var name = string.IsNullOrEmpty(h.Name) ? h.File : h.Name;
                    var def = Live2DExpressionDef.Load(found[0], name);
                    foreach (var id in def.ById.Keys) _exprIds.Add(id);
                    _slots.Add(new ExpressionSlot { Name = name, Def = def, Key = _slots.Count < 5 ? _slots.Count + 1 : 0 });
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[Mystic] Skipped expression {h.File}: {e.Message}");
                }
            }
        }

        IEnumerator FrameWhenReady()
        {
            // The meshes only have their real shape after the SDK's first updates.
            yield return null;
            yield return null;
            if (!Active) yield break;
            var b = _host.ComputeBounds();
            if (b.size.y < 1e-4f) yield break;

            // Normalise to about human height so the camera, zoom and presets behave as they do for 3D avatars.
            const float height = 1.7f;
            _host.Root.localScale = Vector3.one * (height / b.size.y);
            b = _host.ComputeBounds();
            _host.Root.position += new Vector3(-b.center.x, height * 0.5f - b.center.y, -b.center.z);
            b = _host.ComputeBounds();
            Framed?.Invoke(b);
        }

        // ---------------------------------------------------------------- expressions

        public void ToggleExpression(int index)
        {
            if (index >= 0 && index < _slots.Count) _slots[index].On = !_slots[index].On;
        }

        public void ClearExpressions()
        {
            foreach (var s in _slots) s.On = false;
        }

        void HandleHotkeys()
        {
            if (Hotkeys.Pressed(Key.Digit1)) ToggleExpression(0);
            if (Hotkeys.Pressed(Key.Digit2)) ToggleExpression(1);
            if (Hotkeys.Pressed(Key.Digit3)) ToggleExpression(2);
            if (Hotkeys.Pressed(Key.Digit4)) ToggleExpression(3);
            if (Hotkeys.Pressed(Key.Digit5)) ToggleExpression(4);
            if (Hotkeys.Pressed(Key.Digit0)) ClearExpressions();
        }

        void FadeExpressions(float dt)
        {
            foreach (var s in _slots)
            {
                float rate = 1f / (s.On ? s.Def.FadeIn : s.Def.FadeOut);
                s.Weight = Mathf.MoveTowards(s.Weight, s.On ? 1f : 0f, rate * dt);
            }
        }

        // ---------------------------------------------------------------- per frame

        void Update()
        {
            if (!Active || driver == null) return;
            _dt = Mathf.Max(Time.deltaTime, 1e-4f);
            _time += _dt;
            HandleHotkeys();
            FadeExpressions(_dt);
            _vts.Compute(driver, receiver, lipSync, _dt, flipLeftRight, flipNod, flipTilt, eyeGain);
            ComputeTargets(_dt);
        }

        // Called by the Cubism runtime during its own late update, after inputs and before physics and drawing.
        void ApplyToHost()
        {
            if (_host == null) return;
            foreach (var kv in _targets) _host.Set(kv.Key, kv.Value);
        }

        void ComputeTargets(float dt)
        {
            _targets.Clear();
            float breath = Mathf.Clamp01((0.5f + 0.5f * Mathf.Sin(_time * Mathf.PI * 2f / 3.6f)) * driver.breathing);

            foreach (var m in _active)
            {
                float v;
                if (string.IsNullOrEmpty(m.Input))
                {
                    if (!m.UseBreathing) continue;
                    v = Mathf.Lerp(m.OutLo, m.OutHi, breath);
                }
                else
                {
                    v = m.Map(_vts.Get(m.Input));
                }

                // The model's own smoothing (VTube Studio's 0-100 scale, about 4 ms per step, scaled by the slider).
                float tau = m.Smoothing * 0.004f * smoothingScale;
                if (tau > 1e-3f)
                {
                    float cur = _smooth.TryGetValue(m.Output, out var prev) ? prev : v;
                    cur += (v - cur) * (1f - Mathf.Exp(-dt / tau));
                    v = cur;
                }
                _smooth[m.Output] = v;
                _targets[m.Output] = v;
            }

            // Expressions sit on top. Every parameter an expression can touch is written each frame, so it returns to
            // its normal value when the expression fades out.
            foreach (var id in _exprIds)
            {
                if (!_host.TryGetRange(id, out _, out _, out var def)) continue;
                float v = _targets.TryGetValue(id, out var t) ? t : def;
                foreach (var s in _slots)
                {
                    if (s.Weight <= 0.001f || !s.Def.ById.TryGetValue(id, out var p)) continue;
                    switch (p.blend)
                    {
                        case Live2DBlend.Add: v += p.value * s.Weight; break;
                        case Live2DBlend.Multiply: v *= 1f + (p.value - 1f) * s.Weight; break;
                        default: v += (p.value - v) * s.Weight; break;
                    }
                }
                _targets[id] = v;
            }
        }
    }
}
