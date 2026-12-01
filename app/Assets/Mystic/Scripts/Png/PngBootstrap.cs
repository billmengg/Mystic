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

            // -profile <name> keeps separate settings and sign-in, to run two copies side by side.
            var profile = System.Text.RegularExpressions.Regex.Replace(Argument("-profile") ?? "", "[^A-Za-z0-9_-]", "");
            var suffix = profile.Length > 0 ? "-" + profile : "";
            var path = System.IO.Path.Combine(Application.persistentDataPath, $"png{suffix}.json");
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

            // Friends needs a server; until one is deployed (DefaultRelay) it only exists with -relay.
            var relay = Argument("-relay");
            if (PngOnline.DefaultRelay.Length > 0 || !string.IsNullOrEmpty(relay))
            {
                var online = go.AddComponent<PngOnline>();
                online.config = config;
                online.avatar = avatar;
                online.suffix = suffix;
                online.serverOverride = relay;
                online.testUser = Argument("-devuser");
                panel.online = online;
            }

            go.SetActive(true);
        }

        static string Argument(string name)
        {
            var args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
    }
}
