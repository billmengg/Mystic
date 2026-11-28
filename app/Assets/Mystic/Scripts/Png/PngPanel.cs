using System;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Mystic
{
    /// <summary>Mystic PNG's settings panel, and saving: the config is written once a second when something changed.</summary>
    public class PngPanel : MonoBehaviour
    {
        public PngConfig config;
        public PngAvatar avatar;
        public LipSync lipSync;
        public SpoutOutput spout;
        public NativeWindow window;
        public string configPath;

        static readonly string[] TabNames = { "Avatar", "Voice", "Look", "Stream" };
        static readonly Color[] Backgrounds =
        {
            new Color(0.16f, 0.20f, 0.30f), Color.black, Color.white,
            new Color(0f, 1f, 0f), new Color(1f, 0f, 1f), new Color(0f, 0f, 1f),
        };

        int _tab;
        Vector2 _scroll;
        int _pickSlot = -1;      // a picture slot waiting for the file dialog (opened from Update, not OnGUI)
        string _status = "";
        string _saved;
        float _nextSave;
        bool _streamArmed;

        public int Tab { get => _tab; set => _tab = Mathf.Clamp(value, 0, TabNames.Length - 1); }

        void Start() => _saved = config.ToJson();

        void Update()
        {
            if (GUIUtility.keyboardControl == 0 && (Hotkeys.Pressed(Key.H) || Hotkeys.Pressed(Key.F2)))
                Ui.StreamMode = !Ui.StreamMode;
            // A click in the window brings the panel back; armed a frame late so the click that hid it doesn't count.
            var mouse = Mouse.current;
            if (Ui.StreamMode && _streamArmed && Application.isFocused && mouse != null && mouse.leftButton.wasPressedThisFrame)
                Ui.StreamMode = false;
            _streamArmed = Ui.StreamMode;

            if (_pickSlot >= 0) Pick();

            if (Time.unscaledTime >= _nextSave)
            {
                _nextSave = Time.unscaledTime + 1f;
                Save();
            }
        }

        void OnApplicationQuit() => Save();

        void Save()
        {
            // Settings that live on shared components are copied back first.
            config.micDevice = lipSync.device ?? "";
            config.gateDb = lipSync.gateDb;
            config.spoutEnabled = spout.spoutEnabled;
            config.transparent = spout.transparent;
            config.alwaysOnTop = window.alwaysOnTop;
            config.globalHotkeys = Hotkeys.GlobalEnabled;
            config.hotkeyModifier = Hotkeys.GlobalModifier.ToString();

            var json = config.ToJson();
            if (json == _saved) return;
            try
            {
                File.WriteAllText(configPath, json);
                _saved = json;
            }
            catch (Exception e)
            {
                _status = "Couldn't save your settings.";
                Debug.LogWarning($"[Mystic PNG] Could not write {configPath}: {e.Message}");
            }
        }

        void Pick()
        {
            int slot = _pickSlot;
            _pickSlot = -1;
            var path = NativeWindow.OpenFile($"{PngExpression.SlotNames[slot]} picture",
                "Pictures (*.png;*.jpg)\0*.png;*.jpg;*.jpeg\0All files (*.*)\0*.*\0\0");
            if (path == null) return;
            try
            {
                var name = PngConfig.Import(path);
                avatar.Reload();
                config.Current.Set(slot, name);
                _status = "";
            }
            catch (Exception e)
            {
                _status = "Couldn't add that picture.";
                Debug.LogWarning($"[Mystic PNG] {path}: {e.Message}");
            }
        }

        void OnGUI()
        {
            if (Ui.StreamMode) return;
            float s = Mathf.Clamp(Screen.height / 720f, 0.6f, 2.5f);
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(s, s, 1f));
            var rect = new Rect(12f, 12f, 320f, Screen.height / s - 24f);
            Ui.Panel(rect, Content);
        }

        void Content()
        {
            Ui.Title("Mystic PNG", lipSync.Active ? Ui.Good : Ui.Warn,
                !lipSync.Active ? "No microphone" : avatar.Talking ? "Talking" : "Listening");
            _tab = Ui.Tabs(TabNames, _tab);
            _scroll = GUILayout.BeginScrollView(_scroll);
            if (_tab == 0) AvatarTab();
            else if (_tab == 1) VoiceTab();
            else if (_tab == 2) LookTab();
            else StreamTab();
            var problem = avatar.Error ?? (_status.Length > 0 ? _status : null);
            if (problem != null) Ui.Hint(problem);
            GUILayout.EndScrollView();
        }

        void AvatarTab()
        {
            Ui.Section("Expressions");
            for (int i = 0; i < config.expressions.Count; i++)
            {
                var label = i < 9 ? $"{i + 1}   {config.expressions[i].name}" : config.expressions[i].name;
                if (Ui.ListRow(label, i == config.current)) config.current = i;
                Ui.Gap(2);
            }
            if (config.expressions.Count < 9 && Ui.Button("Add an expression"))
            {
                config.expressions.Add(new PngExpression { name = $"Expression {config.expressions.Count + 1}" });
                config.current = config.expressions.Count - 1;
            }

            var expression = config.Current;
            Ui.Section("This expression");
            expression.name = Ui.TextField("Name", expression.name);
            for (int slot = 0; slot < 4; slot++)
            {
                var file = expression.Get(slot);
                Ui.Label(PngExpression.SlotNames[slot]);
                Ui.Hint(string.IsNullOrEmpty(file) ? "No picture" : file);
                GUILayout.BeginHorizontal();
                if (Ui.Button(string.IsNullOrEmpty(file) ? "Choose picture" : "Change")) _pickSlot = slot;
                if (!string.IsNullOrEmpty(file) && Ui.Button("Clear")) expression.Set(slot, "");
                GUILayout.EndHorizontal();
                Ui.Gap();
            }
            Ui.Hint("Use PNGs with a transparent background, all the same size. Only the first is needed; a sample " +
                    "face shows until you add one.");
            Ui.Gap();
            if (config.expressions.Count > 1 && Ui.Button("Remove this expression"))
            {
                config.expressions.RemoveAt(config.current);
                config.current = Mathf.Max(0, config.current - 1);
            }
        }

        void VoiceTab()
        {
            Ui.Section("Microphone");
            if (Ui.ListRow("System default", string.IsNullOrEmpty(lipSync.device))) lipSync.device = "";
            foreach (var device in Microphone.devices)
            {
                Ui.Gap(2);
                if (Ui.ListRow(device, lipSync.device == device)) lipSync.device = device;
            }
            if (!lipSync.micEnabled)
            {
                Ui.Hint(lipSync.Error ?? "The microphone is off.");
                if (Ui.Button("Try again", true)) lipSync.micEnabled = true;
            }

            Ui.Section("Sensitivity");
            Ui.Meter("Your voice", Mathf.InverseLerp(-70f, -10f, lipSync.Db));
            Ui.Meter("Ignored below", Mathf.InverseLerp(-70f, -10f, lipSync.gateDb));
            lipSync.gateDb = Ui.Slider("Ignore sound below (dB)", lipSync.gateDb, -70f, -10f, "0");
            Ui.Hint("Raise it if background noise opens the mouth; lower it if quiet speech doesn't.");
            config.holdSeconds = Ui.Slider("Hold after speaking (s)", config.holdSeconds, 0f, 0.8f);
        }

        void LookTab()
        {
            Ui.Section("Placement");
            Ui.Hint("Drag the avatar to move it and scroll to resize it.");
            config.scale = Ui.Slider("Size", config.scale, 0.1f, 3f);
            config.mirror = Ui.Toggle("Mirror", config.mirror);
            if (Ui.Button("Centre it"))
            {
                config.x = config.y = 0f;
                config.scale = 1f;
            }
            Ui.Section("Movement");
            config.bounce = Ui.Slider("Bounce when you speak", config.bounce, 0f, 1f);
            config.dimWhenQuiet = Ui.Slider("Darken while quiet", config.dimWhenQuiet, 0f, 0.8f);
            config.blink = Ui.Toggle("Blink", config.blink);
            if (config.blink) config.blinkEvery = Ui.Slider("Seconds between blinks", config.blinkEvery, 1f, 12f, "0.0");
            Ui.Section("Background");
            var current = new Color(config.background[0], config.background[1], config.background[2]);
            int picked = Ui.Swatches(Backgrounds, current);
            if (picked >= 0)
                config.background = new[] { Backgrounds[picked].r, Backgrounds[picked].g, Backgrounds[picked].b };
        }

        void StreamTab()
        {
            Ui.Section("OBS");
            spout.spoutEnabled = Ui.Toggle("Send to OBS (Spout2)", spout.spoutEnabled);
            if (spout.spoutEnabled) spout.transparent = Ui.Toggle("Transparent background", spout.transparent);
            Ui.Hint(spout.Error ?? "In OBS, add a Spout2 Capture source (needs the Spout2 plugin) and pick " +
                    $"\"{spout.senderName}\". Without the plugin, capture the window and key out a green background.");

            Ui.Section("Window");
            window.alwaysOnTop = Ui.Toggle("Always on top", window.alwaysOnTop);
            Ui.Gap();
            if (Ui.Button("Hide this panel  (H)", true)) Ui.StreamMode = true;
            Ui.Hint("Press H or click the window to bring it back.");

            Ui.Section("Hotkeys");
            Ui.Hint("1 to 9 pick an expression.");
            Hotkeys.GlobalEnabled = Ui.Toggle("Work while another app is focused", Hotkeys.GlobalEnabled);
            if (Hotkeys.GlobalEnabled)
            {
                GUILayout.BeginHorizontal();
                foreach (var m in new[] { Hotkeys.Modifier.CtrlShift, Hotkeys.Modifier.CtrlAlt, Hotkeys.Modifier.Alt })
                    if (Ui.Chip(Hotkeys.ModifierLabel(m), Hotkeys.GlobalModifier == m)) Hotkeys.GlobalModifier = m;
                GUILayout.EndHorizontal();
                Ui.Hint($"In other apps, hold {Hotkeys.ModifierLabel(Hotkeys.GlobalModifier)} with the number.");
            }
        }
    }
}
