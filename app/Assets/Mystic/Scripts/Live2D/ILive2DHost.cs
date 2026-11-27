using System;
using System.Collections.Generic;
using UnityEngine;

namespace Mystic
{
    /// <summary>
    /// What Mystic needs from a Live2D runtime. Everything that touches the Live2D Cubism SDK lives behind this
    /// interface (CubismHost.cs), so the rest of Mystic compiles and runs without the SDK.
    /// </summary>
    public interface ILive2DHost : IDisposable
    {
        bool Ready { get; }
        Transform Root { get; }
        IReadOnlyList<string> ParameterIds { get; }
        bool TryGetRange(string id, out float min, out float max, out float defaultValue);
        /// <summary>Sets a parameter (clamped to its range). Call from the beforePhysics callback.</summary>
        void Set(string id, float value);
        /// <summary>World-space bounds of everything the model draws; empty if nothing is drawn yet.</summary>
        Bounds ComputeBounds();
    }

    public static class Live2DHostFactory
    {
        /// <summary>True when the Live2D Cubism SDK for Unity is in the project (Mystic > Live2D setup adds the define).</summary>
        // static readonly, not const: a const makes every "if (!SdkPresent)" branch an unreachable-code warning.
        public static readonly bool SdkPresent =
#if MYSTIC_LIVE2D
            true;
#else
            false;
#endif

        // Live2D support is shelved (LIVE2D.md): without the SDK, Mystic doesn't list, add or mention Live2D models.
        public const string MissingSdkMessage = "This version of Mystic supports VRM models only.";

        /// <summary>
        /// Loads a .model3.json. <paramref name="beforePhysics"/> is called once a frame, inside the SDK's own update
        /// pass, after inputs and before physics and drawing: that is where parameters must be written.
        /// </summary>
        public static ILive2DHost Create(string model3Path, Transform parent, Action beforePhysics, out string error)
        {
            error = null;
#if MYSTIC_LIVE2D
            try
            {
                return CubismHost.Create(model3Path, parent, beforePhysics);
            }
            catch (Exception e)
            {
                error = $"Could not load the Live2D model: {e.Message}";
                Debug.LogError($"[Mystic] {error}\n{e}");
                return null;
            }
#else
            error = MissingSdkMessage;
            return null;
#endif
        }
    }
}
