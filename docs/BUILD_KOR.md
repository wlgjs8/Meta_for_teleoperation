**한국어** | [English](BUILD.md) · [← README](../README_KOR.md)

# APK 빌드

## 필수 설치 (머신에 직접)

| 필요한 것 | 비고 |
| --- | --- |
| **Unity Editor `6000.2.12f1`** | 이 프로젝트의 고정 버전 (Unity Hub로 설치) |
| **Android Build Support 모듈** | 위 에디터에 Hub로 추가. OpenJDK + Android SDK/NDK가 번들되므로 별도 설치 불필요 |
| **`adb`** (Android platform-tools) | APK를 기기에 설치하고 로그를 보는 데 필요 (빌드 자체에는 불필요). Ubuntu/Debian은 `sudo apt install adb`. Android Build Support에 번들된 `<Editor>/Data/PlaybackEngines/AndroidPlayer/SDK/platform-tools/adb`를 PATH에 추가해 써도 된다 |

그 외 프로젝트 설정(패키지, 씬, XR 설정, 권한)은 **전부 repo에 포함**돼 있어 클론 후
Unity로 열면 자동 복원된다. 첫 오픈 시 패키지 임포트가 끝나면 한 번만 확인:
**Project Settings ▸ XR Plug-in Management ▸ Android**에서 `OpenXR` 로더와
`Hand Tracking Subsystem` + `Meta Quest Support` + `AR Session`/`AR Camera`(Meta)
+ `Meta Inside-Out Body Tracking (publisher)` + `Tracking State (publisher)`
+ `Meta Quest: Display Utilities` + `XR Performance Settings` 기능이 켜져 있는지.
(`Tools ▸ Hand Tracking Viz ▸ 3. Full Setup`이 이들을 멱등하게 모두 켜준다.)

## 빌드 방법

- **에디터 메뉴**: `Build ▸ Android APK` → `Build/<productName>.apk`
- **배치 모드** (에디터 UI 없이):
  ```bash
  Unity -quit -batchmode -nographics -projectPath . \
        -buildTarget Android -executeMethod BuildAndroid.Build \
        -output Build/Meta_with_hands.apk
  ```
- **전체 APK 한 번에** (권장):
  ```bash
  UNITY=~/Unity/Hub/Editor/6000.2.12f1/Editor/Unity ./Tools/build_all.sh
  # → Build/Meta_with_hands.apk        (com.dongridong.metahand,       "Meta with hands")
  # → Build/Meta_with_controllers.apk  (com.dongridong.metacontroller, "Meta with controller")
  # → Build/Meta_with_UMI.apk          (com.dongridong.metaumi,        "Meta with UMI")
  ```
  APK들은 패키지명이 달라 헤드셋에 **나란히 설치**되고, 앱 이름은 각각
  **Meta with hands** / **Meta with controller** / **Meta with UMI**로 표시된다(`productName` 기준.
  APK 파일명은 언더스코어 유지). 제품 정체성은 빌드 인자
  (`-productName` / `-applicationIdentifier`)로 주입되고 빌드 후 원복되므로
  `ProjectSettings.asset`은 더러워지지 않는다.

  **동작상** 유일한 차이는 컨트롤러 빌드에만 넘기는 `-handVisualization off`로,
  해당 APK에서 손 스켈레톤/랜드마크 렌더링을 컴파일 단계에서 제거한다. 손 추적
  자체는 계속 켜져 있으므로 컨트롤러를 내려놓거나 추적이 끊기면 Quest 런타임은
  여전히 손으로 전환하는데, 이 옵션이 없으면 컨트롤러 앱에서 세션 도중 패스스루
  위로 손 뼈대가 튀어나온다.

  **발행되는 데이터는 두 APK가 동일하다.** `hands` / `controllers` / `body`는
  변형과 무관하게 같은 방식으로 스트리밍되며([SCHEMA_KOR.md](../SCHEMA_KOR.md)),
  `-handVisualization`은 헤드셋에 무엇을 그리는지에만 영향을 준다.

### UMI 빌드 (`-umi on`)

`Meta with UMI`는 핸드헬드 데이터 수집 리그용이다: 운용자가 패스스루로 Quest를 쓰고
**오른쪽 컨트롤러**를 고정한 그리퍼를 들고, PC가 카메라와 함께 포즈 스트림을 녹화한다.
컨트롤러 빌드(`-handVisualization off`)에 `-umi on`을 더한 것으로, `HTV_UMI`를
정의해 **이 APK에서만** 다음을 켠다:

| | |
| --- | --- |
| **3단계 컨트롤러 LED** | 왼쪽/오른쪽 상태 LED가 **컨트롤러만** 표시: 초록 = 위치·회전 추적, 노랑 = 회전은 추적되지만 위치는 추정(보통 카메라 시야 밖), 빨강 = 미추적. `tracking`([SCHEMA_KOR.md](../SCHEMA_KOR.md)) 기준이며, 그 값이 `"unknown"`이면 초록/빨강으로 대체. 여기서는 손이 추적돼도 LED가 초록이 되지 않는다 |
| **PC → 헤드셋 메시지** | 접속한 각 클라이언트로부터 JSON 줄을 읽고(형식: [SCHEMA_KOR.md › PC → 헤드셋](../SCHEMA_KOR.md#pc--헤드셋-umi-빌드-전용)), 이해한 내용을 매 프레임 `recorder`로 되돌려 보낸다 |
| **녹화 표시** | 수신 LED 뒤의 작은 사각형: PC가 녹화 중이라고 하면 빨강, 대기라고 하면 회색, 아직 아무 말이 없으면(또는 그 클라이언트가 끊기면) 숨김. 녹화 중에는 아래 줄에 `REC #<에피소드> <텍스트>`가 붙는다 |
| **이름과 설명 문구** | 각 표시 옆에 이름이 붙는다: `HMD`, `LEFT`, `RIGHT`, `PC`, 녹화 표시는 `REC` / `IDLE`. 아래 줄은 초록이 아닌 표시가 무슨 뜻인지 글로 알려 준다(`RIGHT position inferred`, `LEFT not tracked`, `PC not connected` 등). 모두 정상이면 `all OK`. 이 빌드에서는 운용 모드 줄을 대신한다 |
| **햅틱** | 양쪽 컨트롤러: 녹화 시작 시 150 ms 한 번, 정지 시 80 ms 두 번(녹화 중 레코더 연결이 끊겨도). 한쪽 컨트롤러: 그 컨트롤러 단계가 나빠지면(초록 → 노랑 → 빨강) 60 ms 한 번, 컨트롤러당 1초에 최대 한 번 |

나머지(다른 두 APK가 발행하는 모든 필드 포함)는 같다. hands / controller 빌드는
소켓에서 아무것도 읽지 않는다.

## 기기에 설치

1. Quest **개발자 모드** 활성화(Meta Horizon 모바일 앱), PC에 `adb` 준비,
   USB(또는 무선 adb) 연결.
2. 서명은 키 미지정 시 **디버그 서명이 자동 적용** → sideload에 별도 키 불필요.
   ```bash
   adb install -r Build/Meta_with_hands.apk
   ```
3. 첫 실행 시 **손 추적**·**바디 트래킹** 권한 다이얼로그 허용. 바디는 다이얼로그를
   수락하기 전까지 `tracked: false`로 나오다가, 수락하면 재시작 없이 스스로
   발행을 시작한다.
