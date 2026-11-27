using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;
#if MYSTIC_LIVE2D
using Live2D.Cubism.Rendering.URP;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
#endif

/// <summary>
/// Live2D models need Live2D's Cubism SDK for Unity, which isn't distributed with Mystic (its licence doesn't allow
/// republishing it) and can't be installed from a package registry. When the SDK is in the project this
///  1. adds the MYSTIC_LIVE2D define, which switches Mystic's Live2D support on (and removes it again if the SDK goes,
///     so the project still compiles), and
///  2. adds the SDK's render feature to the project's URP renderers. In URP the SDK draws models in its own render
///     pass; without the feature nothing appears.
/// </summary>
[InitializeOnLoad]
static class MysticLive2DSetup
{
    const string Define = "MYSTIC_LIVE2D";

    static MysticLive2DSetup()
    {
        bool present = AppDomain.CurrentDomain.GetAssemblies()
            .Any(a => a.GetType("Live2D.Cubism.Core.CubismModel", false) != null);
        foreach (var target in new[] { NamedBuildTarget.Standalone })
        {
            var defines = PlayerSettings.GetScriptingDefineSymbols(target).Split(';').Where(d => d.Length > 0).ToList();
            bool has = defines.Contains(Define);
            if (present == has) continue;
            if (present) defines.Add(Define); else defines.Remove(Define);
            PlayerSettings.SetScriptingDefineSymbols(target, string.Join(";", defines)); // triggers a recompile
        }
#if MYSTIC_LIVE2D
        EditorApplication.delayCall += () => EnsureRenderFeature(false);
#endif
    }

#if MYSTIC_LIVE2D
    [MenuItem("Mystic/Live2D: add render feature to URP renderers")]
    static void AddRenderFeatureMenu() => EnsureRenderFeature(true);

    static void EnsureRenderFeature(bool verbose)
    {
        // Every renderer the project can end up using: each quality level's pipeline asset, plus the default one.
        var assets = new HashSet<UniversalRenderPipelineAsset>();
        for (int i = 0; i < QualitySettings.names.Length; i++)
            if (QualitySettings.GetRenderPipelineAssetAt(i) is UniversalRenderPipelineAsset a) assets.Add(a);
        if (GraphicsSettings.defaultRenderPipeline is UniversalRenderPipelineAsset d) assets.Add(d);

        int changed = 0;
        foreach (var asset in assets)
        {
            var list = new SerializedObject(asset).FindProperty("m_RendererDataList");
            for (int i = 0; i < list.arraySize; i++)
                if (list.GetArrayElementAtIndex(i).objectReferenceValue is ScriptableRendererData data && AddFeature(data))
                    changed++;
        }
        if (changed > 0) Debug.Log($"[Mystic] Added the Live2D render feature to {changed} URP renderer(s).");
        else if (verbose) Debug.Log("[Mystic] The Live2D render feature is already on every URP renderer.");
    }

    static bool AddFeature(ScriptableRendererData data)
    {
        bool changed = false;
        if (!data.rendererFeatures.Any(f => f is CubismRenderPassFeature))
        {
            // Same steps as the Add Renderer Feature button in the renderer's inspector.
            var feature = ScriptableObject.CreateInstance<CubismRenderPassFeature>();
            feature.name = "CubismRenderPassFeature";
            AssetDatabase.AddObjectToAsset(feature, data);
            AssetDatabase.TryGetGUIDAndLocalFileIdentifier(feature, out _, out long localId);

            var so = new SerializedObject(data);
            var features = so.FindProperty("m_RendererFeatures");
            var map = so.FindProperty("m_RendererFeatureMap");
            features.arraySize++;
            features.GetArrayElementAtIndex(features.arraySize - 1).objectReferenceValue = feature;
            map.arraySize++;
            map.GetArrayElementAtIndex(map.arraySize - 1).longValue = localId;
            so.ApplyModifiedProperties();
            changed = true;
        }

        // The SDK's own sample renderer draws to an intermediate texture ("Always"); do the same.
        var so2 = new SerializedObject(data);
        var mode = so2.FindProperty("m_IntermediateTextureMode");
        if (mode != null && mode.intValue != 1)
        {
            mode.intValue = 1;
            so2.ApplyModifiedProperties();
            changed = true;
        }

        if (changed)
        {
            EditorUtility.SetDirty(data);
            AssetDatabase.SaveAssets();
        }
        return changed;
    }
#endif
}
