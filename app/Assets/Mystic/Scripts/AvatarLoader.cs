using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UniVRM10;
using UnityEngine;

namespace Mystic
{
    public enum ModelKind { Vrm, Live2D }

    /// <summary>
    /// Loads a 3D avatar (.vrm, VRM 0.x is migrated to 1.0) or a Live2D model (.model3.json) at runtime. Startup path
    /// priority: --vrm command-line argument, the last model you picked, the Vrm Path field, then the first model in
    /// StreamingAssets/Models.
    /// </summary>
    public class AvatarLoader : MonoBehaviour
    {
        // Each side remembers its own last model.
        static string LastModelKey => AppMode.TwoD ? "Mystic.LastModel2D" : "Mystic.LastModel";

        /// <summary>Whether the running side (3D or 2D) can show this model.</summary>
        static bool Fits(string path) =>
            IsLive2DPath(path) == AppMode.TwoD && (!IsLive2DPath(path) || Live2DHostFactory.SdkPresent);

        public string vrmPath;
        public Live2DDriver live2D;

        /// <summary>The loaded 3D avatar; null while a Live2D model is showing.</summary>
        public Vrm10Instance Avatar { get; private set; }
        public ModelKind CurrentKind { get; private set; } = ModelKind.Vrm;
        public string CurrentPath { get; private set; }
        public bool Loading { get; private set; }
        /// <summary>Why the last Live2D model couldn't be shown (empty when fine).</summary>
        public string Live2DStatus { get; private set; } = "";
        public event Action<Vrm10Instance> Loaded;

        // Models shipped inside the app (read-only once installed) and the user's own folder (where "Add model"
        // copies to). In the editor both are StreamingAssets/Models.
        public static string BundledModelsDirectory => Path.Combine(Application.streamingAssetsPath, "Models");

        public static string ModelsDirectory => Application.isEditor
            ? BundledModelsDirectory
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Mystic", "Models");

        public static bool IsLive2DPath(string path) =>
            path != null && path.EndsWith(".model3.json", StringComparison.OrdinalIgnoreCase);

        /// <summary>Name to show in the model list.</summary>
        public static string DisplayName(string path) =>
            IsLive2DPath(path) ? Live2DConfig.StemOf(path) + "  (Live2D)" : Path.GetFileNameWithoutExtension(path);

        /// <summary>
        /// Loads the remembered (or first) model of the chosen side. Called by AppMode, so nothing loads while the user
        /// is still choosing.
        /// </summary>
        public async void LoadStartupModel()
        {
            if (Avatar != null || Loading) return;
            var path = ResolveStartupPath();
            if (path == null)
            {
                Debug.LogWarning(AppMode.TwoD
                    ? "[Mystic] No Live2D model found. Add one with Model > Add model from file."
                    : "[Mystic] No model found. Put a .vrm in Assets/StreamingAssets/Models, set Vrm Path on the " +
                      "Mystic object, or pass --vrm <path>.");
                return;
            }
            await Load(path);
        }

        /// <summary>The models the chosen side can show.</summary>
        public static List<string> ListModels()
        {
            var files = new List<string>();
            foreach (var dir in new[] { ModelsDirectory, BundledModelsDirectory }.Distinct())
            {
                if (!Directory.Exists(dir)) continue;
                try
                {
                    // Live2D models are folders; the .model3.json inside is the entry point.
                    files.AddRange(AppMode.TwoD
                        ? Directory.GetFiles(dir, "*.model3.json", SearchOption.AllDirectories)
                        : Directory.GetFiles(dir, "*.vrm"));
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[Mystic] Could not scan {dir} for models: {e.Message}");
                }
            }
            return files.Where(Fits).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(f => DisplayName(f), StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        string ResolveStartupPath()
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == "--vrm" && Fits(args[i + 1])) return args[i + 1];

            var last = PlayerPrefs.GetString(LastModelKey, "");
            if (!string.IsNullOrEmpty(last) && File.Exists(last) && Fits(last)) return last;

            if (!string.IsNullOrEmpty(vrmPath) && File.Exists(vrmPath) && Fits(vrmPath)) return vrmPath;

            return ListModels().FirstOrDefault();
        }

