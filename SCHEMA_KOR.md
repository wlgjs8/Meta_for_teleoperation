**한국어** | [English](SCHEMA.md)

# 데이터 스키마 (TCP NDJSON)

헤드셋이 송신하는 스트림의 와이어 포맷 명세.
**한 줄 = UTF-8 JSON 객체 1개 = 한 프레임** (`\n` 종단, NDJSON).

## 전송 방식

| 항목 | 값 |
| --- | --- |
| 프로토콜 | **TCP 서버** — 헤드셋이 포트를 열고, PC가 `tcp://<헤드셋IP>:5555`로 접속 |
| 포트 | `5555` (Inspector에서 변경 가능) |
| 포맷 | **NDJSON** — 한 줄에 JSON 1개, `\n` 종단, UTF-8 |
| 주기 | **매 렌더 프레임** (Quest ≈ 72 Hz). `maxPublishHz > 0`로 상한 설정 가능 (기본 0 = 무제한) |
| 시맨틱 | **최신값 브로드캐스트** — 백그라운드 송신 스레드가 접속한 모든 클라이언트에 가장 최근 프레임만 전송. 느린 클라이언트가 있어도 스트림이 밀리지 않고, 끊긴 클라이언트는 자동 제거 |
| 발행 보장 | 모두 미추적인 프레임도 건너뛰지 않고 발행 (`tracked: false`로 표시) |
| PC → 헤드셋 | **Meta with UMI** 빌드에서만: 헤드셋이 각 클라이언트로부터 JSON 줄도 읽는다 — [PC → 헤드셋](#pc--헤드셋-umi-빌드-전용) 참고. 다른 빌드는 읽지 않는다 |

퍼블리셔(`PoseFramePublisher`)는 `SampleScene`의 `PosePublisher` 오브젝트로 씬에
이미 배선돼 있어 수동 작업이 필요 없고, 갓 빌드한 APK가 바로 송신을 시작한다.
필요한 권한(`INTERNET`, `WAKE_LOCK`, `com.oculus.permission.HAND_TRACKING`,
`com.oculus.permission.BODY_TRACKING`)은 빌드 시 매니페스트에 자동 주입된다.
`WAKE_LOCK`은 아래 Wi-Fi 락용이며 설치 시 대화상자 없이 허용된다.

| Inspector 스위치 (`PosePublisher`) | 효과 |
| --- | --- |
| `publishBody` | 끄면 `body`가 `tracked: false`로 남음 (형태 불변) |
| `publishTrackingState` | 끄면 `tracking`의 모든 장치가 `"unknown"`, `system`에서 `refresh_hz` / `frame_hz`가 빠짐 (형태 불변) |
| `holdWifiLowLatencyLock` | 끄면 Wi-Fi 락을 잡지 않음, `system.wifi_lock`은 `"off"` |
| `requestRefreshRateHz` | 시작·복귀 시 요청할 디스플레이 주사율 (기본 `72`, `0` = 런타임 기본값). `system` 참고 |
| `setPerformanceHints`, `performanceHint` | CPU + GPU 성능 레벨 힌트 (기본 켬, `SustainedHigh`). `system` 참고 |
| `enableVoiceCommands` | 꺼짐(기본값)이면 음성 인식도 마이크 권한 요청도 없음, `mode`는 `normal` 유지 |
| `showControlPanel` | 끄면 헤드셋 톱니바퀴 패널 없음 |

## 공통 규약

| 항목 | 값 |
| --- | --- |
| 좌표계 | `robot_world` — **오른손(RIGHT-HANDED)**, **+X 전방 / +Y 왼쪽 / +Z 위(하늘)**, 단위 **미터** (FLU: Forward-Left-Up, ROS REP-103 스타일) |
| 회전 | 쿼터니언, 배열 순서 **`[x, y, z, w]`** (⚠ `[w,x,y,z]` 아님) |
| 위치 | `[x, y, z]` |
| 숫자 포맷 | 소수점 이하 최대 6자리, 소수점은 항상 `.` (InvariantCulture) |
| 배열 순서 | `hands`, `controllers` 모두 항상 **2개 고정, `[left, right]` 순서** |

> **좌표계 변환은 송신측(퍼블리셔)이 수행한다.** 헤드셋 내부(Unity)는 왼손·Y-up
> 좌표계지만, 직렬화 시점에 아래 변환으로 오른손 FLU 프레임으로 바꿔 내보낸다:
>
> - 위치: `(x, y, z)_unity → (z, −x, y)`
> - 쿼터니언: `(x, y, z, w)_unity → (−z, x, −y, w)`
>
> **+X 전방**은 XR 트래킹 공간의 초기 정면 — 앱 시작(또는 리센터) 시점에 사용자가
> 바라보던 방향이다. 수신측(로봇 등)은 추가 변환 없이 그대로 사용하면 된다.

### 생략 규칙 (파서가 반드시 처리)

- `"tracked": false` 인 객체(hmd / 손 / 컨트롤러 / body)는 **그 아래 키가 아예 없다**
  (예: 미추적 손은 `{"side":"left","tracked":false}` 로 끝 — `palm`/`landmarks` 없음).
- `"valid": false` 인 pose(palm / landmark / grip / aim / body 관절)는
  `position`/`rotation` 이 **생략**된다 (0으로 채워지지 않음).

## 전체 예시 (실제 직렬화 순서)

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
        /* … 21개, i = 0..20 … */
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
      /* … 18개, i = 0..17 … */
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

- `timestamp` — 앱 시작 후 경과 초 (double).
- `frame` — 캡처 시점의 렌더 프레임 번호 (int).

## `hmd`

| 필드 | 타입 | 설명 |
| --- | --- | --- |
| `tracked` | bool | false면 아래 두 필드 생략 |
| `position` | [x,y,z] | 헤드셋 위치 (m) |
| `rotation` | [x,y,z,w] | 헤드셋 회전 |

---

## `hands` — 손 (hand tracking)

![손 랜드마크 / 손바닥 매핑](docs/images/hands_keymap.jpg)

항상 2개, `[left, right]`. 각 요소:

| 필드 | 타입 | 설명 |
| --- | --- | --- |
| `side` | `"left"` \| `"right"` | 어느 손인지 |
| `tracked` | bool | false면 이하 전부 생략 |
| `palm` | pose | 손바닥 중앙 pose. `{valid, position, rotation}` |
| `landmarks` | 배열(21) | 21개 랜드마크, 아래 표 순서 고정 |

- **`palm` 정의**: OpenXR `Palm` 관절을 우선 사용. 런타임이 제공하지 않으면
  위치 = `midpoint(Wrist, MiddleProximal)`, 회전 = Wrist 회전으로 대체.
- 각 landmark 요소는 `{ "i": <0..20>, "valid": bool, "position": …, "rotation": … }`.
  관절 하나가 그 프레임에 누락되면 그 요소만 `{"i": n, "valid": false}`.

### 랜드마크 순서 (MediaPipe 21점 표준)

| i | 이름 | ← OpenXR 관절 | i | 이름 | ← OpenXR 관절 |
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

(OpenXR 26관절 중 MediaPipe에 대응하는 21개만 사용. 검지~새끼의 Metacarpal과
Palm 관절은 랜드마크에서 제외 — palm은 별도 필드로 제공.)

---

## `controllers` — 컨트롤러

![HMD / 컨트롤러 키 매핑](docs/images/meta_keymap.jpg)

*그림의 각 물리 입력에 붙은 이름이 곧 발행되는 JSON 필드명이다. `grip_trigger`가
검지(전면) 트리거, `ctrl_trigger`가 그립(측면) 트리거임에 주의 — 아래 대응표
참고. 지원 기기 모두 동일한 배치를 따른다.*

항상 2개, `[left, right]`. **`hands`와 완전히 독립된 소스**로, 모드 전환이 아니다.
한 프레임에 손·컨트롤러가 **둘 다 / 하나만 / 둘 다 아님** 모두 가능하며,
수신측이 `tracked`인 쪽을 골라 쓰면 된다.

각 요소 (tracked=true일 때, 직렬화 순서대로):

| 필드 | 타입 | 설명 |
| --- | --- | --- |
| `side` | `"left"` \| `"right"` | 어느 손 컨트롤러인지 |
| `tracked` | bool | false면 이하 전부 생략 |
| `controller` | pose | **컨트롤러 손잡이의 6DoF pose** (hands의 palm에 대응) |
| `grip_trigger` | float 0..1 | **검지(전면) 트리거** — 그리퍼 제어 입력으로 사용 |
| `ctrl_trigger` | float 0..1 | **그립(측면) 트리거** 아날로그 |
| `thumbstick` | [x, y] | 각 축 -1..1 |
| `buttons` | 객체 | `{primary, secondary, menu, thumbstick}` 모두 bool |

- `buttons.primary` = A/X, `buttons.secondary` = B/Y, `buttons.thumbstick` = 스틱 클릭.

### ⚠ 필드 이름은 용도 기준 — 물리 입력과의 대응

필드 이름은 OpenXR 명명이 아니라 **텔레옵 용도 기준**이다. `grip_trigger`는
"그리퍼(gripper)를 조작하는 트리거"라는 역할 이름이지, 하드웨어의 그립 버튼이 아니다:

| JSON 필드 | 물리 입력 | OpenXR path |
| --- | --- | --- |
| `controller` | 손잡이 pose | `/input/grip/pose` |
| `grip_trigger` | **검지(전면) 트리거** | `/input/trigger/value` |
| `ctrl_trigger` | **그립(측면) 트리거** | `/input/squeeze/value` |

### tracked / valid 판정 규칙

- **`controller` pose 획득 실패 → 컨트롤러 전체가 `tracked: false`** (손잡이 pose가
  없으면 추종할 대상이 없으므로).
- 인터랙션 프로파일에 없는 입력(스틱 등)은 `0` / `false`로 채워진다.
- 앱 설정으로 컨트롤러 샘플링을 꺼도(`publishControllers = false`) `controllers`
  필드는 사라지지 않고 양쪽 모두 `tracked: false`로 나온다 — **스키마 형태는 항상 동일**.

---

## `body` — 상체 스켈레톤 (Inside-Out Body Tracking)

![바디 관절 매핑](docs/images/body_keymap.png)

*각 관절에 붙은 번호가 곧 `body.joints`의 인덱스 `i`다. 그림은 뒤에서 본 모습이라
착용자의 왼팔이 왼쪽에 온다. 관절 위치는 실측이 아닌 개략도다.*

배열이 아니라 객체 1개 (몸은 하나뿐이므로). `controllers`와 마찬가지로 **완전히
독립된 소스**다 — 한 프레임에서 손은 미추적인데 몸만 추적될 수도, 그 반대도,
둘 다이거나 둘 다 아닐 수도 있다.

관절값은 Meta의 **Inside-Out Body Tracking (IOBT)** — 헤드셋 카메라가 사용자의
실제 상체와 팔을 관측해 얻은 것이다. 추정 자체는 Horizon OS 런타임이 수행하고,
앱은 이를 켜고(OpenXR `XR_FB_body_tracking`) 고정밀 모드를 요청할
뿐이다(`XR_META_body_tracking_fidelity`).

| 필드 | 타입 | 설명 |
| --- | --- | --- |
| `tracked` | bool | false면 이하 전부 생략 |
| `fidelity` | `"high"` \| `"low"` \| `"unspecified"` | 이 관절값을 만든 트래킹 모드 — 아래 참고 |
| `confidence` | float 0..1 | 런타임이 보고하는 자세 신뢰도 |
| `joints` | 배열(18) | 상체 18관절, 아래 표 순서 고정 |

- 각 관절 요소는 `{ "i": <0..17>, "valid": bool, "position": …, "rotation": … }`.
  관절 하나가 그 프레임에 누락되면 그 요소만 `{"i": n, "valid": false}` —
  손 랜드마크와 동일한 규칙.

### `fidelity` — 팔 값을 얼마나 믿을지

| 값 | 의미 |
| --- | --- |
| `"high"` | **IOBT.** 런타임이 고정밀 요청을 수락 — 팔이 헤드셋 카메라로 실제 추적됨 |
| `"low"` | 런타임이 고정밀을 거부. 상체를 HMD·컨트롤러 pose로부터 *추정* — 특히 팔꿈치가 훨씬 부정확 |
| `"unspecified"` | `XR_META_body_tracking_fidelity` 미지원이라 런타임 기본 모드가 적용됨 (최신 Horizon OS의 Quest 3 / 3S에서는 이미 IOBT) |

### 관절 순서 (OpenXR `XrBodyJointFB` 0–17)

| i | 이름 | i | 이름 |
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

**왜 70개가 아니라 18개인가.** `XR_FB_body_tracking`의 기본 관절 집합은 70개지만,
번호가 몸통·팔 먼저(0–17), 양손이 그 뒤(18–69)로 매겨져 있다. 손은 이미 전용 핸드
트래킹 서브시스템에서 더 높은 정밀도로 `hands`에 실려 나가므로 18–69는 버린다 —
프레임이 작게 유지되고 `body`와 `hands` 사이에 **중복이 전혀 없다**.

따라서 이 스켈레톤은 손목 비틀림 관절(12 / 17)에서 끝나며, 이 지점이 해당 손
랜드마크 0번(`WRIST`)과 같은 위치다 — 두 스켈레톤이 이어지는 접점이다.

### 스켈레톤 계층

수신측이 스켈레톤을 그리거나 리깅할 때 쓰는 부모 → 자식 관계:

```
0 ROOT → 1 HIPS → 2 SPINE_LOWER → 3 SPINE_MIDDLE → 4 SPINE_UPPER → 5 CHEST
5 CHEST → 6 NECK → 7 HEAD
5 CHEST → 9 LEFT_SCAPULA  → 8 LEFT_SHOULDER  → 10 LEFT_ARM_UPPER  → 11 LEFT_ARM_LOWER  → 12 LEFT_WRIST_TWIST
5 CHEST → 14 RIGHT_SCAPULA → 13 RIGHT_SHOULDER → 15 RIGHT_ARM_UPPER → 16 RIGHT_ARM_LOWER → 17 RIGHT_WRIST_TWIST
```

### tracked / valid 판정 규칙

- 바디 트래킹은 **`com.oculus.permission.BODY_TRACKING`** 런타임 권한이 필요하다.
  사용자가 동의 팝업을 수락하기 전까지는 `tracked: false`로 발행되며, 수락되면
  재시작 없이 스스로 값을 내보내기 시작한다 (앱이 1초에 한 번 재시도).
- 바디 트래킹이 없는 헤드셋·런타임에서는 항상 `tracked: false`로만 나온다 —
  손 / HMD / 컨트롤러는 전혀 영향받지 않는다.
- 앱 설정으로 바디 샘플링을 꺼도(`publishBody = false`) `body` 필드는 사라지지 않고
  `tracked: false`로 나온다 — **스키마 형태는 항상 동일**.

---

## `mode` — 운용 모드 (음성 명령)

헤드셋에서 운용자가 음성으로 고른 모드. **모든 프레임**에 들어가므로, 늦게
접속한 수신 측도 현재 모드를 바로 알 수 있다.

| 필드 | 타입 | 설명 |
| --- | --- | --- |
| `state` | `"normal"` \| `"box"` | 현재 모드. `"normal"` = 평시 상태, `"box"` = 박스 핸들링. 앱을 켤 때마다 `"normal"`로 시작 |
| `seq` | int | 앱 시작 후 받아들인 음성 명령 수. 명령마다 1씩 증가하며, **이미 그 모드인데 같은 명령을 말해도 증가** |

- 명령: **"hey why"**(헤이 와이)라고 말한 뒤 5초 안에 **"normal"** 또는 **"box"**.
  "hey why box"처럼 한 번에 말해도 된다. 웨이크 문구 없이 명령어만 말하면 무시한다.
- **명령이 들어온 순간**에 반응하려면 `seq` 변화를, **현재 상태**만 필요하면
  `state`를 보면 된다.
- 헤드셋 화면의 상태 LED 아래에도 같은 값이 `state: Normal` /
  `state: BOX handling`으로 표시된다.
- 음성 인식은 헤드셋 안에서 오프라인(Vosk)으로 동작한다. 꺼져 있거나 쓸 수
  없을 때도 `mode`는 계속 전송되며 `{"state": "normal", "seq": 0}`에 머문다.

---

## `tracking` — 장치별 추적 상태

헤드셋과 각 컨트롤러의 **그립 포즈**(`controllers[i].controller`로 나가는 포즈)에
대해 런타임이 직접 알려주는 추적 상태. **매 프레임, 세 키 모두 항상** 들어간다.
`hmd.tracked` / `controllers[i].tracked`와는 별개의 더 세밀한 신호이며, 그 플래그들의
의미는 바뀌지 않는다.

| 키 | 장치 |
| --- | --- |
| `hmd` | 헤드셋 (센터 아이 / 뷰 포즈, `hmd`와 같은 포즈) |
| `left`, `right` | 해당 손 컨트롤러의 그립 포즈. 손(hand tracking)은 여기 없음 — 관절별 `valid`가 `hands`에 이미 있다 |

각 항목:

| 필드 | 타입 | 설명 |
| --- | --- | --- |
| `position` | string | `"tracked"` \| `"inferred"` \| `"none"` \| `"unknown"` — 아래 표 |
| `rotation` | string | 같은 값, 방향(회전)에 대해 |
| `linear_velocity` | [x,y,z] | m/s, `robot_world`. **런타임이 그 프레임에 유효하다고 표시할 때만** 들어감 |
| `angular_velocity` | [x,y,z] | rad/s, `robot_world`, 회전축 × 각속도 (오른손 법칙). **유효할 때만** |

| 값 | 의미 (OpenXR `XrSpaceLocationFlags`) |
| --- | --- |
| `"tracked"` | `*_VALID`와 `*_TRACKED` 모두 — 이번 프레임에 실제로 추적됨 |
| `"inferred"` | `*_VALID`만, `*_TRACKED` 아님 — 런타임이 값을 주지만 추정값. Quest 컨트롤러라면 보통 "헤드셋 카메라 시야 밖": 회전은 IMU로 계속 tracked, 위치는 inferred |
| `"none"` | 유효하지 않음 — 런타임에 값이 없음. 꺼져 있거나 연결 안 된 컨트롤러는 `"none"` |
| `"unknown"` | 앱이 런타임에 물어보지 못함: 기능 꺼짐, 세션이 아직 안 돎, 컨트롤러 그립 액션을 못 찾음, 호출 실패 |

- **출처.** 앱이 매 프레임 직접 `xrLocateSpace`(`XrSpaceVelocity` 연결)를 호출한다.
  헤드셋은 `VIEW` 레퍼런스 스페이스, 컨트롤러는 Unity가 컨트롤러 포즈를 읽는 것과
  **같은 그립 포즈 액션**으로 만든 액션 스페이스. 앱 스페이스 기준, 그 프레임의
  예측 표시 시각(발행되는 포즈가 가리키는 시각)에서 구한다. 이 프로젝트 자체
  OpenXR 기능 **Tracking State (publisher)** (`TrackingStateFeature`)가 하며, 켜져
  있어야 한다 (Full Setup이 켬).
- **Unity 플래그를 쓰지 않는 이유.** Unity는 장치마다 `isTracked`와 Position /
  Rotation 비트 하나씩만 준다. 네이티브 OpenXR 프로바이더가 OpenXR의 네 플래그에서
  이것을 어떻게 만드는지는 문서화돼 있지 않다. 그래서 `tracked: true`이면서
  `position: "inferred"`인 경우가 있을 수 있고 정상이다 — 둘 다 기록하고 후단에서 판단.
- **속도 좌표계.** 위치와 같은 `robot_world` 좌표계·기저 변환. 각속도는 축 벡터라
  쿼터니언의 벡터부처럼 변환된다. 속도는 런타임이 준 값이며 포즈 차분이 아니다.

---

## `system` — 헤드셋 전체 상태

항상 들어가며, **`wifi_lock`을 뺀 각 멤버는 모를 때 빠진다** — 수신 측은 다른
멤버가 있다고 가정하면 안 된다.

| 필드 | 타입 | 설명 |
| --- | --- | --- |
| `refresh_hz` | float | 디스플레이 주사율 (Unity XR 디스플레이 서브시스템 보고값) |
| `frame_hz` | float | 이 프레임의 `1 / XrFrameState.predictedDisplayPeriod` — 런타임이 앱 프레임을 내주는 주기. OpenXR상 패널 주사율과 다를 수 있다. Tracking State 기능 필요 |
| `wifi_lock` | string | 앱이 잡고 있는 Android Wi-Fi 락: `"low_latency"` (`WIFI_MODE_FULL_LOW_LATENCY`, Android 10+), `"high_perf"` (구버전 Android), `"off"` (안 잡음: 일시정지·비활성·Android 아님), `"failed"` (잡지 못함). 항상 들어감 |
| `thermal_status` | int | Android `PowerManager.getCurrentThermalStatus()`: `0` 없음, `1` light, `2` moderate, `3` severe, `4` critical, `5` emergency, `6` shutdown — `dumpsys thermalservice`가 보여주는 그 숫자. 2초마다 갱신 |
| `thermal_headroom` | float | Android `PowerManager.getThermalHeadroom(0)`: 열 여유 중 사용 중인 비율, `1.0` = *severe* 스로틀링 임계. 장치가 지원하지 않으면 빠짐. 2초마다 갱신 |
| `battery` | float 0..1 | 헤드셋 배터리 잔량 (Unity `SystemInfo.batteryLevel`). 2초마다 갱신 |
| `battery_status` | string | `"charging"` \| `"discharging"` \| `"not_charging"` \| `"full"` |
| `app_cpu_ms`, `app_gpu_ms` | float | Meta 런타임이 잰 앱의 CPU / GPU 프레임 시간(ms) (`XR_META_performance_metrics`, Unity XR 통계 `perfmetrics.appcputime` / `appgputime`). 런타임이 주지 않으면 빠짐 |
| `cpu_util`, `gpu_util` | float | 기기 CPU(코어 평균) / GPU 사용률 % (`perfmetrics.cpuutilavg` / `gpuutil`). 없으면 빠짐 |
| `compositor_dropped_frames` | float | 컴포지터 드롭 프레임 카운터 (`appstats.compositordroppedframes`, `/perfmetrics_meta/compositor/dropped_frame_count`). 누적값인지 구간값인지는 확인한 문서에 없음 — 쓰기 전에 연속 값을 비교해 볼 것 |
| `perf` | object | `{"cpu", "gpu"}`, 각각 `"normal"` \| `"warning"` \| `"impaired"`: 런타임 자체 성능 알림(`XR_EXT_performance_settings`), compositing / rendering / thermal 하위 도메인 중 가장 나쁜 값. 첫 알림 전에는 `"normal"`. 런타임이 확장을 켰을 때만 들어감 |

- **Wi-Fi 락.** 락이 없을 때 Quest 3에서 줄이 몰려서 왔다: Wi-Fi 절전으로 인한
  40–80 ms 공백, 그리고 20초마다 OS 주기 스캔으로 인한 130–150 ms 공백 묶음. 앱은
  시작·복귀할 때 락을 잡고 일시정지·종료 때 놓는다. Android는 헤드셋이 AP에 연결돼
  있고, 화면이 켜져 있고, 앱이 포그라운드일 때만 적용한다. 배터리·처리량을 조금
  희생해 지연을 줄이며 스캔 빈도를 줄일 *수도* 있다 — 20초 공백이 사라지는지는
  측정해 봐야 한다. `"low_latency"`는 락을 잡고 있다는 뜻이지 그 순간 Android가
  적용 중이라는 뜻은 아니다. USB(`adb forward`)에서는 상관없다.
- **프레임레이트.** 앱은 시작할 때(그리고 복귀할 때) **72 Hz** 디스플레이 주사율을
  요청하고(`Meta Quest: Display Utilities`, `XR_FB_display_refresh_rate`; 런타임이 72를
  지원 목록에 올릴 때만), CPU·GPU 성능 레벨 힌트 **SustainedHigh**를 보낸다
  (`XR Performance Settings`, `XR_EXT_performance_settings`). 둘 다 요청일 뿐이다.
  앱이 **할 수 없는 것**: 헤드셋이 뜨거울 때 Horizon OS가 클럭을 낮추거나 프레임레이트를
  떨어뜨리는 것을 막기, 클럭 직접 설정, 센서 온도 읽기, 프레임을 놓칠 때 런타임이 더
  빨리 페이싱하게 만들기. 그래서 `thermal_status`, `thermal_headroom`, `perf`와 프레임 통계
  (`app_cpu_ms`, `app_gpu_ms`, `cpu_util`, `gpu_util`, `compositor_dropped_frames`)는
  녹화의 프레임레이트가 *왜* 떨어졌는지 보이기 위한 것이지 막기 위한 것이 아니다.
- 앱의 실제 프레임레이트는 이미 스트림에 있다: 한 줄 = 앱 한 프레임이므로 연속한
  줄의 `1 / Δtimestamp`가 앱이 실제로 돈 속도. 이것이 `frame_hz`보다 낮으면 앱이
  프레임을 놓치는 것이고, `frame_hz` 자체가 떨어지면 런타임이 페이싱을 바꾼 것.

---

## `recorder` — 헤드셋이 이해한 레코더 상태 (UMI 빌드 전용)

**Meta with UMI** 빌드의 모든 프레임에만 들어간다(다른 두 빌드의 프레임은 그대로).
헤드셋이 마지막으로 받아들인 [PC → 헤드셋](#pc--헤드셋-umi-빌드-전용) 메시지를
되돌려 보내므로, 레코더가 메시지 도착을 확인할 수 있다.

```json
"recorder": { "state": "recording", "episode": 12, "received": 7 }
```

| 필드 | 타입 | 설명 |
| --- | --- | --- |
| `state` | `"unknown"` \| `"idle"` \| `"recording"` | 레코더 메시지가 오기 전, 그리고 마지막 메시지를 보낸 클라이언트가 끊긴 뒤에는 `"unknown"` |
| `episode` | int | 그 메시지의 에피소드 번호. 없었으면(또는 `state`가 `"unknown"`이면) 빠짐 |
| `received` | int | 앱 시작 후 받아들인 유효한 recording 메시지 수 (초기화 안 됨) |

---

## PC → 헤드셋 (UMI 빌드 전용)

메시지 종류는 둘: 아래의 `recording`과, 이 절 끝의 `camera_view`(PC의 head 카메라가 찍는 범위).

**Meta with UMI** 빌드에서 헤드셋은 접속한 모든 클라이언트로부터 **줄바꿈으로 끝나는
UTF-8 JSON 줄**을 읽는다. 스트림을 보내는 그 TCP 연결 그대로이며(클라이언트마다 읽기
스레드 하나, 송신 경로는 그대로), 지금은 메시지 한 종류:

```json
{"type": "recording", "recording": true, "episode": 12, "text": "pick cup"}
```

| 필드 | 타입 | 필수 | 설명 |
| --- | --- | --- | --- |
| `type` | string | 예 | `"recording"`. 다른 type의 줄은 무시하므로 나중에 type을 추가할 수 있다 |
| `recording` | bool | 예 | `true` = 녹화 중, `false` = 대기. 이 키가 없는 `"recording"` 줄은 무시한다(`false`로 읽지 않음) |
| `episode` | int ≥ 0 | 아니오 | 에피소드 번호. 헤드셋에 표시되고 `recorder.episode`로 되돌아온다 |
| `text` | string | 아니오 | 녹화 중 헤드셋에 보일 짧은 메모. 앞 24자만, 제어 문자 제거. HUD 폰트는 라틴 문자만 지원 |

- **이벤트가 아니라 상태다.** 바뀔 때마다 보내면 되고, 같은 상태를 다시 보내도
  무해하다(햅틱 추가 없음). 상태는 다음 메시지가 오거나 보낸 클라이언트가 끊길 때까지
  유지된다(끊기면 `recorder.state`가 `"unknown"`).
- **햅틱**은 `recording`이 바뀔 때: `true`가 되면 양쪽 컨트롤러에 150 ms 한 번,
  `false`가 되면 80 ms 두 번(`true`인 채로 보낸 클라이언트가 끊겨도).
- 1024바이트보다 긴 줄, 깨진 JSON, 모르는 type은 버린다(헤드셋 로그에 한 번 기록).
  `\r\n` 줄끝도 받는다.
- 어느 클라이언트든 보낼 수 있고 마지막 유효 메시지가 이긴다. 받기만 하는 클라이언트는
  바꿀 것이 없다 — 쓰지 않으면 그만이다.

예 (Python, 프레임을 읽는 그 소켓에서):

```python
sock.sendall(b'{"type":"recording","recording":true,"episode":12}\n')
```

---

## 파싱 분기 요약

| 조건 | 출력 | 주의 |
| --- | --- | --- |
| HMD 미추적 | `"hmd": {"tracked": false}` | `position`/`rotation` 키 없음 |
| 손 미추적 | `{"side": …, "tracked": false}` | `palm`/`landmarks` 키 없음 |
| palm/landmark `valid:false` | `{"valid": false}` / `{"i": n, "valid": false}` | `position`/`rotation` 키 없음 |
| 컨트롤러 미추적 | `{"side": …, "tracked": false}` | `controller` 이하 전부 키 없음 |
| body 미추적 | `"body": {"tracked": false}` | `fidelity`/`confidence`/`joints` 키 없음 |
| body 관절 `valid:false` | `{"i": n, "valid": false}` | `position`/`rotation` 키 없음 |
| `tracking` 속도 무효 | 예: `{"position": "none", "rotation": "none"}` | `linear_velocity` / `angular_velocity` 키 없음 |
| `system` 멤버 모름 | 예: `"system": {"wifi_lock": "off"}` | 그 멤버 키 없음 |
| UMI 빌드가 아님 | `"recorder"` 키 없음 | Meta with UMI만 보낸다 |
| `recorder`에 에피소드 없음 | `{"state": "idle", "received": 3}` | `episode` 키 없음 |

### `camera_view` — PC의 head 카메라가 찍는 범위 (UMI 빌드 전용, PC → 헤드셋)

운용자는 passthrough로 보는데, PC가 기록하는 head 카메라의 시야는 그보다 훨씬 좁다. 이 메시지로 그 카메라의
시야가 어디인지 알려 주면 헤드셋이 passthrough 위에 3D 선으로 그린다(`CameraViewGuide`): 시야의 네 모서리 선,
정해진 거리의 가는 틀, 그리퍼 손끝 거리의 굵은 틀.

```json
{"type": "camera_view", "show": true, "origin": [0.109, 0.037, 0.025], "axis": [0.91, -0.052, -0.411],
 "corners": [1.211, 0.679, -0.05, 1.147, -0.692, -0.018, 0.827, -0.693, -0.725, 0.891, 0.678, -0.757],
 "tip": [-0.055, -0.016, -0.154], "depths": [0.4, 0.8]}
```

| 필드 | 타입 | 필수 | 설명 |
| --- | --- | --- | --- |
| `type` | string | 예 | `"camera_view"` |
| `show` | bool | 아니오 | `false`면 선을 숨김(기본 `true`) |
| `origin` | [x, y, z] | 예 | 헤드셋 pose 좌표계(`hmd`의 좌표계)에서 카메라의 광학 중심, m, 축은 `robot_world`와 같음(x 앞, y 왼쪽, z 위) |
| `axis` | [x, y, z] | 예 | 그 좌표계에서 카메라의 광축(단위 벡터) |
| `corners` | 숫자 12개 | 예 | 영상의 좌상, 우상, 우하, 좌하 모서리가 `axis` 방향 1 m 거리에서 있는 곳(거리 `d`의 모서리 = `origin + d * (corner - origin)`) |
| `tip` | [x, y, z] | 예 | 오른쪽 컨트롤러 pose 좌표계에서 그리퍼 손끝, 같은 축 |
| `depths` | 숫자들 | 아니오 | 가는 기준 틀의 거리(m), 최대 4개 |

- `recording`처럼 상태다: 다음 `camera_view`가 오거나 보낸 클라이언트가 끊길 때까지 유지(끊기면 아무것도 그리지 않음).
- 선의 정확도는 PC가 가진 변환(헤드셋 안의 카메라, 컨트롤러 안의 그리퍼)만큼이다.
