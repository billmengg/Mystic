using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Mystic
{
    /// <summary>
    /// One tracking-input to Live2D-parameter mapping. Same shape as an entry in a VTube Studio model's
    /// ParameterSettings, so a model prepared for VTube Studio drives the way its rigger tuned it.
    /// </summary>
    public sealed class Live2DParamMap
    {
        public string Output;   // Cubism parameter id
        public string Input;    // tracking input name; empty = driven by something else (breathing)
        public float InLo = 0f, InHi = 1f, OutLo = 0f, OutHi = 1f;
        public bool ClampInput = true, ClampOutput = true;
        public bool UseBreathing;
        public float Smoothing; // 0-100, VTube Studio's scale

        /// <summary>Linear map from the input range to the output range. Reversed ranges (hi &lt; lo) are fine.</summary>
        public float Map(float input)
        {
            float span = InHi - InLo;
            float t = Mathf.Abs(span) < 1e-6f ? 0f : (input - InLo) / span;
            if (ClampInput) t = Mathf.Clamp01(t);
            float v = OutLo + t * (OutHi - OutLo);
            if (ClampOutput) v = Mathf.Clamp(v, Mathf.Min(OutLo, OutHi), Mathf.Max(OutLo, OutHi));
            return v;
        }
    }

    public sealed class Live2DHotkeyDef
    {
        public string Name;
        public string Action; // ToggleExpression, RemoveAllExpressions, TriggerAnimation, ...
        public string File;   // file name only; found anywhere under the model folder
    }

    public enum Live2DBlend { Add, Multiply, Overwrite }

    /// <summary>A Cubism expression (.exp3.json): parameter nudges that fade in and out.</summary>
    public sealed class Live2DExpressionDef
    {
        public string Name;
        public float FadeIn = 0.25f, FadeOut = 0.25f;
        public readonly Dictionary<string, (float value, Live2DBlend blend)> ById =
            new Dictionary<string, (float, Live2DBlend)>();

        public static Live2DExpressionDef Load(string path, string name)
        {
            var json = JObject.Parse(File.ReadAllText(path));
            var def = new Live2DExpressionDef
            {
                Name = name,
                FadeIn = Mathf.Clamp((float?)json["FadeInTime"] ?? 0.25f, 0.05f, 1f),
                FadeOut = Mathf.Clamp((float?)json["FadeOutTime"] ?? 0.25f, 0.05f, 1f),
            };
            if (json["Parameters"] is JArray list)
            {
                foreach (var p in list)
                {
                    var id = (string)p["Id"];
                    if (string.IsNullOrEmpty(id)) continue;
                    var blend = Live2DBlend.Add;
                    var b = (string)p["Blend"];
                    if (string.Equals(b, "Multiply", StringComparison.OrdinalIgnoreCase)) blend = Live2DBlend.Multiply;
                    else if (string.Equals(b, "Overwrite", StringComparison.OrdinalIgnoreCase)) blend = Live2DBlend.Overwrite;
                    def.ById[id] = ((float?)p["Value"] ?? 0f, blend);
                }
            }
            return def;
        }
    }

    /// <summary>
    /// How a Live2D model is driven: which tracking input feeds which parameter, and the model's hotkeys. Read from the
    /// model's VTube Studio file (.vtube.json) when it has one, otherwise standard Cubism parameter names.
    /// </summary>
    public sealed class Live2DConfig
    {
        public readonly List<Live2DParamMap> Params = new List<Live2DParamMap>();
        public readonly List<Live2DHotkeyDef> Hotkeys = new List<Live2DHotkeyDef>();
        public bool FromVtubeStudio;
        public string Source = "built-in defaults";

        public static Live2DConfig Load(string model3Path)
        {
            var cfg = new Live2DConfig();
            var dir = Path.GetDirectoryName(model3Path);
            var stem = StemOf(model3Path);
            string vts = null;
            try
            {
                var exact = Path.Combine(dir, stem + ".vtube.json");
                if (File.Exists(exact)) vts = exact;
                else
                {
                    var any = Directory.GetFiles(dir, "*.vtube.json");
                    if (any.Length > 0) vts = any[0];
                }
                if (vts != null) cfg.ReadVtubeStudio(vts);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[Mystic] Could not read the VTube Studio file for {stem}: {e.Message}");
                cfg.Params.Clear();
                cfg.Hotkeys.Clear();
                cfg.FromVtubeStudio = false;
            }
            if (cfg.Params.Count == 0) cfg.AddDefaults();
            else cfg.Source = "the model's VTube Studio file";
            if (cfg.Hotkeys.Count == 0) cfg.FindExpressionFiles(dir);
            return cfg;
        }

        public static Live2DConfig Defaults()
        {
            var cfg = new Live2DConfig();
            cfg.AddDefaults();
            return cfg;
        }

        /// <summary>"大肥鱼.model3.json" gives "大肥鱼" (GetFileNameWithoutExtension would leave ".model3").</summary>
        public static string StemOf(string model3Path)
        {
            var name = Path.GetFileName(model3Path);
            const string suffix = ".model3.json";
            return name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ? name.Substring(0, name.Length - suffix.Length) : Path.GetFileNameWithoutExtension(name);
        }

        void ReadVtubeStudio(string path)
        {
            var json = JObject.Parse(File.ReadAllText(path));
            if (json["ParameterSettings"] is JArray ps)
            {
                foreach (var p in ps)
                {
                    var output = (string)p["OutputLive2D"];
                    if (string.IsNullOrEmpty(output)) continue;
                    Params.Add(new Live2DParamMap
                    {
                        Output = output,
                        Input = (string)p["Input"] ?? "",
                        InLo = (float?)p["InputRangeLower"] ?? 0f,
                        InHi = (float?)p["InputRangeUpper"] ?? 1f,
                        OutLo = (float?)p["OutputRangeLower"] ?? 0f,
                        OutHi = (float?)p["OutputRangeUpper"] ?? 1f,
                        ClampInput = (bool?)p["ClampInput"] ?? true,
                        ClampOutput = (bool?)p["ClampOutput"] ?? true,
                        UseBreathing = (bool?)p["UseBreathing"] ?? false,
                        Smoothing = (float?)p["Smoothing"] ?? 0f,
                    });
                }
            }
            if (json["Hotkeys"] is JArray hk)
            {
                foreach (var h in hk)
                {
                    Hotkeys.Add(new Live2DHotkeyDef
                    {
                        Name = (string)h["Name"] ?? "",
                        Action = (string)h["Action"] ?? "",
                        File = (string)h["File"] ?? "",
                    });
                }
            }
            FromVtubeStudio = Params.Count > 0;
        }

        // Models without a VTube Studio file: every .exp3.json in the folder becomes a toggle.
        void FindExpressionFiles(string dir)
        {
            try
            {
                foreach (var f in Directory.GetFiles(dir, "*.exp3.json", SearchOption.AllDirectories))
                {
                    var name = Path.GetFileName(f);
                    Hotkeys.Add(new Live2DHotkeyDef
                    {
                        Name = name.Substring(0, name.Length - ".exp3.json".Length),
                        Action = "ToggleExpression",
                        File = name,
                    });
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[Mystic] Could not list expressions: {e.Message}");
            }
        }

        void Add(string output, string input, float inLo, float inHi, float outLo, float outHi, float smoothing, bool breathing = false)
        {
            Params.Add(new Live2DParamMap
            {
                Output = output, Input = input, InLo = inLo, InHi = inHi, OutLo = outLo, OutHi = outHi,
                Smoothing = smoothing, UseBreathing = breathing,
            });
        }

        // Standard Cubism ids, for models without a VTube Studio file.
        void AddDefaults()
        {
            Add("ParamAngleX", "FaceAngleX", -30, 30, -30, 30, 10);
            Add("ParamAngleY", "FaceAngleY", -30, 30, -30, 30, 10);
            Add("ParamAngleZ", "FaceAngleZ", -30, 30, -30, 30, 10);
            Add("ParamBodyAngleX", "FaceAngleX", -30, 30, -10, 10, 20);
            Add("ParamBodyAngleY", "FaceAngleY", -30, 30, -10, 10, 20);
            Add("ParamBodyAngleZ", "FaceAngleZ", -30, 30, -10, 10, 20);
            Add("ParamEyeLOpen", "EyeOpenLeft", 0, 1, 0, 1, 4);
            Add("ParamEyeROpen", "EyeOpenRight", 0, 1, 0, 1, 4);
            Add("ParamEyeBallX", "EyeX", -1, 1, -1, 1, 8);
            Add("ParamEyeBallY", "EyeY", -1, 1, -1, 1, 8);
            Add("ParamBrowLY", "Brows", 0, 1, -1, 1, 20);
            Add("ParamBrowRY", "Brows", 0, 1, -1, 1, 20);
            Add("ParamMouthOpenY", "MouthOpen", 0, 1, 0, 1, 0);
            Add("ParamMouthForm", "MouthForm", -1, 1, -1, 1, 8);
            Add("ParamCheek", "CheekPuff", 0, 1, 0, 1, 20);
            Add("ParamBreath", "", 0, 1, 0, 1, 0, breathing: true);
            Source = "standard Live2D parameters";
        }
    }
}
