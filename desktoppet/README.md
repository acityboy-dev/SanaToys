# DesktopPetWinUI

Windows 10 2004 이상 x64용 GPU 가속 2D 데스크톱 펫입니다. 일반 XAML 창 대신 네이티브 Win32 + DirectComposition + Direct2D 합성 표면을 사용해 PNG 알파와 투명 영역 click-through를 유지합니다.

## 실행

자체 포함 배포본은 `release/win-x64/DesktopPet.exe`입니다. 기존 바탕화면 펫은 자동으로 교체하지 않습니다.

조작:

- 양쪽 볼·가슴·허벅지/다리를 왼쪽 버튼으로 잡아 드래그: 창은 고정되고 HitMap으로 칠한 살 주변만 강한 장력으로 늘어난 뒤 recoil/bounce
- 눈·이마·턱·팔·머리카락·액세서리·상의 바깥·치마·신발 드래그: 재질을 늘리지 않고 펫 전체 위치 이동
- Shift+왼쪽 드래그: 어느 부위에서든 강제로 펫 전체 위치 이동
- 짧게 클릭: 신체 영역에 따른 표정·반동
- 더블클릭: 무음 타이핑 채팅창 열기. 캐릭터 답변은 펫 옆 클릭 통과형 말풍선에도 표시됨
- 우클릭: Character Persona와 공식 XiaoZhi 연결 상태를 편집하는 설정창 열기
- 오른쪽 아래 모서리 호버 후 나타나는 청록색 핸들 드래그: 0.08배~8배 연속 확대/축소
- 마우스 휠: 같은 범위에서 단계 확대/축소. 매 크기에 맞는 GPU 표면을 만들고 Direct2D HighQualityCubic 보간을 사용함
- 창 닫기 요청: 280ms fade-out 후 자원 정리

위치는 `%LOCALAPPDATA%\DesktopPet\window-state.json`, Character Profile은 `character-profile.json`, 관계·상호작용·대화 기억은 `character-memory.db`, 로그는 `Logs\desktop-pet.log`에 저장됩니다.

## 설정

배포 폴더의 `Configuration/config.json`에서 호흡, 물리, 렌더링, 공식 XiaoZhi OTA, 오디오 장치 정책을 바꿀 수 있습니다. Character Name, 자유 입력 Persona, Speech Style, Response Style, Response Length는 캐릭터 우클릭 설정창에서 저장합니다.

XiaoZhi는 `https://api.tenclass.net/xiaozhi/ota/` 공식 bootstrap만 사용합니다. 설정창의 연결 버튼을 눌렀을 때 persistent Device-Id/Client-Id로 OTA를 호출하고, 필요한 경우 활성화 코드를 표시한 뒤 공식 OTA가 돌려준 WebSocket URL/token만 사용합니다. 로컬·Docker·PowerMem·로컬 ASR/TTS/LLM 서버 코드는 포함하지 않습니다. 일반 개발자 API key 입력란도 만들지 않았습니다.

공식 소스 조사 결과 runtime Persona/Context 주입과 일반 text message 입력은 지원되지 않습니다. 따라서 `CharacterContextBuilder`는 로컬 context를 만들되 `IXiaoZhiPersonaBridge`가 `PersonaSyncSupported=false`로 전송을 차단합니다. 상세 지원 표는 `docs/XIAOZHI_OFFICIAL_CLOUD_CAPABILITIES.md`에 있습니다.

타이핑 채팅은 `ITextConversationBackend`로 XiaoZhi 음성 세션과 분리했습니다. 현재 기본 backend는 소리·네트워크를 사용하지 않는 로컬 캐릭터 응답이며 Character Profile과 SQLite 대화 요약을 사용합니다. 향후 공식 text API나 사용자가 선택한 LLM backend를 추가해도 UI·말풍선·기억 계층은 그대로 유지됩니다.

오디오 안전 기본값:

```json
"audio": {
  "enableCapture": false,
  "enablePlayback": false,
  "allowPhysicalOutputDevice": false
}
```

