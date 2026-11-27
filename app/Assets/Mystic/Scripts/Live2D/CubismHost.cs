#if MYSTIC_LIVE2D
// The only file that uses the Live2D Cubism SDK for Unity. It compiles once the SDK is in Assets/Live2D and the
// MYSTIC_LIVE2D define is set (Assets/Editor/MysticLive2DSetup.cs does that automatically).
using System;
using System.Collections.Generic;
using System.IO;
using Live2D.Cubism.Core;
using Live2D.Cubism.Framework;
using Live2D.Cubism.Framework.Json;
using UnityEngine;

namespace Mystic
{
    sealed class CubismHost : ILive2DHost
    {
        readonly CubismModel _model;
        readonly Dictionary<string, CubismParameter> _byId = new Dictionary<string, CubismParameter>();
        readonly List<string> _ids = new List<string>();
        readonly List<Renderer> _renderers = new List<Renderer>();

        CubismHost(CubismModel model)
        {
            _model = model;
            foreach (var p in model.Parameters)
            {
                _byId[p.Id] = p;
                _ids.Add(p.Id);
            }
            model.GetComponentsInChildren(true, _renderers);
        }

        public bool Ready => _model != null;
        public Transform Root => _model != null ? _model.transform : null;
        public IReadOnlyList<string> ParameterIds => _ids;

        public bool TryGetRange(string id, out float min, out float max, out float defaultValue)
        {
            if (_byId.TryGetValue(id, out var p))
            {
                min = p.MinimumValue;
                max = p.MaximumValue;
                defaultValue = p.DefaultValue;
                return true;
            }
            min = max = defaultValue = 0f;
            return false;
        }

        public void Set(string id, float value)
        {
            if (_byId.TryGetValue(id, out var p))
                p.Value = Mathf.Clamp(value, p.MinimumValue, p.MaximumValue);
        }

        public Bounds ComputeBounds()
        {
            bool any = false;
            var b = new Bounds();
            // The SDK turns a drawable's renderer off while it is invisible, so this is what is actually on screen.
            foreach (var r in _renderers)
            {
                if (r == null || !r.enabled) continue;
                if (!any) { b = r.bounds; any = true; }
                else b.Encapsulate(r.bounds);
            }
            if (any || _model == null) return b;

            // Nothing visible yet: fall back to the model's canvas.
            var c = _model.CanvasInformation;
            float ppu = Mathf.Max(c.PixelsPerUnit, 1f);
            var size = new Vector3(c.CanvasWidth / ppu, c.CanvasHeight / ppu, 0.01f);
            return new Bounds(_model.transform.position, size);
        }

        public void Dispose()
        {
            if (_model != null) UnityEngine.Object.Destroy(_model.gameObject);
        }

        public static CubismHost Create(string model3Path, Transform parent, Action beforePhysics)
        {
            var json = CubismModel3Json.LoadAtPath(model3Path, LoadAsset);
            if (json == null) throw new InvalidDataException("the model file could not be read");
            // true = the SDK's own workflow: adds its update controller (a fixed order for blink, physics, drawing),
            // parameter store, pose and fade controllers. Without it components update in an arbitrary order.
            var model = json.ToModel(true);
            if (model == null) throw new InvalidDataException("the model could not be created (is the .moc3 valid?)");
            model.transform.SetParent(parent, false);

            var bridge = model.gameObject.AddComponent<MysticCubismBridge>();
            bridge.Callback = beforePhysics;
            // Tell the SDK's update controller about the new component so it is called in the right order.
            var controller = model.GetComponent<CubismUpdateController>();
            if (controller != null) controller.Refresh();
            return new CubismHost(model);
        }

        // Reads files straight from disk (the model isn't a Unity asset): bytes, text and textures.
        static object LoadAsset(Type assetType, string absolutePath)
        {
            if (assetType == typeof(byte[])) return File.ReadAllBytes(absolutePath);
            if (assetType == typeof(string)) return File.ReadAllText(absolutePath);
            if (assetType == typeof(Texture2D))
            {
                var texture = new Texture2D(1, 1);
                texture.LoadImage(File.ReadAllBytes(absolutePath));
                return texture;
            }
            throw new NotSupportedException($"Live2D loader asked for a {assetType}");
        }
    }

    /// <summary>
    /// Runs Mystic's parameter writes inside the SDK's own late-update pass, between its inputs and its physics.
    /// </summary>
    sealed class MysticCubismBridge : MonoBehaviour, ICubismUpdatable
    {
        public Action Callback;

        // After every SDK input (blink, mouth, breath, harmonic motion, look) so Mystic's values win, and before
        // physics (800) so hair and clothes react to the pose that is actually shown.
        public int ExecutionOrder => CubismUpdateExecutionOrder.CubismLookController + 50;
        public bool NeedsUpdateOnEditing => false;
        public bool HasUpdateController { get; set; }

        void OnEnable() => HasUpdateController = GetComponent<CubismUpdateController>() != null;

        // Without an update controller nothing calls OnLateUpdate for us, so do it here.
        void LateUpdate()
        {
            if (!HasUpdateController) OnLateUpdate();
        }

        public void OnLateUpdate() => Callback?.Invoke();
    }
}
#endif
