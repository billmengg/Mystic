using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Mystic
{
    // The settings panel's 2D half: the VTube Studio link and its Spout2 picture.
    public partial class SettingsPanel
    {
        void TwoDModelTab()
        {
            Ui.Section("Tracking to VTube Studio");
            Ui.Hint("Mystic sends your tracking to the model loaded in VTube Studio. Keep VTube Studio's own camera " +
                    "tracking off.");
            if (vts != null) VtsTrackingControls();
            if (spoutAvatar != null) SpoutAvatarControls();
        }

        void VtsTrackingControls()
        {
            vts.vtsPort = Ui.IntField("API port (VTube Studio's default is 8001)", vts.vtsPort, 1, 65535);
            switch (vts.Current)
            {
                case VtsPlugin.State.Sending:
                    Ui.Hint($"Connected{(vts.ModelName.Length > 0 ? $" ({vts.ModelName})" : "")}: sending " +
                            $"{vts.ParametersSent} tracking inputs.");
                    break;
                case VtsPlugin.State.Off:
                    Ui.Hint("Starting...");
                    break;
                default:
                    Ui.Hint(vts.Message);
                    break;
            }
            vts.flipLeftRight = Ui.Toggle("Flip left/right", vts.flipLeftRight);
            vts.flipNod = Ui.Toggle("Flip nod", vts.flipNod);
            vts.flipTilt = Ui.Toggle("Flip tilt", vts.flipTilt);
            vts.eyeGain = Ui.Slider("Eye movement", vts.eyeGain, 0f, 2f);
            Ui.Gap(2);
            if (Ui.Button("Ask VTube Studio again", false)) vts.ForgetPermission();
            Ui.Hint("Use this after clicking Deny, or if you removed Mystic from VTube Studio's plugin list.");
        }

        void SpoutAvatarControls()
        {
            var s = spoutAvatar;
            Ui.Section("Picture from VTube Studio (Spout2)");
            if (s.Sources.Length == 0)
                Ui.Hint("No Spout2 senders found. Switch on Spout2 output in VTube Studio's settings.");
            else
            {
                Ui.Label("Source");
                if (Ui.Chip("Auto", string.IsNullOrEmpty(s.sourceName))) s.sourceName = "";
                foreach (var name in s.Sources)
                {
                    Ui.Gap(2);
                    if (Ui.Chip(name, s.sourceName == name)) s.sourceName = name;
                }
            }
            Ui.Hint(s.Receiving
                ? $"Showing '{s.ActiveSource}' ({s.Size.x}x{s.Size.y})."
                : s.ActiveSource.Length > 0 ? $"Waiting for '{s.ActiveSource}'..." : "Waiting for a Spout2 sender...");
            s.fitToFrame = Ui.Toggle("Fill the frame (locks the camera)", s.fitToFrame);
            if (s.fitToFrame)
            {
                Ui.Hint("Sized from the picture VTube Studio sends: the shorter side fits the window and the longer " +
                        "side is cropped if the shapes differ. Zoom, pan and orbit are off while it shows.");
                if (s.Receiving && window != null && NativeWindow.Supported &&
                    (window.windowWidth != s.Size.x || window.windowHeight != s.Size.y) &&
                    Ui.Button($"Match window to the picture ({s.Size.x}x{s.Size.y})"))
                    window.SetSize(s.Size.x, s.Size.y);
            }
            else
            {
                s.height = Ui.Slider("Size", s.height, 0.5f, 4f);
                s.offsetX = Ui.Slider("Move left/right", s.offsetX, -2f, 2f);
                s.offsetY = Ui.Slider("Move up/down", s.offsetY, -2f, 2f);
            }
            s.flipHorizontal = Ui.Toggle("Mirror the picture", s.flipHorizontal);
            Ui.Gap(2);
            if (Ui.Button("Look for senders again")) s.RescanSources();
        }
    }
}
