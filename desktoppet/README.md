# DesktopPetWinUI

Windows 10 2004 이상 x64용 GPU 가속 2D 데스크톱 펫입니다. 일반 XAML 창 대신 네이티브 Win32 + DirectComposition + Direct2D 합성 표면을 사용해 PNG 알파와 투명 영역 click-through를 유지합니다.

## 실행

자체 포함 배포본은 `release/win-x64/DesktopPet.exe`입니다. 기존 바탕화면 펫은 자동으로 교체하지 않습니다.

조작:

- 캐릭터를 왼쪽 버튼으로 잡아 드래그: 잡은 국소 부위의 탄성 stretch, release overshoot/bounce. 영향 반경 밖의 몸은 변형하지 않음
- 짧게 클릭/더블클릭: 신체 영역에 따른 표정·반동
- 우클릭: Character Persona와 공식 XiaoZhi 연결 상태를 편집하는 설정창 열기
- 마우스 휠: 0.25배~5배 확대/축소. 렌더러를 새 물리 해상도로 만들고 Direct2D HighQualityCubic 보간을 사용함
- 창 닫기 요청: 280ms fade-out 후 자원 정리

위치는 `%LOCALAPPDATA%\DesktopPet\window-state.json`, Character Profile은 `character-profile.json`, 관계·상호작용·대화 기억은 `character-memory.db`, 로그는 `Logs\desktop-pet.log`에 저장됩니다.

## 설정

배포 폴더의 `Configuration/config.json`에서 호흡, 물리, 렌더링, 공식 XiaoZhi OTA, 오디오 장치 정책을 바꿀 수 있습니다. Character Name, 자유 입력 Persona, Speech Style, Response Style, Response Length는 캐릭터 우클릭 설정창에서 저장합니다.

XiaoZhi는 `https://api.tenclass.net/xiaozhi/ota/` 공식 bootstrap만 사용합니다. 설정창의 연결 버튼을 눌렀을 때 persistent Device-Id/Client-Id로 OTA를 호출하고, 필요한 경우 활성화 코드를 표시한 뒤 공식 OTA가 돌려준 WebSocket URL/token만 사용합니다. 로컬·Docker·PowerMem·로컬 ASR/TTS/LLM 서버 코드는 포함하지 않습니다. 일반 개발자 API key 입력란도 만들지 않았습니다.

공식 소스 조사 결과 runtime Persona/Context 주입과 일반 text message 입력은 지원되지 않습니다. 따라서 `CharacterContextBuilder`는 로컬 context를 만들되 `IXiaoZhiPersonaBridge`가 `PersonaSyncSupported=false`로 전송을 차단합니다. 상세 지원 표는 `docs/XIAOZHI_OFFICIAL_CLOUD_CAPABILITIES.md`에 있습니다.

오디오 안전 기본값:

```json
"audio": {
  "enableCapture": false,
  "enablePlayback": false,
  "allowPhysicalOutputDevice": false
}
```

이 세 값 때문에 기본 실행과 자동 테스트는 마이크나 스피커를 열지 않습니다. 물리 스피커 출력은 `enablePlayback`과 `allowPhysicalOutputDevice`를 사용자가 모두 켠 경우에만 생성됩니다. 기본 `connectOnStartup=false`이므로 외부 네트워크도 자동 사용하지 않습니다. 공식 OTA provisioning이 완료되고 `enableCapture`를 사용자가 켠 경우에만 캐릭터 더블클릭으로 음성 입력을 시작/중지합니다.

## 에셋

`Assets/Expressions`의 `normal`, `happy`, `shame`, `pout`, `cry`를 시작할 때 한 번 WIC로 읽어 GPU bitmap과 CPU alpha mask로 캐시합니다. 눈 깜빡임 에셋과 타이머는 사용하지 않습니다. 표정마다 약간 다른 전신 정렬은 하반신 alpha 중심 실측 오프셋과 140ms GPU crossfade로 완화합니다.

드래그 변형은 전신 ScaleTransform이 아닙니다. 2D 격자에 잡은 좌표 중심의 감쇠 변형장을 적용하며, 신체 영역과 세로 위치에 따라 영향 반경을 달리합니다. `rendering.deformationColumns`, `deformationRows`, `localDeformationRadiusScale`로 품질과 범위를 조정할 수 있습니다.

선택적인 `Assets/HitMaps/character_hit_map.png`가 있으면 색상별 신체 부위를 사용합니다. 없으면 현재 표정의 CPU alpha mask와 전신 좌표 fallback으로 얼굴·머리카락·팔·몸통·치마·다리·발을 나눠 국소 반경과 기억 카운터에 사용합니다.

## 빌드와 테스트

```powershell
dotnet build DesktopPet.csproj -c Release --no-restore
dotnet run --project tests\DesktopPet.CoreTests\DesktopPet.CoreTests.csproj -c Release --no-restore
dotnet publish DesktopPet.csproj -c Release --no-restore -p:PublishDir=release\win-x64\
```

프로젝트 자체가 `SelfContained=true`와 `WindowsAppSDKSelfContained=true`를 사용하므로 `bin\Release\...\DesktopPet.exe`와 publish 결과가 서로 다른 런타임 형태로 섞이지 않습니다.

코어 테스트는 극단적인 fixed-step 드래그, 국소 변형/역변환, release settle, interaction, hit map, 상태 우선순위, PCM/Opus, 물리 출력 기본 차단, Character Profile JSON, SQLite 기억, context 전송 차단, 공식 OTA header/response/activation 202, XiaoZhi hello/파싱을 검사합니다.

## 구조

- `Windowing`: 네이티브 창, DPI/멀티 모니터, 메시지·수명주기
- `Rendering`: Direct3D 11/Direct2D/DirectComposition, texture cache, 합성 transform
- `Physics`: fixed 120Hz spring, inertia, squash/stretch, bounce
- `Interaction`: 역변환 alpha/hit-map 판정과 포인터 이벤트
- `Character`: Profile 저장, SQLite 관계·상호작용·대화 기억, context builder, 상태·표정
- `Audio`: WASAPI opt-in 장치, PCM queue, Opus, RMS
- `Services/XiaoZhi`: 공식 OTA/activation, persistent device identity, 공식 v1 raw-Opus WebSocket, reconnect, capability/persona bridge, MCP 확장점

Windows installation을 공식 cloud가 실제 ESP device로 수용하는지는 공식 자료에 확인되지 않아 `Unconfirmed`입니다. 연결 실패나 잘못된 패킷은 렌더러·Character Engine·로컬 기억과 분리되어 데스크톱 펫을 종료시키지 않습니다.
