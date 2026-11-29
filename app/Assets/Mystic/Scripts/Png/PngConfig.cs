using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using UnityEngine;

namespace Mystic
{
    /// <summary>One expression: up to four pictures. Empty slots fall back to a simpler one (see Resolve).</summary>
    [Serializable]
    public class PngExpression
    {
        public string name = "Expression";
        // File names inside PngConfig.ImageFolder; empty = not set.
        public string idle = "", talk = "", blink = "", talkBlink = "";

        public static readonly string[] SlotNames = { "Idle", "Talking", "Blinking", "Talking + blink" };

        public string Get(int slot) => slot switch { 0 => idle, 1 => talk, 2 => blink, _ => talkBlink };

        public void Set(int slot, string file)
        {
            if (slot == 0) idle = file;
            else if (slot == 1) talk = file;
            else if (slot == 2) blink = file;
            else talkBlink = file;
        }

        /// <summary>The picture to show right now; "" if this expression has none at all.</summary>
        public string Resolve(bool talking, bool blinking)
        {
            if (talking && blinking && !string.IsNullOrEmpty(talkBlink)) return talkBlink;
            if (talking && !string.IsNullOrEmpty(talk)) return talk;
            if (blinking && !talking && !string.IsNullOrEmpty(blink)) return blink;
            for (int i = 0; i < 4; i++)
                if (!string.IsNullOrEmpty(Get(i))) return Get(i);
            return "";
        }
    }

    /// <summary>Where a friend's PNGtuber sits on your screen.</summary>
    [Serializable]
    public class PngPlacement
    {
        public string id = "";
        public float x, y;
        public float scale = 0.7f;
        public bool mirror;
    }

    /// <summary>Everything Mystic PNG remembers, saved to png.json. Pictures are copied into Documents/Mystic/PNG so
    /// moving or deleting the originals doesn't break an avatar.</summary>
    [Serializable]
    public class PngConfig
    {
        public List<PngExpression> expressions = new List<PngExpression>();
        public int current;

        public float scale = 1f;
        public float x, y;                 // fraction of the window height, from the centre
        public bool mirror;
        public float bounce = 0.5f;        // 0..1: hop when you start talking
        public float dimWhenQuiet;         // 0..0.8: how much darker while silent
        public bool blink = true;
        public float blinkEvery = 4f;      // average seconds between blinks
        public float holdSeconds = 0.2f;   // keeps the mouth open over short gaps between words

        public float[] background = { 0.16f, 0.20f, 0.30f };

        // Shared components' settings.
        public string micDevice = "";
        public float gateDb = -45f;
        public bool spoutEnabled;
        public bool transparent = true;
        public bool alwaysOnTop;
        public bool globalHotkeys = true;
        public string hotkeyModifier = "CtrlShift";

        // Friends. The account's sign-in token is kept separately (PngOnline).
        public string relayUrl = "";                 // empty = PngOnline.DefaultRelay
        public List<PngPlacement> onScreen = new List<PngPlacement>();

        public static string FilePath => Path.Combine(Application.persistentDataPath, "png.json");

        public static string ImageFolder => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Mystic", "PNG");

        public PngExpression Current
        {
            get
            {
                current = Mathf.Clamp(current, 0, expressions.Count - 1);
                return expressions[current];
            }
        }

        public static PngConfig Load(string path)
        {
            PngConfig config = null;
            if (File.Exists(path))
            {
                try
                {
                    // Replace, so the saved lists don't get appended to the defaults.
                    config = JsonConvert.DeserializeObject<PngConfig>(File.ReadAllText(path),
                        new JsonSerializerSettings { ObjectCreationHandling = ObjectCreationHandling.Replace });
                }
                catch (Exception e)
                {
                    // Keep the unreadable file: saving defaults over it would lose the avatar setup for good.
                    Debug.LogWarning($"[Mystic PNG] Could not read {path}: {e.Message}");
                    try { File.Copy(path, path + ".unreadable", true); }
                    catch (Exception copy) { Debug.LogWarning($"[Mystic PNG] Could not keep a copy: {copy.Message}"); }
                }
            }
            config ??= new PngConfig();
            if (config.expressions == null) config.expressions = new List<PngExpression>();
            config.expressions.RemoveAll(e => e == null);
            if (config.onScreen == null) config.onScreen = new List<PngPlacement>();
            config.onScreen.RemoveAll(p => p == null || string.IsNullOrEmpty(p.id));
            if (config.expressions.Count == 0) config.expressions.Add(new PngExpression { name = "Normal" });
            if (config.background == null || config.background.Length < 3) config.background = new[] { 0.16f, 0.20f, 0.30f };
            return config;
        }

        public string ToJson() => JsonConvert.SerializeObject(this, Formatting.Indented);

        /// <summary>Copies a picture into ImageFolder and returns the name it got there.</summary>
        public static string Import(string source)
        {
            Directory.CreateDirectory(ImageFolder);
            var bytes = File.ReadAllBytes(source);
            var stem = Path.GetFileNameWithoutExtension(source);
            var ext = Path.GetExtension(source).ToLowerInvariant();
            for (int n = 1; ; n++)
            {
                var name = n == 1 ? stem + ext : $"{stem} ({n}){ext}";
                var target = Path.Combine(ImageFolder, name);
                if (!File.Exists(target))
                {
                    File.WriteAllBytes(target, bytes);
                    return name;
                }
                // The same picture again: reuse it. A different one with the same name gets a number.
                var there = File.ReadAllBytes(target);
                if (there.AsSpan().SequenceEqual(bytes)) return name;
            }
        }
    }
}
