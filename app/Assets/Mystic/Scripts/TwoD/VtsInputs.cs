using System;
using System.Collections.Generic;
using UnityEngine;

namespace Mystic
{
    /// <summary>
    /// Turns AvatarDriver's processed tracking (filters, calibration, motion gate, lost-face handling, blink and mouth
    /// thresholds) into VTube Studio style tracking inputs: FaceAngleX, EyeOpenLeft, MouthOpen and so on. Names, sides
    /// and signs follow VTube Studio (left/right as the viewer sees a mirror image), so a model set up there works
    /// unchanged. Used by VtsPlugin (sends them to VTube Studio) and Live2DDriver (shelved; drives a Cubism model).
    /// </summary>
    public sealed class VtsInputs
    {
        public readonly Dictionary<string, float> Values = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);

        AvatarDriver _d;
        bool _flip;
        float _time;

        static readonly string[] VoiceNames = { "VoiceA", "VoiceI", "VoiceU", "VoiceE", "VoiceO" };

        static float Remap(float v, float lo, float hi) => Mathf.Clamp01((v - lo) / (hi - lo));
        static float Wrap(float deg) => deg > 180f ? deg - 360f : deg;
        static string LowerFirst(string s) => s.Length > 0 && char.IsUpper(s[0]) ? char.ToLowerInvariant(s[0]) + s.Substring(1) : s;

        static string SwapSide(string n)
        {
            if (n.EndsWith("Left", StringComparison.Ordinal)) return n.Substring(0, n.Length - 4) + "Right";
            if (n.EndsWith("Right", StringComparison.Ordinal)) return n.Substring(0, n.Length - 5) + "Left";
            return n;
        }

        // A tracked blendshape, from the side the flip setting asks for.
        float Bs(string name) => _d.Blend(_flip ? SwapSide(name) : name);

