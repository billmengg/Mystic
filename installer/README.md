# Building the Mystic installer

1. **Package the tracker** (only needed when `tracker/` changes):
   ```powershell
   cd tracker
   .\.venv\Scripts\python.exe -m PyInstaller tracker.py --name tracker --onedir --noconfirm --collect-all mediapipe `
       --distpath ..\build\dist --workpath ..\build\pyi-work --specpath ..\build
   New-Item -ItemType Directory -Force ..\build\dist\tracker\models | Out-Null
   Copy-Item ..\models\*.task ..\build\dist\tracker\models\
   ..\build\dist\tracker\tracker.exe --selftest   # should print "selftest ok"
   ```
2. **Set the version** of each edition you are releasing in `editions.json`.
3. **Build the app** in Unity: menu **Mystic > Build > Combined / 3D only**. Output:
   `build\Mystic-<edition>\Mystic.exe` with the tracker in `Tracker\`. Personal models in `StreamingAssets\Models`
   are removed from the build; users add their own with "Add model from file", which stores them in
   `Documents\Mystic\Models`.
4. **Package it** (`3d` or `all`; `2d` once it can be built):
   ```powershell
   .\installer\release.ps1 -Edition 3d
   ```
   Output: the zip in `build\release` and the web installer in `build\installer`. Add `-Offline` for a full
   installer that needs no download.
5. **Publish** on GitHub with the tag the script prints, and upload the zip.

## Editions

| Edition | What it has | Tag | Web installer |
|---|---|---|---|
| `all` (Mystic) | 3D only for now; 3D or 2D once Cubism can ship | `all-v<version>` | `MysticWebSetup-<version>.exe` |
| `3d` (Mystic 3D) | VRM avatars | `3d-v<version>` | `Mystic3DWebSetup-<version>.exe` |
| `2d` (Mystic 2D) | Live2D Cubism models; blocked for now | `2d-v<version>` | `Mystic2DWebSetup-<version>.exe` |
| `png` (Mystic PNG) | PNGtuber: pictures that react to your mic | `png-v<version>` | `MysticPNGWebSetup-<version>.exe` |

- Editions are versioned separately. A change in shared code (tracking, tracker, UI) affects all of them.
- Each installs to its own folder and keeps its own settings; they share `Documents\Mystic\Models`. Don't run two at
  once, as they use the same ports.
- Only the combined release is marked **latest** on GitHub.
- The combined edition keeps the 0.5.0 `AppId`, so it upgrades an existing 0.5.0 install.
- The 0.5.0 release keeps its `v0.5.0` tag: its web installer downloads from that address.
- Nothing containing the Cubism SDK can be built yet (see `LIVE2D.md`). Move `app/Assets/Live2D` out of the
  project to build a release.
  Also remove `MYSTIC_LIVE2D` from Player Settings > Scripting Define Symbols, and undo the changes Cubism made to
  `app/Assets/Settings/*_Renderer.asset`: left in, the first stops compiling and the second draws nothing.
- Mystic PNG is its own app: no webcam tracker, no network ports, and it is not part of the combined build. To try it
  in the editor, tick **Mystic > Play as Mystic PNG**, then press Play.
