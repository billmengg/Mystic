using System;
using UnityEngine;

namespace Mystic
{
    /// <summary>
    /// Mystic PNG: a standalone PNGtuber app. Only these components are spawned, so there is no webcam tracker,
    /// network port or 3D avatar code running. It shares the microphone, hotkeys, window and Spout output with Mystic.
    /// </summary>
    public static class PngBootstrap
    {
        public static void Init()
        {
            if (UnityEngine.Object.FindFirstObjectByType<PngAvatar>() != null) return;

            var path = PngConfig.FilePath;
            var config = PngConfig.Load(path);

            // Built inactive, so every component has its settings before it first runs.
            var go = new GameObject("Mystic PNG");
            go.SetActive(false);

            var lipSync = go.AddComponent<LipSync>();
            lipSync.micEnabled = true;
            lipSync.vowels = false; // only loudness is needed
            lipSync.device = config.micDevice;
            lipSync.gateDb = config.gateDb;

            var spout = go.AddComponent<SpoutOutput>();
            spout.senderName = "Mystic PNG";
            spout.spoutEnabled = config.spoutEnabled;
            spout.transparent = config.transparent;

            var window = go.AddComponent<NativeWindow>();
            window.alwaysOnTop = config.alwaysOnTop;

            Hotkeys.GlobalEnabled = config.globalHotkeys;
            if (Enum.TryParse(config.hotkeyModifier, out Hotkeys.Modifier modifier)) Hotkeys.GlobalModifier = modifier;
            Ui.StreamMode = false;

            var avatar = go.AddComponent<PngAvatar>();
            avatar.config = config;
            avatar.lipSync = lipSync;

            var panel = go.AddComponent<PngPanel>();
            panel.config = config;
            panel.avatar = avatar;
            panel.lipSync = lipSync;
            panel.spout = spout;
            panel.window = window;
            panel.configPath = path;

            go.SetActive(true);
        }
    }
}
