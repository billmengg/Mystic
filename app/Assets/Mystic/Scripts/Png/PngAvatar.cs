using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering.Universal;

namespace Mystic
{
    /// <summary>
    /// The PNGtuber: one flat picture drawn by the camera (so Spout sends it with transparency), swapped by whether
    /// you are talking and blinking. Number keys pick the expression; drag moves the avatar, the wheel resizes it.
    /// There is one for you (primary: it owns the camera, keys and mouse) and one for each friend on your screen.
    /// </summary>
    public class PngAvatar : MonoBehaviour
    {
        public PngConfig config;
        public LipSync lipSync;

        public bool primary = true;
        /// <summary>A friend's position; null for your own, which uses the config's.</summary>
        public PngPlacement place;
        /// <summary>Where the picture files are; null = your own pictures.</summary>
        public string folder;
        public bool Hidden { get; set; }
        public int order;

        float X { get => place?.x ?? config.x; set { if (place != null) place.x = value; else config.x = value; } }
        float Y { get => place?.y ?? config.y; set { if (place != null) place.y = value; else config.y = value; } }
        float Size { get => place?.scale ?? config.scale; set { if (place != null) place.scale = value; else config.scale = value; } }
        bool Mirrored => place?.mirror ?? config.mirror;

        static readonly List<PngAvatar> All = new List<PngAvatar>();

        /// <summary>How loud the voice is, 0..1. The microphone unless something else is plugged in.</summary>
        public Func<float> level;

        public bool Talking { get; private set; }
        public bool Blinking { get; private set; }
        /// <summary>The picture file on screen, or "" for the built-in sample.</summary>
        public string Shown { get; private set; } = "";
        public string Error { get; private set; }

        const float ViewHalf = 5f;          // orthographic size: the window is 10 units tall
        const float TalkLevel = 0.05f, BlinkSeconds = 0.14f, HopSeconds = 0.28f;

        readonly Dictionary<string, Texture2D> _textures = new Dictionary<string, Texture2D>();
        Texture2D[] _sample;
        Camera _cam;
        Transform _quad;
        Material _material;
        MeshRenderer _renderer;
        PngAvatar _held;
        float _talkUntil, _hopStart = -10f, _nextBlink, _blinkUntil;
        bool _dragging;
        Vector2 _dragFrom;

        void Start()
        {
            _cam = Camera.main;
            if (_cam == null) _cam = new GameObject("Main Camera") { tag = "MainCamera" }.AddComponent<Camera>();
            if (primary) SetUpCamera();

            var shader = Resources.Load<Shader>("MysticPng");
            if (shader == null)
            {
                Error = "The PNG shader is missing from this build.";
                Debug.LogError("[Mystic PNG] Resources/MysticPng.shader not found");
                enabled = false;
                return;
            }
            _material = new Material(shader);
            var go = new GameObject("PNG avatar");
            go.AddComponent<MeshFilter>().sharedMesh = Quad();
            _renderer = go.AddComponent<MeshRenderer>();
            _renderer.sharedMaterial = _material;
            _quad = go.transform;
            _nextBlink = Time.time + config.blinkEvery * UnityEngine.Random.Range(0.5f, 1.5f);
            All.Add(this);
        }

        void SetUpCamera()
        {
            _cam.orthographic = true;
            _cam.orthographicSize = ViewHalf;
            _cam.transform.SetPositionAndRotation(new Vector3(0f, 0f, -10f), Quaternion.identity);
            _cam.clearFlags = CameraClearFlags.SolidColor;
            // Tonemapping and bloom would change the artist's colours.
            _cam.GetUniversalAdditionalCameraData().renderPostProcessing = false;
        }

        void OnDestroy()
        {
            All.Remove(this);
            Reload();
            if (_quad != null) Destroy(_quad.gameObject);
            if (_material != null) Destroy(_material);
            if (_sample != null)
                foreach (var t in _sample) Destroy(t);
        }

        static Mesh Quad()
        {
            var mesh = new Mesh
            {
                vertices = new[] { new Vector3(-0.5f, -0.5f), new Vector3(-0.5f, 0.5f), new Vector3(0.5f, 0.5f), new Vector3(0.5f, -0.5f) },
                uv = new[] { new Vector2(0, 0), new Vector2(0, 1), new Vector2(1, 1), new Vector2(1, 0) },
                triangles = new[] { 0, 1, 2, 0, 2, 3 },
            };
            mesh.RecalculateBounds();
            return mesh;
        }

        public void Select(int expression)
        {
            if (expression >= 0 && expression < config.expressions.Count) config.current = expression;
        }

        /// <summary>Forgets loaded pictures, e.g. after a file was replaced.</summary>
        public void Reload()
        {
            foreach (var t in _textures.Values)
                if (t != null) Destroy(t);
            _textures.Clear();
        }

