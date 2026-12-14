# SanaToys

개인 Windows PC용 유틸리티 모음. 트레이에 상주하는 허브 앱(SanaToys)과, 따로 동작하는 데스크톱 펫 · Windhawk 모드 묶음으로 이루어져 있다.

| 경로 | 내용 | 문서 |
|---|---|---|
| `src/` | **SanaToys 앱** — 작은 도구들을 한곳에서 실행 · 관리하는 WPF 트레이 앱 | 아래 |
| `desktoppet/` | GPU 가속 2D 데스크톱 펫 (Win32 + DirectComposition + Direct2D) | [desktoppet/README.md](desktoppet/README.md) |
| `windhawk/` | Windows 11 태스크바 스타일러 포크, Battery Island 위젯, 배터리 수집기 BatteryTray | [windhawk/README.md](windhawk/README.md) |
| `docs/` | US88 패널 프로토콜 분석과 작업 기록 | [docs/US88Control.README.md](docs/US88Control.README.md) |
| `tools/` | US88 USB 캡처 · 분석 스크립트(Python), 디스플레이 모드 · 아이콘 생성 스크립트 | — |

## SanaToys 앱 (`src/`)

`src/SanaToys.App`이 셸(트레이, 시작 시 자동 실행, 설정 저장)이고, 각 기능은 `src/Modules/*`의 모듈로 붙는다.

| 모듈 | 하는 일 |
|---|---|
| US88 | LIAN LI 8.8" Universal Screen을 Windows 모니터로 등록하지 않고 USB(WinUSB)로 직접 구동 — 화면 영역 캡처 → 패널 전송, LED 링 효과. L-Connect 불필요. [프로토콜](docs/US88_PROTOCOL.md) |
| StackChan | M5Stack StackChan BLE 제어(머리 각도 · 표정 · RGB)와 USB PC 오디오 브리지. [README](src/Modules/StackChan/README.md) |
| DeepLCompanion | DeepL을 내장한 항상 위 컴패니언 창, 선택한 텍스트 바로 번역 |
| WindowCapture | 단축키 후 창을 클릭하면 그 창만 클립보드로 캡처 |
| ContextMenuCleaner | 탐색기 우클릭 메뉴 항목을 위치별로 보고 원하지 않는 항목만 숨김 |
| CommandMedic | PowerShell 명령을 실행하지 않고 파싱만 해서, 이 PC에서 쓸 수 있는 명령과 필요한 패키지를 진단 |
| UsbTree | USB 장치 트리와 장치별 "전원 절약을 위해 끄기" 설정 |
| OpenRgbKnob | 미디어 노브로 OpenRGB Effects 밝기 조절 |
| ClassicCodexIcon | ChatGPT 앱의 트레이 아이콘 · 이름을 클래식 Codex 아이콘으로 유지 |

### 빌드

준비물: Windows 10 2004 이상 x64, .NET 9 SDK(또는 net9 대상을 빌드할 수 있는 상위 SDK).

```powershell
dotnet build src\SanaToys.App\US88Control.App.csproj -c Release
```

결과물 이름은 `SanaToys.exe`다. General 탭의 "Windows 시작 시 자동 실행"을 켜면 로그온 예약 작업
`SanaToys at logon`(가장 높은 권한)이 등록되고, 그 뒤로는 일반 권한으로 실행해도 이 예약 작업으로 넘겨
관리자 권한으로 뜬다(OpenRGB 제어가 같은 권한 수준을 요구하기 때문).

## 참고

- 각 하위 폴더의 README가 설치 · 사용법의 기준이다. 이 문서는 목차 역할만 한다.
- 장치 · 모니터 구성에 맞춘 값(모니터 ID, 화면 폭 등)이 들어 있으니, 다른 PC에서는 각 README의 설치 절차를 따른다.
