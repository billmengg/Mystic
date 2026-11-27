using UnityEngine;

namespace Mystic
{
    /// <summary>
    /// The start screen: Mystic runs either as a 3D app (a VRM avatar it draws itself) or as a 2D app (a model loaded
    /// in VTube Studio: Mystic sends it the tracking and shows its Spout2 picture). Nothing loads until the user picks.
    /// 2D shows a checklist and starts once VTube Studio's picture arrives. The settings panel only shows the controls
    /// that work for the chosen side. A single-sided edition (see Edition) skips the question and starts its side.
    /// </summary>
    public class AppMode : MonoBehaviour
    {
        public enum Mode { Choose, ThreeD, TwoD }

        public static Mode Current { get; private set; } = Mode.Choose;
        /// <summary>True once the chosen side is running (2D: once the picture has arrived).</summary>
        public static bool Ready => Current == Mode.ThreeD || (Current == Mode.TwoD && _started2D);
        public static bool TwoD => Current == Mode.TwoD;

        static bool _started2D;
        bool _autoStart;

        public AvatarLoader loader;
        public AvatarDriver driver;
        public VtsPlugin vts;
        public SpoutAvatar spoutAvatar;

        void Start()
        {
            // Settings from the last run could have the 2D links switched on; the start screen decides.
            Current = Mode.Choose;
            _started2D = false;
            SetTwoDLinks(false);
            // Wait for the first Update, so every component's Start has subscribed to the loader before a model loads.
            _autoStart = !Edition.HasStartScreen;
        }

        public void Choose3D()
        {
            Current = Mode.ThreeD;
            SetTwoDLinks(false);
            loader.LoadStartupModel();
            Debug.Log("[Mystic] Mode: 3D");
        }

        public void Choose2D()
        {
            Current = Mode.TwoD;
            _started2D = false;
            loader.Unload();
            spoutAvatar.fitToFrame = true;
            SetTwoDLinks(true);
            Debug.Log("[Mystic] Mode: 2D (waiting for VTube Studio's Spout2 picture)");
        }

        public void BackToStart()
        {
            Current = Mode.Choose;
            _started2D = false;
            SetTwoDLinks(false);
            loader.Unload();
            Ui.StreamMode = false;
        }

        void SetTwoDLinks(bool on)
        {
            if (vts != null) vts.vtsEnabled = on;
            if (spoutAvatar != null) spoutAvatar.sourceEnabled = on;
        }

        void Update()
        {
            if (_autoStart)
            {
                _autoStart = false;
                if (Edition.Has3D) Choose3D();
                else Choose2D();
            }
            if (Current == Mode.TwoD && !_started2D && spoutAvatar != null && spoutAvatar.Receiving)
            {
                _started2D = true;
                Debug.Log("[Mystic] 2D started: VTube Studio's picture is coming in");
            }
        }

        void OnGUI()
        {
            if (Ready || (Current == Mode.Choose && !Edition.HasStartScreen)) return;
            float s = Mathf.Clamp(Screen.height / 720f, 0.6f, 2.5f);
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(s, s, 1f));
            float w = 440f, h = Current == Mode.Choose ? 330f : 400f;
            var rect = new Rect((Screen.width / s - w) * 0.5f, (Screen.height / s - h) * 0.5f, w, h);
            Ui.Panel(rect, Current == Mode.Choose ? (System.Action)ChooseScreen : WaitingScreen);
        }

        void ChooseScreen()
        {
            Ui.Title("Mystic", Ui.Accent, "");
            Ui.Gap(8);
            Ui.Hint("What are you streaming with today?");
            Ui.Gap(10);
            if (Ui.Button("3D avatar  (VRM)", true)) Choose3D();
            Ui.Hint("Mystic draws your .vrm avatar: hair physics, arms and hands, lighting, 2D mode.");
            Ui.Gap(12);
            if (Ui.Button("2D model  (VTube Studio)", true)) Choose2D();
            Ui.Hint("Your model stays in VTube Studio. Mystic sends it your tracking and shows its picture here.");
        }

        void WaitingScreen()
        {
            Ui.Title("Mystic  2D", Ui.Warn, "Waiting");
            Ui.Gap(6);
            Ui.Hint("Starts by itself as soon as VTube Studio's picture arrives.");

            Ui.Section("1. Tracking");
            switch (driver != null ? driver.State : AvatarDriver.TrackerState.NoData)
            {
                case AvatarDriver.TrackerState.Tracking: Step(true, "Tracker running, face found."); break;
                case AvatarDriver.TrackerState.NoFace: Step(true, "Tracker running (no face in view yet)."); break;
                default: Step(false, "Starting the webcam tracker..."); break;
            }

            Ui.Section("2. VTube Studio connection");
            if (vts == null) Step(false, "Unavailable.");
            else if (vts.Sending) Step(true, $"Connected{(vts.ModelName.Length > 0 ? $": {vts.ModelName}" : "")}.");
            else Step(false, vts.Message.Length > 0 ? vts.Message
                : "Open VTube Studio, load your model, and switch on Start API in its settings.");

            Ui.Section("3. VTube Studio picture (Spout2)");
            if (spoutAvatar == null) Step(false, "Unavailable.");
            else if (spoutAvatar.Receiving) Step(true, "Receiving.");
            else if (spoutAvatar.Sources.Length == 0) Step(false, "In VTube Studio's settings, switch on Spout2 output.");
            else Step(false, $"Found {string.Join(", ", spoutAvatar.Sources)}; waiting for a frame...");

            GUILayout.FlexibleSpace();
            if (Edition.HasStartScreen && Ui.Button("Back")) BackToStart();
        }

        static void Step(bool done, string text) => Ui.Hint((done ? "Done:  " : "Waiting:  ") + text);
    }
}
