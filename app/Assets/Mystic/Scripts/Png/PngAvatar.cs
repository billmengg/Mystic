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
    /// </summary>
    public class PngAvatar : MonoBehaviour
    {
        public PngConfig config;
        public LipSync lipSync;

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
        float _talkUntil, _hopStart = -10f, _nextBlink, _blinkUntil;
        bool _dragging;
        Vector2 _dragFrom;

        void Start()
        {
            _cam = Camera.main;
            if (_cam == null) _cam = new GameObject("Main Camera") { tag = "MainCamera" }.AddComponent<Camera>();
            _cam.orthographic = true;
            _cam.orthographicSize = ViewHalf;
            _cam.transform.SetPositionAndRotation(new Vector3(0f, 0f, -10f), Quaternion.identity);
            _cam.clearFlags = CameraClearFlags.SolidColor;
            // Tonemapping and bloom would change the artist's colours.
            _cam.GetUniversalAdditionalCameraData().renderPostProcessing = false;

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
            go.AddComponent<MeshRenderer>().sharedMaterial = _material;
            _quad = go.transform;
            _nextBlink = Time.time + config.blinkEvery;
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

            Keys();
            Mouse_();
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
                _dragging = true;
                _dragFrom = at;
            }
            if (!mouse.leftButton.isPressed) _dragging = false;
            if (_dragging)
            {
                var moved = (at - _dragFrom) / Mathf.Max(1, Screen.height);
                _dragFrom = at;
                config.x = Mathf.Clamp(config.x + moved.x, -1.5f, 1.5f);
                config.y = Mathf.Clamp(config.y + moved.y, -1f, 1f);
            }
            float wheel = mouse.scroll.ReadValue().y;
            if (inside && !overUi && wheel != 0f)
                config.scale = Mathf.Clamp(config.scale * (wheel > 0 ? 1.08f : 1f / 1.08f), 0.1f, 3f);
        }

        void Draw(float now)
        {
            var back = new Color(config.background[0], config.background[1], config.background[2], _cam.backgroundColor.a);
            _cam.backgroundColor = back;

            var picture = Picture();
            _material.mainTexture = picture;
            float dim = Talking ? 1f : 1f - Mathf.Clamp(config.dimWhenQuiet, 0f, 0.8f);
            _material.color = new Color(dim, dim, dim, 1f);

            float height = ViewHalf * 2f * 0.8f * config.scale;
            float width = height * picture.width / picture.height;
            float t = (now - _hopStart) / HopSeconds;
            float hop = t >= 0f && t < 1f ? Mathf.Sin(t * Mathf.PI) * config.bounce * 0.8f : 0f;
            _quad.localScale = new Vector3(config.mirror ? -width : width, height, 1f);
            _quad.position = new Vector3(config.x * ViewHalf * 2f, config.y * ViewHalf * 2f + hop, 0f);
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
                var path = Path.Combine(PngConfig.ImageFolder, file);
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
