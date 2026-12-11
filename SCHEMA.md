[한국어](SCHEMA_KOR.md) | **English**

# Data schema (TCP NDJSON)

Wire format of the stream the headset sends.
**One line = one UTF-8 JSON object = one frame** (`\n`-terminated, NDJSON).

## Transport

| Item | Value |
| --- | --- |
| Protocol | **TCP server** — the headset opens the port; the PC connects to `tcp://<headset-ip>:5555` |
| Port | `5555` (configurable in the Inspector) |
| Format | **NDJSON** — one JSON object per line, `\n`-terminated, UTF-8 |
| Rate | **Every render frame** (Quest ≈ 72 Hz). Cap with `maxPublishHz > 0` (default 0 = uncapped) |
| Semantics | **Latest-value broadcast** — a background send thread writes only the most recent frame to every connected client. A slow client never stalls the stream, and broken clients are dropped automatically |
| Delivery guarantee | Frames where nothing is tracked are still published (marked `tracked: false`), never skipped |
| PC → headset | Only in the **Meta with UMI** build: the headset also reads JSON lines from each client — see [PC → headset](#pc--headset-umi-build-only). The other builds never read |

The publisher (`PoseFramePublisher`) is already wired into the scene as the
`PosePublisher` object in `SampleScene`, so no manual setup is needed — a
freshly built APK starts streaming immediately. The required permissions
(`INTERNET`, `WAKE_LOCK`, `com.oculus.permission.HAND_TRACKING`,
`com.oculus.permission.BODY_TRACKING`) are injected into the manifest
automatically at build time. `WAKE_LOCK` is for the Wi-Fi lock below and is
granted at install, without a dialog.

| Inspector switch (on `PosePublisher`) | Effect |
| --- | --- |
| `publishBody` | Off → `body` stays as `tracked: false` (shape unchanged) |
| `publishTrackingState` | Off → every device in `tracking` is `"unknown"` and `system` loses `refresh_hz` / `frame_hz` (shape unchanged) |
| `holdWifiLowLatencyLock` | Off → no Wi-Fi lock is taken; `system.wifi_lock` stays `"off"` |
| `requestRefreshRateHz` | Display refresh rate requested at start / resume (default `72`; `0` = runtime default). See `system` |
| `setPerformanceHints`, `performanceHint` | CPU + GPU performance-level hint (default on, `SustainedHigh`). See `system` |
| `enableVoiceCommands` | Off (the default) → no voice recognition, no microphone request, `mode` stays `normal` |
| `showControlPanel` | Off → no gear panel on the headset |

## Common conventions

| Item | Value |
| --- | --- |
| Coordinate system | `robot_world` — **RIGHT-HANDED**, **+X forward / +Y left / +Z up (sky)**, unit **metres** (FLU: Forward-Left-Up, ROS REP-103 style) |
| Rotation | Quaternion, array order **`[x, y, z, w]`** (⚠ *not* `[w,x,y,z]`) |
| Position | `[x, y, z]` |
| Number format | At most 6 decimal places, decimal separator always `.` (InvariantCulture) |
| Array order | `hands` and `controllers` are both always **exactly 2 entries, in `[left, right]` order** |

> **The coordinate conversion is done on the sending side (the publisher).**
> Internally the headset (Unity) uses a left-handed, Y-up frame, but at
> serialization time it is converted to the right-handed FLU frame as follows:
>
> - Position: `(x, y, z)_unity → (z, −x, y)`
> - Quaternion: `(x, y, z, w)_unity → (−z, x, −y, w)`
>
> **+X forward** is the initial forward direction of the XR tracking space — the
> direction the user was facing when the app started (or was recentred). The
> receiver (robot, etc.) can use the values as-is, with no further conversion.

### Omission rules (your parser must handle these)

- An object with `"tracked": false` (hmd / hand / controller / body) **has none of
  its sub-keys at all** (e.g. an untracked hand ends at
  `{"side":"left","tracked":false}` — no `palm`/`landmarks`).
- A pose with `"valid": false` (palm / landmark / grip / aim / body joint)
  **omits** `position`/`rotation` (they are not zero-filled).

## Full example (actual serialization order)

```json
{
  "timestamp": 12.345,
  "frame": 1024,
  "coordinate_system": "robot_world",
  "hmd": { "tracked": true, "position": [0, 0, 1.6], "rotation": [0, 0, 0, 1] },
  "hands": [
    {
      "side": "left",
      "tracked": true,
      "palm": { "valid": true, "position": [0, 0, 0], "rotation": [0, 0, 0, 1] },
      "landmarks": [
        { "i": 0, "valid": true, "position": [0, 0, 0], "rotation": [0, 0, 0, 1] }
        /* … 21 entries, i = 0..20 … */
      ]
    },
    { "side": "right", "tracked": false }
  ],
  "controllers": [
    {
      "side": "left",
      "tracked": true,
      "controller": { "valid": true, "position": [0, 0, 0], "rotation": [0, 0, 0, 1] },
      "grip_trigger": 0.85,
      "ctrl_trigger": 0.12,
      "thumbstick": [0.0, -0.7],
      "buttons": { "primary": false, "secondary": false, "menu": false, "thumbstick": false }
    },
    { "side": "right", "tracked": false }
  ],
  "body": {
    "tracked": true,
    "fidelity": "high",
    "confidence": 0.97,
    "joints": [
      { "i": 0, "valid": true, "position": [0, 0, 0], "rotation": [0, 0, 0, 1] }
      /* … 18 entries, i = 0..17 … */
    ]
  },
  "mode": { "state": "normal", "seq": 0 },
  "tracking": {
    "hmd":   { "position": "tracked", "rotation": "tracked",
               "linear_velocity": [0.012, 0, -0.003], "angular_velocity": [0, 0.01, 0.35] },
    "left":  { "position": "inferred", "rotation": "tracked",
               "linear_velocity": [0.2, 0.05, 0], "angular_velocity": [0.1, 0, 0] },
    "right": { "position": "none", "rotation": "none" }
  },
  "system": { "refresh_hz": 72, "frame_hz": 72, "wifi_lock": "low_latency",
              "thermal_status": 1, "thermal_headroom": 0.62,
              "battery": 0.83, "battery_status": "discharging",
              "app_cpu_ms": 4.1, "app_gpu_ms": 2.6, "cpu_util": 41, "gpu_util": 37,
              "compositor_dropped_frames": 0,
              "perf": { "cpu": "normal", "gpu": "warning" } }
}
```

- `timestamp` — seconds elapsed since app start (double).
- `frame` — render frame number at capture time (int).

## `hmd`

| Field | Type | Description |
| --- | --- | --- |
| `tracked` | bool | If false, the two fields below are omitted |
| `position` | [x,y,z] | Headset position (m) |
| `rotation` | [x,y,z,w] | Headset rotation |

---

## `hands` — hand tracking

![Hand landmark / palm mapping](docs/images/hands_keymap.jpg)

Always 2 entries, `[left, right]`. Each entry:

| Field | Type | Description |
| --- | --- | --- |
| `side` | `"left"` \| `"right"` | Which hand |
| `tracked` | bool | If false, everything below is omitted |
| `palm` | pose | Pose of the palm centre. `{valid, position, rotation}` |
| `landmarks` | array(21) | 21 landmarks, in the fixed order of the table below |

- **`palm` definition**: the OpenXR `Palm` joint is used when available. If the
  runtime does not provide it, position falls back to
  `midpoint(Wrist, MiddleProximal)` and rotation to the Wrist rotation.
- Each landmark entry is
  `{ "i": <0..20>, "valid": bool, "position": …, "rotation": … }`.
  If a single joint is missing in a given frame, only that entry becomes
  `{"i": n, "valid": false}`.

### Landmark order (MediaPipe 21-point standard)

| i | Name | ← OpenXR joint | i | Name | ← OpenXR joint |
|---|---|---|---|---|---|
| 0 | WRIST | Wrist | 11 | MIDDLE_DIP | MiddleDistal |
| 1 | THUMB_CMC | ThumbMetacarpal | 12 | MIDDLE_TIP | MiddleTip |
| 2 | THUMB_MCP | ThumbProximal | 13 | RING_MCP | RingProximal |
| 3 | THUMB_IP | ThumbDistal | 14 | RING_PIP | RingIntermediate |
| 4 | THUMB_TIP | ThumbTip | 15 | RING_DIP | RingDistal |
| 5 | INDEX_MCP | IndexProximal | 16 | RING_TIP | RingTip |
| 6 | INDEX_PIP | IndexIntermediate | 17 | PINKY_MCP | LittleProximal |
| 7 | INDEX_DIP | IndexDistal | 18 | PINKY_PIP | LittleIntermediate |
| 8 | INDEX_TIP | IndexTip | 19 | PINKY_DIP | LittleDistal |
| 9 | MIDDLE_MCP | MiddleProximal | 20 | PINKY_TIP | LittleTip |
| 10 | MIDDLE_PIP | MiddleIntermediate | | | |

(Of the 26 OpenXR joints, only the 21 that map to MediaPipe are used. The
metacarpal joints of the index through little fingers, and the Palm joint, are
excluded from the landmarks — the palm is provided as its own field.)

---

## `controllers`

![HMD / controller key mapping](docs/images/meta_keymap.jpg)

*The figure labels each physical input with the JSON field it is published as.
Note `grip_trigger` = the index-finger (front) trigger and `ctrl_trigger` = the
grip (side) trigger — see the mapping table below. The same layout applies to
every supported device.*

Always 2 entries, `[left, right]`. This is a **completely independent source
from `hands`**, not a mode switch. Within a single frame hands and controllers
may **both** be present, **only one**, or **neither**; the receiver picks
whichever side reports `tracked`.

Each entry (when tracked=true, in serialization order):

| Field | Type | Description |
| --- | --- | --- |
| `side` | `"left"` \| `"right"` | Which hand's controller |
| `tracked` | bool | If false, everything below is omitted |
| `controller` | pose | **6DoF pose of the controller grip** (counterpart to `palm` in `hands`) |
| `grip_trigger` | float 0..1 | **Index-finger (front) trigger** — used as the gripper control input |
| `ctrl_trigger` | float 0..1 | **Grip (side) trigger**, analog |
| `thumbstick` | [x, y] | Each axis -1..1 |
| `buttons` | object | `{primary, secondary, menu, thumbstick}`, all bool |

- `buttons.primary` = A/X, `buttons.secondary` = B/Y, `buttons.thumbstick` =
  stick click.

### ⚠ Field names follow their purpose — mapping to physical inputs

Field names follow the **teleoperation role**, not OpenXR naming. `grip_trigger`
means "the trigger that operates the gripper" — it is *not* the hardware grip
button:

| JSON field | Physical input | OpenXR path |
| --- | --- | --- |
| `controller` | Grip pose | `/input/grip/pose` |
| `grip_trigger` | **Index-finger (front) trigger** | `/input/trigger/value` |
| `ctrl_trigger` | **Grip (side) trigger** | `/input/squeeze/value` |

### tracked / valid rules

- **If the `controller` pose cannot be obtained, the whole controller becomes
  `tracked: false`** (without a grip pose there is nothing to follow).
- Inputs absent from the interaction profile (stick, etc.) are filled with `0` /
  `false`.
- Even if controller sampling is turned off in the app settings
  (`publishControllers = false`), the `controllers` field does not disappear —
  both entries are reported as `tracked: false`. **The schema shape is always
  the same.**

---

## `body` — upper-body skeleton (Inside-Out Body Tracking)

![Body joint mapping](docs/images/body_keymap.png)

*The number on each joint is its index `i` in `body.joints`. The figure is drawn
from behind, so the wearer's left arm is on the left; joint positions are
schematic, not measured.*

A single object (not an array — there is only one body). Like `controllers`, it is
a **completely independent source**: a frame may carry a tracked body with
untracked hands, or the reverse, or both, or neither.

The joints come from Meta's **Inside-Out Body Tracking (IOBT)** — the headset
cameras observing the user's real torso and arms. The tracking is performed by
the Horizon OS runtime; the app enables it (OpenXR `XR_FB_body_tracking`) and
requests the high-fidelity mode (`XR_META_body_tracking_fidelity`).

| Field | Type | Description |
| --- | --- | --- |
| `tracked` | bool | If false, everything below is omitted |
| `fidelity` | `"high"` \| `"low"` \| `"unspecified"` | Which tracking mode produced these joints — see below |
| `confidence` | float 0..1 | Runtime confidence in the body pose |
| `joints` | array(18) | 18 upper-body joints, in the fixed order of the table below |

- Each joint entry is
  `{ "i": <0..17>, "valid": bool, "position": …, "rotation": … }`.
  If a single joint is missing in a given frame, only that entry becomes
  `{"i": n, "valid": false}` — the same rule hand landmarks follow.

### `fidelity` — how much to trust the arms

| Value | Meaning |
| --- | --- |
| `"high"` | **IOBT.** The runtime accepted the high-fidelity request: the arms are tracked by the headset cameras |
| `"low"` | The runtime declined high fidelity. The upper body is *inferred* from headset and controller poses — much weaker, especially for elbows |
| `"unspecified"` | `XR_META_body_tracking_fidelity` was unavailable, so the runtime's default mode is in effect (on Quest 3 / 3S with current Horizon OS that is IOBT) |

### Joint order (OpenXR `XrBodyJointFB` 0–17)

| i | Name | i | Name |
|---|---|---|---|
| 0 | ROOT | 9 | LEFT_SCAPULA |
| 1 | HIPS | 10 | LEFT_ARM_UPPER |
| 2 | SPINE_LOWER | 11 | LEFT_ARM_LOWER |
| 3 | SPINE_MIDDLE | 12 | LEFT_WRIST_TWIST |
| 4 | SPINE_UPPER | 13 | RIGHT_SHOULDER |
| 5 | CHEST | 14 | RIGHT_SCAPULA |
| 6 | NECK | 15 | RIGHT_ARM_UPPER |
| 7 | HEAD | 16 | RIGHT_ARM_LOWER |
| 8 | LEFT_SHOULDER | 17 | RIGHT_WRIST_TWIST |

**Why 18 and not 70.** `XR_FB_body_tracking`'s default joint set has 70 joints,
but it numbers the torso and arms first (0–17) and the two hands after (18–69).
The hands are already published under `hands` at higher fidelity, from the
dedicated hand-tracking subsystem, so indices 18–69 are dropped: this keeps the
frame small and leaves **zero duplication** between `body` and `hands`.

The skeleton therefore ends at the wrist twist joints (12 / 17), which sit at the
same place as landmark 0 (`WRIST`) of the matching hand — that is where the two
skeletons join.

### Skeleton hierarchy

Parent → child, for a receiver that wants to draw or rig the skeleton:

```
0 ROOT → 1 HIPS → 2 SPINE_LOWER → 3 SPINE_MIDDLE → 4 SPINE_UPPER → 5 CHEST
5 CHEST → 6 NECK → 7 HEAD
5 CHEST → 9 LEFT_SCAPULA  → 8 LEFT_SHOULDER  → 10 LEFT_ARM_UPPER  → 11 LEFT_ARM_LOWER  → 12 LEFT_WRIST_TWIST
5 CHEST → 14 RIGHT_SCAPULA → 13 RIGHT_SHOULDER → 15 RIGHT_ARM_UPPER → 16 RIGHT_ARM_LOWER → 17 RIGHT_WRIST_TWIST
```

### tracked / valid rules

- Body tracking needs the **`com.oculus.permission.BODY_TRACKING`** runtime
  permission. Until the user accepts the consent dialog the body is published as
  `tracked: false`; it starts reporting on its own once granted (the app retries
  once a second, no restart needed).
- On a headset or runtime without body tracking, the body is simply always
  `tracked: false` — hands, HMD and controllers are unaffected.
- Even if body sampling is turned off in the app settings (`publishBody = false`),
  the `body` field does not disappear — it is reported as `tracked: false`.
  **The schema shape is always the same.**

---

## `mode` — operator mode (voice command)

The mode the operator selected by voice on the headset. Present in **every
frame**, so a receiver that connects late still knows the current mode.

| Field | Type | Description |
| --- | --- | --- |
| `state` | `"normal"` \| `"box"` | Current mode. `"normal"` = default (평시), `"box"` = box handling. Starts at `"normal"` on every launch |
| `seq` | int | Number of voice commands accepted since launch. Goes up by 1 on every command, **including one that names the mode already in effect** |

- Command: say **"hey why"** (헤이 와이), then within 5 s **"normal"** or **"box"**.
  "hey why box" in one breath also works. A command word without the wake
  phrase is ignored.
- React to a **command** by watching `seq` change; react to the **state** by
  reading `state`. A receiver that only cares about the state can ignore `seq`.
- The headset shows the same value under the status dots: `state: Normal` /
  `state: BOX handling`.
- Voice recognition runs offline on the headset (Vosk). If it is off or
  unavailable, `mode` is still sent and stays `{"state": "normal", "seq": 0}`.

---

## `tracking` — how well each device is tracked

The runtime's own report, every frame, on the headset and on each controller's
**grip pose** (the pose published as `controllers[i].controller`). Always present,
always with all three keys — whatever `hmd.tracked` / `controllers[i].tracked`
say. It is a separate, finer signal; those flags keep their meaning.

| Key | Device |
| --- | --- |
| `hmd` | Headset (the centre-eye / view pose, as `hmd`) |
| `left`, `right` | Controller grip pose of that hand. Hands (hand tracking) are not covered here — their per-joint `valid` is in `hands` |

Each entry:

| Field | Type | Description |
| --- | --- | --- |
| `position` | string | `"tracked"` \| `"inferred"` \| `"none"` \| `"unknown"` — see below |
| `rotation` | string | Same, for the orientation |
| `linear_velocity` | [x,y,z] | m/s in `robot_world`. **Only when the runtime marks it valid** this frame |
| `angular_velocity` | [x,y,z] | rad/s in `robot_world`, rotation axis × rate (right-hand rule). **Only when valid** |

| Value | Meaning (OpenXR `XrSpaceLocationFlags`) |
| --- | --- |
| `"tracked"` | `*_VALID` and `*_TRACKED` — actively tracked this frame |
| `"inferred"` | `*_VALID` but not `*_TRACKED` — the runtime still gives a value but is estimating it. For a Quest controller this is typically "out of the headset cameras' view": rotation from the IMU stays tracked, position becomes inferred |
| `"none"` | Not valid — the runtime has no value. A controller that is off or not connected is `"none"` |
| `"unknown"` | The app could not ask the runtime: the feature is off, the session is not running yet, the controller's grip action was not found, or the call failed |

- **Source.** The app calls `xrLocateSpace` (with `XrSpaceVelocity` chained) itself,
  every frame: on a `VIEW` reference space for the headset, and on action spaces
  made from the **same grip-pose actions** Unity reads the controller poses from.
  Located in the app space at the frame's predicted display time — the instant the
  published poses are for. This is done by the project's own OpenXR feature
  **Tracking State (publisher)** (`TrackingStateFeature`), which must be enabled
  (Full Setup does it).
- **Why not Unity's flags.** Unity exposes `isTracked` plus one Position and one
  Rotation bit per device; how its native OpenXR provider derives them from the four
  OpenXR flags is not documented. So `tracked: true` with `position: "inferred"` is
  possible and expected — record both and decide downstream.
- **Velocity frame.** Same `robot_world` frame and basis change as positions; the
  angular velocity is an axial vector and changes basis like a quaternion's vector
  part. Velocities are the runtime's, not finite differences of the poses.

---

## `system` — headset-wide state

Always present; **each member except `wifi_lock` is omitted while unknown** — a
receiver must not assume any other member is there.

| Field | Type | Description |
| --- | --- | --- |
| `refresh_hz` | float | Display refresh rate, as Unity's XR display subsystem reports it |
| `frame_hz` | float | `1 / XrFrameState.predictedDisplayPeriod` of this frame — the rate the runtime is pacing the app's frames at. OpenXR allows it to differ from the panel's refresh. Needs the Tracking State feature |
| `wifi_lock` | string | Android Wi-Fi lock the app holds: `"low_latency"` (`WIFI_MODE_FULL_LOW_LATENCY`, Android 10+), `"high_perf"` (older Android), `"off"` (not held: paused, disabled, or not Android) or `"failed"` (could not be taken). Always present |
| `thermal_status` | int | Android `PowerManager.getCurrentThermalStatus()`: `0` none, `1` light, `2` moderate, `3` severe, `4` critical, `5` emergency, `6` shutdown — the number `dumpsys thermalservice` shows. Polled every 2 s |
| `thermal_headroom` | float | Android `PowerManager.getThermalHeadroom(0)`: share of the thermal envelope in use, `1.0` = the *severe* throttling threshold. Omitted where the device does not support it. Polled every 2 s |
| `battery` | float 0..1 | Headset battery level (Unity `SystemInfo.batteryLevel`). Polled every 2 s |
| `battery_status` | string | `"charging"` \| `"discharging"` \| `"not_charging"` \| `"full"` |
| `app_cpu_ms`, `app_gpu_ms` | float | The app's CPU / GPU frame time (ms) as Meta's runtime measures it (`XR_META_performance_metrics`, read through Unity's XR stats `perfmetrics.appcputime` / `appgputime`). Omitted when the runtime does not provide them |
| `cpu_util`, `gpu_util` | float | Device CPU (average over cores) / GPU utilisation in % (`perfmetrics.cpuutilavg` / `gpuutil`). Omitted when not provided |
| `compositor_dropped_frames` | float | The compositor's dropped-frame counter (`appstats.compositordroppedframes`, from `/perfmetrics_meta/compositor/dropped_frame_count`). Whether it is a running total or a per-interval count is not documented where we could read it — compare consecutive values before relying on it |
| `perf` | object | `{"cpu", "gpu"}`, each `"normal"` \| `"warning"` \| `"impaired"`: the runtime's own performance notifications (`XR_EXT_performance_settings`), worst of its compositing / rendering / thermal sub-domains; `"normal"` until the first notification. Present only when the runtime enabled the extension |

- **Wi-Fi lock.** Without it Quest 3 delivered the lines in bursts: 40–80 ms gaps
  from Wi-Fi power save, and every 20 s a run of 130–150 ms gaps from the OS's
  periodic scan. The app takes the lock when it starts or resumes and releases it
  on pause / quit. Android applies it only while the headset is connected to an
  access point, the display is on and the app is in the foreground; it lowers
  latency at some cost in battery and throughput and *may* reduce scan frequency —
  whether the 20 s gaps disappear is to be measured. `"low_latency"` means the
  lock is held, not that Android is applying it at that moment. Over USB
  (`adb forward`) it is irrelevant.
- **Frame rate.** At start (and after a resume) the app asks for a **72 Hz**
  display refresh rate (`Meta Quest: Display Utilities`, `XR_FB_display_refresh_rate`;
  only if the runtime lists 72 as supported) and sends a **SustainedHigh** CPU and
  GPU performance-level hint (`XR Performance Settings`, `XR_EXT_performance_settings`).
  Both are requests. What the app **cannot** do: stop Horizon OS from throttling
  clocks or lowering the rate when the headset is hot, set clocks itself, read
  sensor temperatures, or make the runtime pace it faster when it misses frames.
  So `thermal_status`, `thermal_headroom`, `perf` and the frame statistics
  (`app_cpu_ms`, `app_gpu_ms`, `cpu_util`, `gpu_util`, `compositor_dropped_frames`)
  are there to show *why* a recording's rate dropped, not to prevent it.
- The app's actual frame rate is in the stream already: each line is one app frame,
  so `1 / Δtimestamp` between consecutive lines is the rate the app really ran at.
  Below `frame_hz` ⇒ the app is missing frames; `frame_hz` itself dropping ⇒ the
  runtime changed the pacing.

---

## `recorder` — recorder state as the headset understood it (UMI build only)

Present in every frame of the **Meta with UMI** build only (absent from the other
two, whose frames are unchanged). It echoes the last [PC → headset](#pc--headset-umi-build-only)
message the headset accepted, so the recorder can confirm it arrived.

```json
"recorder": { "state": "recording", "episode": 12, "received": 7 }
```

| Field | Type | Description |
| --- | --- | --- |
| `state` | `"unknown"` \| `"idle"` \| `"recording"` | `"unknown"` until a recorder message arrives, and again once the client that sent the last one disconnects |
| `episode` | int | Episode number from that message; omitted when it gave none (or `state` is `"unknown"`) |
| `received` | int | Valid recording messages accepted since launch (never reset) |

---

## PC → headset (UMI build only)

In the **Meta with UMI** build the headset reads **newline-terminated UTF-8 JSON
lines** from every connected client, on the same TCP connection it streams on
(a reader thread per client; the send path is unchanged). Two message types: `recording`
(below) and [`camera_view`](#camera_view--what-the-pcs-head-camera-records).

```json
{"type": "recording", "recording": true, "episode": 12, "text": "pick cup"}
```

| Field | Type | Required | Description |
| --- | --- | --- | --- |
| `type` | string | yes | `"recording"`. Lines of any other type are ignored, so new types can be added later |
| `recording` | bool | yes | `true` = recording, `false` = idle. A `"recording"` line without it is ignored (it is never read as `false`) |
| `episode` | int ≥ 0 | no | Episode number, shown on the headset and echoed in `recorder.episode` |
| `text` | string | no | Short note shown on the headset while recording; first 24 characters, control characters removed. The HUD font covers Latin text only |

- **It is a state, not an event.** Send it on every change; resending the same state
  is harmless (no extra haptics). The state stays until the next message or until
  the sending client disconnects (then `recorder.state` becomes `"unknown"`).
- **Haptics** fire on a change of `recording`: one 150 ms pulse on both
  controllers when it becomes `true`, two 80 ms pulses when it becomes `false`
  (also when the sender disconnects while `true`).
- Lines longer than 1024 bytes, malformed JSON and unknown types are dropped (logged
  once on the headset). `\r\n` line ends are accepted.
- Any client may send; the last valid message wins. A receive-only client needs no
  change — it simply never writes.

Example (Python, on the socket you already read frames from):

```python
sock.sendall(b'{"type":"recording","recording":true,"episode":12}\n')
```

### `camera_view` — what the PC's head camera records

The operator sees passthrough, much wider than the head camera the PC records with. This message
tells the headset where that camera's field of view is, and the headset draws it as 3D lines in
passthrough (`CameraViewGuide`): the four edges of the view, thin frames at fixed distances, and a
thicker frame at the distance of the gripper's finger tip.

```json
{"type": "camera_view", "show": true, "origin": [0.109, 0.037, 0.025], "axis": [0.91, -0.052, -0.411],
 "corners": [1.211, 0.679, -0.05, 1.147, -0.692, -0.018, 0.827, -0.693, -0.725, 0.891, 0.678, -0.757],
 "tip": [-0.055, -0.016, -0.154], "depths": [0.4, 0.8]}
```

| Field | Type | Required | Description |
| --- | --- | --- | --- |
| `type` | string | yes | `"camera_view"` |
| `show` | bool | no | `false` hides the lines (default `true`) |
| `origin` | [x, y, z] | yes | The camera's optical centre in the headset's pose frame (the frame of `hmd`), metres, axes as in `robot_world`: x forward, y left, z up |
| `axis` | [x, y, z] | yes | The camera's optical axis in that frame (unit vector) |
| `corners` | 12 numbers | yes | The image's top-left, top-right, bottom-right, bottom-left corners at 1 m along `axis`, in that frame (so `origin + d * (corner - origin)` is the corner at distance `d`) |
| `tip` | [x, y, z] | yes | The gripper's finger tip in the right controller's pose frame (the frame of `controllers[right].controller`), same axes |
| `depths` | numbers | no | Distances (m) of the thin reference frames, at most 4 |

- A state like `recording`: kept until the next `camera_view` or until the sending client
  disconnects (then nothing is drawn). Send it once per connection and when the calibration changes.
- The lines are only as right as the transforms the PC has (camera in headset, gripper in controller).
- Other fields are ignored.

---

## Parsing branches at a glance

| Condition | Output | Note |
| --- | --- | --- |
| HMD not tracked | `"hmd": {"tracked": false}` | No `position`/`rotation` keys |
| Hand not tracked | `{"side": …, "tracked": false}` | No `palm`/`landmarks` keys |
| palm/landmark `valid:false` | `{"valid": false}` / `{"i": n, "valid": false}` | No `position`/`rotation` keys |
| Controller not tracked | `{"side": …, "tracked": false}` | No `controller` or any key below it |
| Body not tracked | `"body": {"tracked": false}` | No `fidelity`/`confidence`/`joints` keys |
| Body joint `valid:false` | `{"i": n, "valid": false}` | No `position`/`rotation` keys |
| `tracking` velocity not valid | e.g. `{"position": "none", "rotation": "none"}` | No `linear_velocity` / `angular_velocity` keys |
| `system` member unknown | e.g. `"system": {"wifi_lock": "off"}` | That member's key is absent |
| Not the UMI build | no `"recorder"` key | Only Meta with UMI sends it |
| `recorder` with no episode | `{"state": "idle", "received": 3}` | No `episode` key |