        /// <summary>
        /// Copies a model into the Models folder and loads it. A .vrm brings its .mystic.json along; a Live2D model
        /// brings its whole folder (textures, physics, expressions and the VTube Studio file).
        /// </summary>
        public async Task AddModel(string sourcePath)
        {
            try
            {
                if (IsLive2DPath(sourcePath) && !Live2DHostFactory.SdkPresent)
                {
                    Live2DStatus = Live2DHostFactory.MissingSdkMessage;
                    return;
                }
                var dir = ModelsDirectory;
                Directory.CreateDirectory(dir);
                string dest;
                if (IsLive2DPath(sourcePath))
                {
                    var srcDir = Path.GetDirectoryName(Path.GetFullPath(sourcePath));
                    bool inside = new[] { ModelsDirectory, BundledModelsDirectory }.Any(m => IsUnder(srcDir, m));
                    if (inside)
                    {
                        dest = sourcePath;
                    }
                    else
                    {
                        var destDir = Path.Combine(dir, new DirectoryInfo(srcDir).Name);
                        CopyDirectory(srcDir, destDir);
                        dest = Path.Combine(destDir, Path.GetFileName(sourcePath));
                        Debug.Log($"[Mystic] Added Live2D model folder {new DirectoryInfo(srcDir).Name} to the Models folder");
                    }
                }
                else
                {
                    dest = Path.Combine(dir, Path.GetFileName(sourcePath));
                    if (!string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
                    {
                        File.Copy(sourcePath, dest, true);
                        var sidecar = AvatarProfile.SidecarFor(sourcePath);
                        if (File.Exists(sidecar)) File.Copy(sidecar, AvatarProfile.SidecarFor(dest), true);
                        Debug.Log($"[Mystic] Added {Path.GetFileName(sourcePath)} to the Models folder");
                    }
                }
                await Load(dest);
            }
            catch (Exception e)
            {
                Debug.LogError($"[Mystic] Could not add {sourcePath}: {e.Message}");
            }
        }

        static bool IsUnder(string path, string root)
        {
            var p = Path.GetFullPath(path).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            var r = Path.GetFullPath(root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            return p.StartsWith(r, StringComparison.OrdinalIgnoreCase);
        }

        static void CopyDirectory(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (var file in Directory.GetFiles(from))
                File.Copy(file, Path.Combine(to, Path.GetFileName(file)), true);
            foreach (var sub in Directory.GetDirectories(from))
                CopyDirectory(sub, Path.Combine(to, Path.GetFileName(sub)));
        }

        public async Task Load(string path)
        {
            if (Loading) return;
            Loading = true;
            try
            {
                if (IsLive2DPath(path)) LoadLive2D(path);
                else await LoadVrm(path);
            }
            catch (Exception e)
            {
                Debug.LogError($"[Mystic] Failed to load {path}: {e}");
            }
            finally
            {
                Loading = false;
            }
        }

        void LoadLive2D(string path)
        {
            if (live2D == null)
            {
                Live2DStatus = Live2DHostFactory.MissingSdkMessage;
                return;
            }
            if (!live2D.Load(path, out var error))
            {
                Live2DStatus = error ?? "Could not load the Live2D model.";
                Debug.LogWarning($"[Mystic] {Live2DStatus}");
                return; // whatever was showing stays
            }

            // The 3D avatar steps aside; its drivers see the destroyed instance and idle.
            if (Avatar != null) Destroy(Avatar.gameObject);
            Avatar = null;
            CurrentKind = ModelKind.Live2D;
            CurrentPath = path;
            Live2DStatus = "";
            PlayerPrefs.SetString(LastModelKey, path);
            Debug.Log($"[Mystic] Loaded Live2D model {live2D.ModelName}");
        }

        /// <summary>Removes whatever is showing (switching sides). The drivers see it gone and idle.</summary>
        public void Unload()
        {
            if (Avatar != null) Destroy(Avatar.gameObject);
            Avatar = null;
            if (live2D != null) live2D.Unload();
            CurrentKind = ModelKind.Vrm;
            CurrentPath = null;
            Live2DStatus = "";
        }

        async Task LoadVrm(string path)
        {
            var vrm = await Vrm10.LoadPathAsync(
                path,
                canLoadVrm0X: true,
                controlRigGenerationOption: ControlRigGenerationOption.None, // we drive the real bones directly
                showMeshes: true);
            if (vrm == null)
            {
                Debug.LogError($"[Mystic] Failed to load {path}");
                return;
            }

            if (Avatar != null) Destroy(Avatar.gameObject);
            if (live2D != null) live2D.Unload();
            Avatar = vrm;
            CurrentKind = ModelKind.Vrm;
            CurrentPath = path;
            Live2DStatus = "";
            Avatar.transform.SetParent(transform, false);
            PlayerPrefs.SetString(LastModelKey, path);
            Debug.Log($"[Mystic] Loaded {Path.GetFileName(path)}");
            Loaded?.Invoke(Avatar);
        }
    }
}