        void Update()
        {
            float now = Time.time;
            float loud = level != null ? level() : lipSync != null ? lipSync.Level : 0f;
            if (loud > TalkLevel) _talkUntil = now + config.holdSeconds;
            bool talking = loud > TalkLevel || now < _talkUntil;
            if (talking && !Talking) _hopStart = now;
            Talking = talking;

            if (!config.blink) Blinking = false;
            else
            {
                if (now >= _nextBlink)
                {
                    _blinkUntil = now + BlinkSeconds;
                    _nextBlink = now + config.blinkEvery * UnityEngine.Random.Range(0.5f, 1.5f);
                }
                Blinking = now < _blinkUntil;
            }

            if (primary)
            {
                Keys();
                Mouse_();
            }
            _renderer.enabled = !Hidden;
            _renderer.sortingOrder = order;
            Draw(now);
        }

        void Keys()
        {
            if (GUIUtility.keyboardControl != 0) return; // typing a name
            for (int i = 0; i < 9 && i < config.expressions.Count; i++)
                if (Hotkeys.Pressed(Key.Digit1 + i)) Select(i);
        }

        void Mouse_()
        {
            var mouse = Mouse.current;
            if (mouse == null || !Application.isFocused) { _dragging = false; return; }
            var at = mouse.position.ReadValue();
            bool overUi = !Ui.StreamMode && Ui.IsPointerOverUi(new Vector2(at.x, Screen.height - at.y));
            bool inside = at.x >= 0 && at.y >= 0 && at.x <= Screen.width && at.y <= Screen.height;

            if (mouse.leftButton.wasPressedThisFrame && inside && !overUi && !Ui.StreamMode)
            {
                _held = Under(at);
                _dragging = _held != null;
                _dragFrom = at;
            }
            if (!mouse.leftButton.isPressed) _dragging = false;
            if (_dragging && _held != null)
            {
                var moved = (at - _dragFrom) / Mathf.Max(1, Screen.height);
                _dragFrom = at;
                _held.X = Mathf.Clamp(_held.X + moved.x, -1.5f, 1.5f);
                _held.Y = Mathf.Clamp(_held.Y + moved.y, -1f, 1f);
            }
            float wheel = mouse.scroll.ReadValue().y;
            if (inside && !overUi && wheel != 0f)
            {
                var target = Under(at);
                if (target != null) target.Size = Mathf.Clamp(target.Size * (wheel > 0 ? 1.08f : 1f / 1.08f), 0.1f, 3f);
            }
        }

        // The topmost avatar under the pointer. Alone on screen, yours can be dragged from anywhere.
        PngAvatar Under(Vector2 screen)
        {
            var point = (Vector2)_cam.ScreenToWorldPoint(screen);
            PngAvatar best = null;
            int shown = 0;
            foreach (var avatar in All)
            {
                if (avatar.Hidden || avatar._quad == null) continue;
                shown++;
                var half = (Vector2)avatar._quad.localScale * 0.5f;
                var off = point - (Vector2)avatar._quad.position;
                if (Mathf.Abs(off.x) <= Mathf.Abs(half.x) && Mathf.Abs(off.y) <= half.y &&
                    (best == null || avatar.order >= best.order)) best = avatar;
            }
            return best != null ? best : shown <= 1 ? this : null;
        }

        void Draw(float now)
        {
            if (primary)
                _cam.backgroundColor = new Color(config.background[0], config.background[1], config.background[2],
                    _cam.backgroundColor.a);

            var picture = Picture();
            _material.mainTexture = picture;
            float dim = Talking ? 1f : 1f - Mathf.Clamp(config.dimWhenQuiet, 0f, 0.8f);
            _material.color = new Color(dim, dim, dim, 1f);

            float height = ViewHalf * 2f * 0.8f * Size;
            float width = height * picture.width / picture.height;
            float t = (now - _hopStart) / HopSeconds;
            float hop = t >= 0f && t < 1f ? Mathf.Sin(t * Mathf.PI) * config.bounce * 0.8f : 0f;
            _quad.localScale = new Vector3(Mirrored ? -width : width, height, 1f);
            _quad.position = new Vector3(X * ViewHalf * 2f, Y * ViewHalf * 2f + hop, 0f);
        }

        Texture2D Picture()
        {
            var file = config.Current.Resolve(Talking, Blinking);
            if (!string.IsNullOrEmpty(file))
            {
                var loaded = Load(file);
                if (loaded != null)
                {
                    Shown = file;
                    return loaded;
                }
            }
            Shown = "";
            _sample ??= PngSample.Make();
            return _sample[(Talking ? 1 : 0) + (Blinking ? 2 : 0)];
        }

        // A file that can't be read is remembered as missing, so it isn't retried every frame.
        Texture2D Load(string file)
        {
            if (_textures.TryGetValue(file, out var known)) return known;
            Texture2D texture = null;
            try
            {
                var path = Path.Combine(folder ?? PngConfig.ImageFolder, file);
                texture = new Texture2D(2, 2, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp };
                if (!texture.LoadImage(File.ReadAllBytes(path), true)) throw new InvalidDataException("not a PNG or JPEG");
                Error = null;
            }
            catch (Exception e)
            {
                if (texture != null) Destroy(texture);
                texture = null;
                Error = $"Couldn't open {file}";
                Debug.LogWarning($"[Mystic PNG] {file}: {e.Message}");
            }
            _textures[file] = texture;
            return texture;
        }
    }
}
