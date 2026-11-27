# Live2D models in Mystic

> **Shelved.** Released Mystic builds support VRM models only. The Live2D code below stays in the repository but is
> compiled out without the SDK: Live2D models aren't listed, the file picker only offers `.vrm`, and
> **Mystic > Build Windows App** refuses to build while `Assets/Live2D` is in the project. The rest of this page
> describes how it worked, for when it comes back.

Mystic can show Live2D (Cubism 3 and later, `.moc3`) models next to 3D VRM avatars. Live2D's runtime is closed and its
licence doesn't allow republishing it, so **the Live2D Cubism SDK for Unity is not part of this repository**. You add it
to your own copy once:

1. Download **Cubism SDK for Unity** from Live2D (live2d.com, the SDK download page) and read its licence. It has terms
   for apps that include the SDK; check what applies to you before you distribute a build.
2. In Unity: **Assets > Import Package > Custom Package**, pick the downloaded `.unitypackage`, import it.
   (The Samples folder isn't needed.)
3. Wait for Unity to recompile. Mystic notices the SDK and switches Live2D support on by itself (it adds the
   `MYSTIC_LIVE2D` scripting define; `Assets/Editor/MysticLive2DSetup.cs`). The SDK lands in `app/Assets/Live2D`,
   which git ignores.
4. Add a model: **Model > Add model from file...** and pick the model's `.model3.json`. The whole folder is copied to
   the Models folder. Models show up in the list with "(Live2D)" after the name.

Without the SDK Mystic still runs: Live2D models are skipped and the Model tab says why.

## How a Live2D model is driven

Mystic reuses its existing tracking (calibration, smoothing, blink and mouth thresholds, microphone lip sync, lost-face
handling), turns it into VTube Studio style inputs (`FaceAngleX`, `EyeOpenLeft`, `MouthOpen`, ...), and maps those to
the model's parameters:

- If the model folder has a VTube Studio file (`*.vtube.json`), its parameter setup is used as the rigger tuned it
  (input and output ranges, smoothing), and its expression hotkeys become toggles. Untick **Use the model's VTube
  Studio setup** to fall back to standard Cubism parameters.
- Otherwise standard Cubism parameters are used (`ParamAngleX`, `ParamEyeLOpen`, `ParamMouthOpenY`, ...), and every
  `.exp3.json` in the folder becomes an expression toggle.
- Hair, clothes and accessories move through the model's own physics (`.physics3.json`), run by the SDK.
- Keys 1-5 toggle the first five expressions, 0 clears them.

Not supported yet: the hand and prop animations (`.motion3.json`) that VTube Studio hotkeys can trigger.

## Models are not redistributable

Live2D models come with their own terms; most forbid passing the files on. Keep them out of this repository and out of
the installer (the build already removes `StreamingAssets/Models`).
