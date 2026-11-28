using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

/// <summary>
/// Mystic > Build: builds one edition's Mystic.exe into build/Mystic-&lt;edition&gt; and puts the packaged tracker next
/// to it (build/dist/tracker, made with PyInstaller from tracker/). Each edition's name and version come from
/// installer/editions.json. The PNG edition needs no tracker. Personal models in StreamingAssets/Models are not
/// shipped; users add theirs with "Add model from file", which stores them in Documents/Mystic/Models.
/// </summary>
public static class MysticBuild
{
    // Shaders that are only looked up by name at runtime (UniVRM import, Mystic/Toon, Spout); a build drops them
    // unless they're "always included", and models would then render magenta. These only use multi_compile
    // keywords, so always-including them costs no more variants than referencing them would.
    static readonly string[] RuntimeShaders =
    {
        "Mystic/Toon",
        "VRM10/Universal Render Pipeline/MToon10",
        "UniGLTF/UniUnlit",
        "Hidden/UniGLTF/StandardMapImporter",
        "Hidden/Klak/Spout/Blit",
        // Live2D is shelved (LIVE2D.md). If it comes back, the Cubism SDK's runtime shaders go here again:
        // "Live2D Cubism/Mask", "Live2D Cubism/TransparentPicking" and the "Unlit/BlendMode/..." ones.
    };

    // URP Lit (UniGLTF's shader for plain glTF PBR materials) has so many shader_feature keywords that always-including
    // it means compiling ~600k variants. Instead keep-alive materials in Resources pull in just the keyword combinations
    // UniGLTF's URP importer can set (UrpBaseShaderContext / UrpLitContext).
    const string LitShader = "Universal Render Pipeline/Lit";
    static readonly string[] NotAlwaysIncluded = { LitShader, "Universal Render Pipeline/Unlit" };
    const string KeepDir = "Assets/Mystic/Resources/MysticShaderKeep";

    [MenuItem("Mystic/Build/Combined (3D + 2D)")]
    static void BuildCombined() => Build("all", null);

    [MenuItem("Mystic/Build/3D only")]
    static void Build3D() => Build("3d", "MYSTIC_EDITION_3D");

    [MenuItem("Mystic/Build/2D only")]
    static void Build2D() => Build("2d", "MYSTIC_EDITION_2D");

    [MenuItem("Mystic/Build/PNG only")]
    static void BuildPng() => Build("png", "MYSTIC_EDITION_PNG");