이 세 값 때문에 기본 실행과 자동 테스트는 마이크나 스피커를 열지 않습니다. 물리 스피커 출력은 `enablePlayback`과 `allowPhysicalOutputDevice`를 사용자가 모두 켠 경우에만 생성됩니다. 기본 `connectOnStartup=false`이므로 외부 네트워크도 자동 사용하지 않습니다. 더블클릭은 음성 입력이 아니라 타이핑 채팅을 엽니다.

## 에셋

`Assets/Expressions`의 `normal`, `happy`, `shame`, `pout`, `cry`를 시작할 때 한 번 WIC로 읽어 GPU bitmap과 CPU alpha mask로 캐시합니다. 눈 깜빡임 에셋과 타이머는 사용하지 않습니다. 표정마다 약간 다른 전신 정렬은 하반신 alpha 중심 실측 오프셋과 140ms GPU crossfade로 완화합니다.

드래그 변형은 전신 ScaleTransform이나 분할 격자가 아닙니다. 연속된 원본 위에 방사형 알파로 페더링한 단일 GPU 패치를 변환하므로 강하게 당겨도 타일 균열이 생기지 않습니다. `Assets/HitMaps/character_hit_map.png`에서 초록은 볼, 파랑은 가슴, 청록은 다리, 회색은 rigid 영역입니다. 볼은 눈과 입을 제외한 작은 패치만 허용하고 팔은 전부 제외했습니다. 허용 영역마다 좁은 타원 반경을 사용하므로 경계는 고정되고 잡은 살 주변만 늘어납니다. `tools/GenerateHitMap.ps1`로 동일한 1024×1536 HitMap을 재생성할 수 있습니다.

`Assets/HitMaps/character_hit_map.png`는 현재 캐릭터 알파 실루엣과 동일한 1024×1536 해상도입니다. HitMap이 없을 때만 보수적인 좌표 fallback을 사용하며, 그 경우에도 볼·가슴·다리 외에는 국소 변형을 허용하지 않습니다.

## 빌드와 테스트

```powershell
dotnet build DesktopPet.csproj -c Release --no-restore
dotnet run --project tests\DesktopPet.CoreTests\DesktopPet.CoreTests.csproj -c Release --no-restore
dotnet publish DesktopPet.csproj -c Release --no-restore -p:PublishDir=release\win-x64\
```

프로젝트 자체가 `SelfContained=true`와 `WindowsAppSDKSelfContained=true`를 사용하므로 `bin\Release\...\DesktopPet.exe`와 publish 결과가 서로 다른 런타임 형태로 섞이지 않습니다.

코어 테스트는 극단적인 fixed-step 드래그, 국소 pull 포화/허벅지-상체 격리/역변환/release settle, typed-chat fallback, interaction, hit map, 상태 우선순위, PCM/Opus, 물리 출력 기본 차단, Character Profile JSON, SQLite 기억, context 전송 차단, 공식 OTA header/response/activation 202, XiaoZhi hello/파싱을 검사합니다.

## 구조

- `Windowing`: 네이티브 창, DPI/멀티 모니터, 메시지·수명주기
- `Rendering`: Direct3D 11/Direct2D/DirectComposition, texture cache, 합성 transform
- `Physics`: fixed 120Hz spring, inertia, squash/stretch, bounce
- `Interaction`: 역변환 alpha/hit-map 판정과 포인터 이벤트
- `Character`: Profile 저장, SQLite 관계·상호작용·대화 기억, context builder, 상태·표정
- `Conversation`: 교체 가능한 타이핑 backend와 로컬 무음 응답
- `Audio`: WASAPI opt-in 장치, PCM queue, Opus, RMS
- `Services/XiaoZhi`: 공식 OTA/activation, persistent device identity, 공식 v1 raw-Opus WebSocket, reconnect, capability/persona bridge, MCP 확장점

Windows installation을 공식 cloud가 실제 ESP device로 수용하는지는 공식 자료에 확인되지 않아 `Unconfirmed`입니다. 연결 실패나 잘못된 패킷은 렌더러·Character Engine·로컬 기억과 분리되어 데스크톱 펫을 종료시키지 않습니다.
