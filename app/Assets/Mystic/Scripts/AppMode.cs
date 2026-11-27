using UnityEngine;

namespace Mystic
{
    /// <summary>
    /// The start screen: Mystic runs either as a 3D app (VRM avatars) or as a 2D app (Live2D Cubism models). Nothing
    /// loads until the user picks, and each side only lists its own models. An edition with one side (see Edition)
    /// skips the question; without the Cubism SDK there is only the 3D side.
    /// </summary>
    public class AppMode : MonoBehaviour
    {
        public enum Mode { Choose, ThreeD, TwoD }

        public static Mode Current { get; private set; } = Mode.Choose;
        /// <summary>True once a side has been chosen.</summary>
        public static bool Ready => Current != Mode.Choose;
        public static bool TwoD => Current == Mode.TwoD;

        bool _autoStart;

        public AvatarLoader loader;

        void Start()
        {
            Current = Mode.Choose;
            // Wait for the first Update, so every component's Start has subscribed to the loader before a model loads.
            _autoStart = !Edition.HasStartScreen;
        }

        public void Choose3D() => Choose(Mode.ThreeD);

        public void Choose2D() => Choose(Mode.TwoD);

        void Choose(Mode mode)
        {
            loader.Unload();
            Current = mode;
            loader.LoadStartupModel();
            Debug.Log($"[Mystic] Mode: {(mode == Mode.TwoD ? "2D" : "3D")}");
        }

        public void BackToStart()
        {
            Current = Mode.Choose;
            loader.Unload();
            Ui.StreamMode = false;
        }

        void Update()
        {
            if (!_autoStart) return;
            _autoStart = false;
            if (Edition.Has3D) Choose3D();
            else Choose2D();
        }

        void OnGUI()
        {
            if (Ready || !Edition.HasStartScreen) return;
            float s = Mathf.Clamp(Screen.height / 720f, 0.6f, 2.5f);
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(s, s, 1f));
            float w = 440f, h = 330f;
            var rect = new Rect((Screen.width / s - w) * 0.5f, (Screen.height / s - h) * 0.5f, w, h);
            Ui.Panel(rect, ChooseScreen);
        }

        void ChooseScreen()
        {
            Ui.Title("Mystic", Ui.Accent, "");
            Ui.Gap(8);
            Ui.Hint("What are you streaming with today?");
            Ui.Gap(10);
            if (Ui.Button("3D avatar  (VRM)", true)) Choose3D();
            Ui.Hint("A .vrm avatar: hair physics, arms and hands, lighting, 2D mode.");
            Ui.Gap(12);
            if (Ui.Button("2D model  (Live2D)", true)) Choose2D();
            Ui.Hint("A Live2D Cubism model (.model3.json), moved by your tracking.");
        }
    }
}
