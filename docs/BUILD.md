[한국어](BUILD_KOR.md) | **English** · [← README](../README.md)

# Building the APK

## Required installs (on your machine)

| Requirement | Notes |
| --- | --- |
| **Unity Editor `6000.2.12f1`** | This project's pinned version (install via Unity Hub) |
| **Android Build Support module** | Add to the editor above via the Hub. Bundles OpenJDK + Android SDK/NDK, so nothing else is needed |
| **`adb`** (Android platform-tools) | Needed to install the APK on the device and view logs (not needed for the build itself). On Ubuntu/Debian: `sudo apt install adb`. Alternatively add the copy bundled with Android Build Support (`<Editor>/Data/PlaybackEngines/AndroidPlayer/SDK/platform-tools/adb`) to your PATH |

All other project configuration (packages, scenes, XR settings, permissions)
is **included in the repo** and restores automatically when you open the
project in Unity after cloning. After the first package import, check once:
**Project Settings ▸ XR Plug-in Management ▸ Android** — the `OpenXR` loader
plus the `Hand Tracking Subsystem` + `Meta Quest Support` +
`AR Session`/`AR Camera` (Meta) +
`Meta Inside-Out Body Tracking (publisher)` + `Tracking State (publisher)` +
`Meta Quest: Display Utilities` + `XR Performance Settings`
features must be enabled.
(`Tools ▸ Hand Tracking Viz ▸ 3. Full Setup` enables all of them idempotently.)

## How to build

- **Editor menu**: `Build ▸ Android APK` → `Build/<productName>.apk`
- **Batch mode** (no editor UI):
  ```bash
  Unity -quit -batchmode -nographics -projectPath . \
        -buildTarget Android -executeMethod BuildAndroid.Build \
        -output Build/Meta_with_hands.apk
  ```
- **All APKs at once** (recommended):
  ```bash
  UNITY=~/Unity/Hub/Editor/6000.2.12f1/Editor/Unity ./Tools/build_all.sh
  # → Build/Meta_with_hands.apk        (com.dongridong.metahand,       "Meta with hands")
  # → Build/Meta_with_controllers.apk  (com.dongridong.metacontroller, "Meta with controller")
  # → Build/Meta_with_UMI.apk          (com.dongridong.metaumi,        "Meta with UMI")
  ```
  The APKs have different package names, so they install **side by side**
  on the headset, where they appear as **Meta with hands**,
  **Meta with controller** and **Meta with UMI** (the `productName`; the APK file names stay
  underscored). Product identity is injected via build arguments
  (`-productName` / `-applicationIdentifier`) and restored after the build,
  so `ProjectSettings.asset` never gets dirty.

  The one **behavioural** difference is `-handVisualization off`, passed only to
  the controller build: it compiles the on-device hand skeleton/landmark
  rendering out of that APK. Hand tracking itself stays enabled, so the Quest
  runtime still switches to hands whenever a controller is put down or loses
  tracking — without this, a hand skeleton would pop up over passthrough
  mid-session in the controller app.

  **The published data is identical in both APKs.** `hands`, `controllers` and
  `body` are streamed the same way regardless of the variant (see
  [SCHEMA.md](../SCHEMA.md)); `-handVisualization` only affects what is drawn on
  the headset.

### The UMI build (`-umi on`)

`Meta with UMI` is for the hand-held data-collection rig: the operator wears the
Quest in passthrough and holds a gripper with the **right controller** clamped to it,
while a PC records the pose stream together with cameras. It is the controller
build (`-handVisualization off`) plus `-umi on`, which defines `HTV_UMI` and turns
on, **in this APK only**:

| | |
| --- | --- |
| **Three-level controller dots** | The left / right status dots show the **controller** only: green = position and rotation tracked, yellow = rotation tracked but position only inferred (typically: out of the cameras' view), red = not tracked. Taken from `tracking` ([SCHEMA.md](../SCHEMA.md)); falls back to green / red while that is `"unknown"`. A tracked hand does not turn a dot green here |
| **PC → headset messages** | The headset reads JSON lines from each connected client (format: [SCHEMA.md › PC → headset](../SCHEMA.md#pc--headset-umi-build-only)) and echoes what it understood in every frame as `recorder` |
| **Recorder mark** | A small square after the receiver dot: red while the PC says it is recording, grey when it says it is idle, hidden until a recorder has said anything (and again once that client disconnects). While recording, the line below adds `REC #<episode> <text>` |
| **Names and plain words** | Every mark has its name next to it on a dark plate: `HMD`, `LEFT`, `RIGHT`, `PC`, and `REC` / `IDLE` for the recorder mark. The line below says what a mark that is not green means (`RIGHT position inferred`, `LEFT not tracked`, `PC not connected`, …) or `all OK`; it replaces the operator-mode line |
| **Haptics** | Both controllers: one 150 ms pulse when recording starts, two 80 ms pulses when it stops (also when the recorder disconnects mid-recording). One controller: one 60 ms pulse when its level gets worse (green → yellow → red), at most once a second |

Everything else, including every field the other two APKs publish, is the same; the
hands and controller builds do not read from the socket at all.

## Installing on the device

1. Enable **Developer Mode** on the Quest (via the Meta Horizon mobile app),
   have `adb` ready on the PC, and connect over USB (or wireless adb).
2. With no signing key configured, a **debug signature is applied
   automatically** → no extra key is needed for sideloading.
   ```bash
   adb install -r Build/Meta_with_hands.apk
   ```
3. On first launch, allow the **hand tracking** and **body tracking** permission
   dialogs. Body tracking stays `tracked: false` until its dialog is accepted,
   then starts publishing on its own — no restart needed.
