using System;
using System.Collections.Generic;
using System.Linq;
using Klak.Spout;
using UnityEngine;

namespace Mystic
{
    /// <summary>
    /// Brings another app's picture into Mystic's scene over Spout2: typically VTube Studio with its Spout2 output on,
    /// so a Live2D model drawn by VTube Studio stands in Mystic's scene where the 3D avatar would be. Mystic only
    /// receives video frames here, like OBS does; it contains no Live2D code. Pairs with VtsPlugin, which sends
    /// Mystic's tracking to VTube Studio.
    /// </summary>
    public class SpoutAvatar : MonoBehaviour
    {
        public AvatarLoader loader;
        public SpoutOutput output;
        public ViewSetup view;

        public bool sourceEnabled;
        [Tooltip("Spout2 sender to show. Empty: the first sender that isn't Mystic's own output.")]
        public string sourceName = "";
        [Tooltip("Lock the camera straight on and size the picture to fill the frame, from the sender's frame size.")]
        public bool fitToFrame = true;
        [Tooltip("Manual placement (fitToFrame off): height of the picture in the scene, in metres (a 3D avatar is about 1.7).")]
        public float height = 1.7f;
        public float offsetX;
        public float offsetY;
        public bool flipHorizontal;
        [Tooltip("Hide the 3D avatar while the picture is showing.")]
        public bool hide3D = true;

        public string[] Sources { get; private set; } = { "(not scanned)" };
        public bool Receiving { get; private set; }
        public string ActiveSource { get; private set; } = "";
        public Vector2Int Size { get; private set; }

        GameObject _panel;
        SpoutReceiver _receiver;
        Material _material;
        SpoutResources _resources;
        float _nextScan;
        readonly List<Renderer> _hidden = new List<Renderer>();

        void OnEnable()
        {
            if (loader != null) loader.Loaded += OnAvatarLoaded;
        }

        void OnDisable()
        {
            if (loader != null) loader.Loaded -= OnAvatarLoaded;
            Teardown();
        }

        void OnAvatarLoaded(UniVRM10.Vrm10Instance _)
        {
            _hidden.Clear(); // the old avatar's renderers are gone
            if (_panel != null && hide3D) Hide3D(true);
        }

        public void RescanSources() => _nextScan = 0f;

        void Update()
        {
            if (sourceEnabled && Time.unscaledTime >= _nextScan)
            {
                _nextScan = Time.unscaledTime + 2f;
                string own = output != null && output.Sending ? output.senderName : null;
                var found = SpoutManager.GetSourceNames().Where(n => n != own).ToArray();
                if (!found.SequenceEqual(Sources))
                    Debug.Log(found.Length == 0
                        ? "[Mystic] Spout avatar: no Spout2 senders found (is Spout2 output on in VTube Studio?)"
                        : $"[Mystic] Spout avatar: senders found: {string.Join(", ", found)}");
                Sources = found;
            }

            if (!sourceEnabled)
            {
                if (_panel != null) Teardown();
                return;
            }

            string want = !string.IsNullOrEmpty(sourceName) ? sourceName : Sources.FirstOrDefault() ?? "";
            if (_panel == null && !Create()) return;
            if (_receiver.sourceName != want) _receiver.sourceName = want;
            ActiveSource = want;

            var tex = _receiver.receivedTexture;
            bool was = Receiving;
            Receiving = tex != null && want.Length > 0;
            if (Receiving && !was) Debug.Log($"[Mystic] Spout avatar: receiving '{want}' ({tex.width}x{tex.height})");
            else if (!Receiving && was) Debug.Log($"[Mystic] Spout avatar: lost '{want}'");
            _panel.GetComponent<Renderer>().enabled = Receiving;
            Hide3D(Receiving && hide3D);
            if (view != null) view.Locked = Receiving && fitToFrame;
            if (!Receiving) return;

            Size = new Vector2Int(tex.width, tex.height);
            _material.mainTexture = tex;
            float aspect = tex.height > 0 ? (float)tex.width / tex.height : 1f;
            float w, h;
            Vector3 pos;
            var cam = Camera.main;
            if (fitToFrame && view != null && cam != null)
            {
                // The locked camera looks straight at LockedAim from LockedDistance. Size the picture to cover the
                // visible frame at that plane, keeping the sender's aspect: the shorter edge fits exactly and the
                // longer one is cropped, so there are never empty bars.
                float frameH = 2f * ViewSetup.LockedDistance * Mathf.Tan(ViewSetup.LockedFieldOfView * 0.5f * Mathf.Deg2Rad);
                float frameW = frameH * cam.aspect;
                if (aspect > cam.aspect) { h = frameH; w = frameH * aspect; }
                else { w = frameW; h = frameW / aspect; }
                pos = transform.InverseTransformPoint(ViewSetup.LockedAim);
            }
            else
            {
                // Feet at the floor like a 3D avatar.
                h = Mathf.Max(0.1f, height);
                w = h * aspect;
                pos = new Vector3(offsetX, h * 0.5f + offsetY, 0f);
            }
            _panel.transform.localScale = new Vector3(w * (flipHorizontal ? -1f : 1f), h, 1f);
            _panel.transform.localPosition = pos;
            // Mystic's camera looks along -Z, and a Quad faces -Z, so turn it.
            _panel.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);
        }

        bool Create()
        {
            var shader = Shader.Find("Mystic/SpoutAvatar");
            var blit = Shader.Find("Hidden/Klak/Spout/Blit");
            if (shader == null || blit == null)
            {
                Debug.LogWarning("[Mystic] Spout avatar: shader missing (Mystic/SpoutAvatar or KlakSpout's blit).");
                sourceEnabled = false;
                return false;
            }
            _panel = GameObject.CreatePrimitive(PrimitiveType.Quad);
            _panel.name = "Spout avatar";
            Destroy(_panel.GetComponent<Collider>());
            _panel.transform.SetParent(transform, false);
            _material = new Material(shader);
            var r = _panel.GetComponent<Renderer>();
            r.sharedMaterial = _material;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;

            _resources = ScriptableObject.CreateInstance<SpoutResources>();
            _resources.blitShader = blit;
            _receiver = _panel.AddComponent<SpoutReceiver>();
            _receiver.SetResources(_resources);
            return true;
        }

        void Teardown()
        {
            Hide3D(false);
            if (view != null) view.Locked = false;
            if (_panel != null) Destroy(_panel);
            if (_material != null) Destroy(_material);
            if (_resources != null) Destroy(_resources);
            _panel = null;
            _receiver = null;
            _material = null;
            _resources = null;
            Receiving = false;
            ActiveSource = "";
        }

        void Hide3D(bool hide)
        {
            if (hide)
            {
                if (_hidden.Count > 0 || loader == null || loader.Avatar == null) return;
                foreach (var r in loader.Avatar.GetComponentsInChildren<Renderer>())
                    if (r.enabled) { r.enabled = false; _hidden.Add(r); }
            }
            else
            {
                foreach (var r in _hidden) if (r != null) r.enabled = true;
                _hidden.Clear();
            }
        }
    }
}