    static void Build(string edition, string define)
    {
        // A build with the Cubism SDK in it contains Live2D's runtime, which can't be given to anyone until Live2D
        // has agreed a publication licence. Live2D support is shelved, so refuse instead of shipping it by accident.
        if (Mystic.Live2DHostFactory.SdkPresent)
        {
            EditorUtility.DisplayDialog("Mystic build",
                "The Live2D Cubism SDK is in the project (Assets/Live2D), so this build would include Live2D's runtime.\n\n" +
                "Live2D support is shelved and its licence isn't settled. Move Assets/Live2D out of the project, " +
                "let Unity recompile, then build again. See LIVE2D.md.", "OK");
            return;
        }

        // The 2D side is the Cubism SDK, so until the licence is settled there is nothing a 2D build could contain.
        if (edition == "2d")
        {
            EditorUtility.DisplayDialog("Mystic build",
                "The 2D edition needs Live2D's Cubism SDK, and builds that include it are blocked until its " +
                "publication licence is settled. Use Play in the editor to work on 2D. See LIVE2D.md.", "OK");
            return;
        }

        var repo = Path.GetFullPath(Path.Combine(Application.dataPath, "..", ".."));
        var tracker = Path.Combine(repo, "build", "dist", "tracker");
        bool needsTracker = edition != "png"; // Mystic PNG has no webcam tracking
        if (needsTracker && !File.Exists(Path.Combine(tracker, "tracker.exe")))
        {
            EditorUtility.DisplayDialog("Mystic build",
                $"The packaged tracker is missing:\n{tracker}\\tracker.exe\n\nBuild it first with PyInstaller (see installer/README).", "OK");
            return;
        }

        var info = JObject.Parse(File.ReadAllText(Path.Combine(repo, "installer", "editions.json")))[edition];
        var name = (string)info["name"];
        var version = (string)info["version"];

        IncludeShaders();

        // The product name also decides where settings are saved, so each edition keeps its own. Name and version
        // are put back after the build, so the editor's settings don't change with whatever was built last.
        var editorName = PlayerSettings.productName;
        var editorVersion = PlayerSettings.bundleVersion;
        PlayerSettings.productName = name;
        PlayerSettings.companyName = "Mystic";
        PlayerSettings.bundleVersion = version;
        PlayerSettings.runInBackground = true;
        PlayerSettings.visibleInBackground = true;
        PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
        PlayerSettings.defaultScreenWidth = 1280;
        PlayerSettings.defaultScreenHeight = 720;
        PlayerSettings.resizableWindow = true;

        var outDir = Path.Combine(repo, "build", "Mystic-" + edition);
        // release.ps1 only packs a folder with this marker, so remove it until this build has fully succeeded.
        var marker = Path.Combine(outDir, "edition.json");
        if (File.Exists(marker)) File.Delete(marker);
        var scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray();
        if (scenes.Length == 0) scenes = new[] { "Assets/Scenes/SampleScene.unity" };

        BuildReport report;
        try
        {
            report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = scenes,
                locationPathName = Path.Combine(outDir, "Mystic.exe"),
                target = BuildTarget.StandaloneWindows64,
                options = BuildOptions.None,
                extraScriptingDefines = define == null ? new string[0] : new[] { define },
            });
        }
        finally
        {
            PlayerSettings.productName = editorName;
            PlayerSettings.bundleVersion = editorVersion;
            AssetDatabase.SaveAssets();
        }
        if (report.summary.result != BuildResult.Succeeded)
        {
            Debug.LogError($"[Mystic build] Failed: {report.summary.result}, {report.summary.totalErrors} errors. See the Console.");
            return;
        }

        // Personal / commissioned models must not ship inside the app.
        var bundledModels = Path.Combine(outDir, "Mystic_Data", "StreamingAssets", "Models");
        if (Directory.Exists(bundledModels)) Directory.Delete(bundledModels, true);
        foreach (var dir in Directory.GetDirectories(outDir, "*_DoNotShip")) Directory.Delete(dir, true);

        var trackerOut = Path.Combine(outDir, "Tracker");
        if (Directory.Exists(trackerOut)) Directory.Delete(trackerOut, true);
        if (needsTracker) CopyDirectory(tracker, trackerOut);

        File.WriteAllText(marker, new JObject { ["edition"] = edition, ["version"] = version }.ToString());

        Debug.Log($"[Mystic build] Done: {name} {version} in {outDir} " +
                  $"({report.summary.totalSize / (1024 * 1024)} MB player{(needsTracker ? " + tracker" : "")}). " +
                  $"Next: installer/release.ps1 -Edition {edition}");
        EditorUtility.RevealInFinder(Path.Combine(outDir, "Mystic.exe"));
    }

    static void IncludeShaders()
    {
        var settings = AssetDatabase.LoadAssetAtPath<Object>("ProjectSettings/GraphicsSettings.asset");
        var so = new SerializedObject(settings);
        var list = so.FindProperty("m_AlwaysIncludedShaders");
        foreach (var name in NotAlwaysIncluded)
        {
            var shader = Shader.Find(name);
            for (int i = list.arraySize - 1; i >= 0; i--)
            {
                if (shader == null || list.GetArrayElementAtIndex(i).objectReferenceValue != shader) continue;
                list.DeleteArrayElementAtIndex(i);
                Debug.Log($"[Mystic build] No longer always including {name}");
            }
        }
        foreach (var name in RuntimeShaders)
        {
            var shader = Shader.Find(name);
            if (shader == null)
            {
                Debug.LogWarning($"[Mystic build] Shader not found, not included: {name}");
                continue;
            }
            bool present = false;
            for (int i = 0; i < list.arraySize; i++)
                if (list.GetArrayElementAtIndex(i).objectReferenceValue == shader) present = true;
            if (present) continue;
            list.InsertArrayElementAtIndex(list.arraySize);
            list.GetArrayElementAtIndex(list.arraySize - 1).objectReferenceValue = shader;
            Debug.Log($"[Mystic build] Always including shader {name}");
        }
        so.ApplyModifiedProperties();
        KeepLitVariants();
        AssetDatabase.SaveAssets();
    }

    static void KeepLitVariants()
    {
        var lit = Shader.Find(LitShader);
        if (lit == null)
        {
            Debug.LogWarning($"[Mystic build] Shader not found: {LitShader}");
            return;
        }
        if (!Directory.Exists(KeepDir))
        {
            Directory.CreateDirectory(KeepDir);
            AssetDatabase.Refresh();
        }
        // surface: opaque / alpha clip / transparent / transparent premultiplied; then optional maps.
        string[][] surfaces =
        {
            new string[0],
            new[] { "_ALPHATEST_ON" },
            new[] { "_SURFACE_TYPE_TRANSPARENT" },
            new[] { "_SURFACE_TYPE_TRANSPARENT", "_ALPHAPREMULTIPLY_ON" },
        };
        string[] maps = { "_NORMALMAP", "_EMISSION", "_OCCLUSIONMAP", "_METALLICSPECGLOSSMAP" };
        int made = 0;
        for (int s = 0; s < surfaces.Length; s++)
        for (int m = 0; m < 1 << maps.Length; m++)
        {
            var path = $"{KeepDir}/Lit_{s}_{m}.mat";
            if (File.Exists(path)) continue;
            var mat = new Material(lit);
            foreach (var k in surfaces[s]) mat.EnableKeyword(k);
            for (int b = 0; b < maps.Length; b++)
                if ((m & (1 << b)) != 0) mat.EnableKeyword(maps[b]);
            AssetDatabase.CreateAsset(mat, path);
            made++;
        }
        if (made > 0) Debug.Log($"[Mystic build] Created {made} keep-alive materials for {LitShader} in {KeepDir}");
    }

    static void CopyDirectory(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)), true);
        foreach (var dir in Directory.GetDirectories(from)) CopyDirectory(dir, Path.Combine(to, Path.GetFileName(dir)));
    }
}