        /// <summary>
        /// Recomputes <see cref="Values"/>. flipLeftRight off = the model follows you like a mirror image (as in VTube
        /// Studio). "Mirror movement" on the Tracking tab is folded in so it doesn't double-flip.
        /// </summary>
        public void Compute(AvatarDriver d, TrackerReceiver receiver, LipSync lipSync, float dt,
                            bool flipLeftRight, bool flipNod, bool flipTilt, float eyeGain)
        {
            _d = d;
            _time += dt;
            var inp = Values;
            inp.Clear();
            bool lost = d.TrackingLost;
            bool has = d.HasBlendshapes;
            bool mic = lipSync != null && lipSync.Active;
            _flip = flipLeftRight ^ (receiver != null && receiver.mirror);

            // Head: yaw/pitch/roll from the calibrated, filtered, motion-gated rotation (Unity axes: +yaw turns toward
            // the avatar's right, +pitch is nose down, +roll tilts to its right).
            var rel = Quaternion.SlerpUnclamped(Quaternion.identity, d.HeadShown, d.rotationGain);
            var e = rel.eulerAngles;
            float sway = d.sway;
            float angX = Wrap(e.y) + Mathf.Sin(_time * 0.37f) * 2f * sway;
            float angY = -Wrap(e.x) + Mathf.Sin(_time * 0.23f) * 1.2f * sway;
            float angZ = Wrap(e.z) + Mathf.Sin(_time * 0.29f) * 1.5f * sway;
            if (_flip) { angX = -angX; angZ = -angZ; }
            if (flipNod) angY = -angY;
            if (flipTilt) angZ = -angZ;
            inp["FaceAngleX"] = angX;
            inp["FaceAngleY"] = angY;
            inp["FaceAngleZ"] = angZ;
            var off = d.HeadOffset * (100f * d.leanAmount); // centimetres
            inp["FacePositionX"] = _flip ? -off.x : off.x;
            inp["FacePositionY"] = off.y;
            inp["FacePositionZ"] = off.z;

            // Eyes. While the face is lost they blink on their own.
            float blinkL = lost ? d.AutoBlinkValue : has ? Remap(Bs("eyeBlinkLeft"), d.blinkOpenBelow, d.blinkClosedAt) : 0f;
            float blinkR = lost ? d.AutoBlinkValue : has ? Remap(Bs("eyeBlinkRight"), d.blinkOpenBelow, d.blinkClosedAt) : 0f;
            inp["EyeOpenLeft"] = 1f - blinkL;
            inp["EyeOpenRight"] = 1f - blinkR;
            float lx = (Bs("eyeLookInLeft") - Bs("eyeLookOutLeft")) * eyeGain;
            float rx = (Bs("eyeLookOutRight") - Bs("eyeLookInRight")) * eyeGain;
            float ly = (Bs("eyeLookUpLeft") - Bs("eyeLookDownLeft")) * eyeGain;
            float ry = (Bs("eyeLookUpRight") - Bs("eyeLookDownRight")) * eyeGain;
            inp["EyeLeftX"] = lx;
            inp["EyeRightX"] = rx;
            inp["EyeLeftY"] = ly;
            inp["EyeRightY"] = ry;
            inp["EyeX"] = (lx + rx) * 0.5f;
            inp["EyeY"] = (ly + ry) * 0.5f;
            inp["LEyeSquint"] = Bs("eyeSquintLeft");
            inp["REyeSquint"] = Bs("eyeSquintRight");

            // Mouth. The camera mouth is dropped when the mic should drive it alone (same rule as the 3D avatars).
            float camMouth = mic && (lipSync.mode == LipSync.Mode.MicOnly || lost) ? 0f : 1f;
            float camOpen = Remap(d.Blend("jawOpen"), d.mouthOpenFrom, d.mouthFullAt) * camMouth;
            float fill = !mic ? 0f : lipSync.mode == LipSync.Mode.MicOnly ? 1f : Mathf.Clamp01(1f - camOpen);
            inp["MouthOpen"] = Mathf.Clamp01(camOpen + (mic ? lipSync.Open * fill : 0f));
            inp["JawOpen"] = d.Blend("jawOpen") * camMouth;
            float smile = (Bs("mouthSmileLeft") + Bs("mouthSmileRight")) * 0.5f;
            float frown = (Bs("mouthFrownLeft") + Bs("mouthFrownRight")) * 0.5f;
            float stretch = (Bs("mouthStretchLeft") + Bs("mouthStretchRight")) * 0.5f;
            inp["MouthSmile"] = smile;
            inp["MouthForm"] = Mathf.Clamp(smile - frown, -1f, 1f);
            inp["mouthSmileL"] = Bs("mouthSmileLeft");
            inp["mouthSmileR"] = Bs("mouthSmileRight");
            inp["MouthX"] = Bs("mouthRight") - Bs("mouthLeft");
            inp["MouthFunnel"] = d.Blend("mouthFunnel") * camMouth;
            inp["MouthPucker"] = Mathf.Clamp(d.Blend("mouthPucker") - stretch, -1f, 1f); // + pucker, - wide
            inp["MouthShrug"] = (d.Blend("mouthShrugUpper") + d.Blend("mouthShrugLower")) * 0.5f;
            inp["MouthPressLipOpen"] = (Bs("mouthPressLeft") + Bs("mouthPressRight")) - 1f; // -1 open .. +1 pressed
            inp["CheekPuff"] = d.Blend("cheekPuff");
            inp["TongueOut"] = d.Blend("tongueOut");
            inp["nosesNEER"] = (Bs("noseSneerLeft") + Bs("noseSneerRight")) * 0.5f;

            // Brows: 0.5 is neutral, up to 1, down to 0.
            float up = Mathf.Max((Bs("browOuterUpLeft") + Bs("browOuterUpRight")) * 0.5f, d.Blend("browInnerUp"));
            float down = (Bs("browDownLeft") + Bs("browDownRight")) * 0.5f;
            inp["Brows"] = Mathf.Clamp01(0.5f + 0.5f * (up - down));
            inp["BrowInnerUp"] = d.Blend("browInnerUp");

            // Voice (microphone), for rigs with vowel parameters.
            for (int i = 0; i < VoiceNames.Length; i++)
                inp[VoiceNames[i]] = mic ? lipSync.Visemes[i] * fill : 0f;
            inp["VoiceSilence"] = mic ? 1f - Mathf.Clamp01(lipSync.Open * 3f) : 1f;
        }

        /// <summary>An input by name; any other name is looked up as a raw ARKit blendshape (VBridger style rigs).</summary>
        public float Get(string name)
        {
            if (Values.TryGetValue(name, out var v)) return v;
            return _d != null && _d.HasBlendshapes ? Bs(LowerFirst(name)) : 0f;
        }
    }
}
