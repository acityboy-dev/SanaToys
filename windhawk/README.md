# Windhawk 모드 (태스크바 스타일 + Battery Island)

이 PC의 태스크바 모양과 Battery Island 위젯을 다른 PC에서 그대로 재현하기 위한 묶음.

| 경로 | 내용 |
|---|---|
| `mods/local@windows-11-taskbar-styler-fork.wh.cpp` | Windows 11 Taskbar Styler 포크 (v2.17-26200.9711, Dock 테마 수정 + 유리 외곽선). 원본은 m417z, GPL-3.0 |
| `mods/local@battery-island3.wh.cpp` | Battery Island (v0.11.23) — 미디어 · Lock 키 · 배터리 · 오디오 섹션을 가진 플레이트 위젯 |
| `settings/*.json` | 두 모드의 Windhawk 설정값 스냅샷 (레지스트리에서 추출) |
| `Install-WindhawkMods.ps1` | 모드 컴파일 → 설치 → 설정 적용 |
| `Export-ModSettings.ps1` | 현재 PC의 설정을 `settings/*.json`으로 다시 추출 |
| `BatteryTray/` | 아일랜드에 배터리 값을 공급하는 상주 수집기(C# 소스) + 설치 스크립트 |

## 다른 PC에 설치

준비물: [Windhawk](https://windhawk.net/) 설치(기본 경로), BatteryTray까지 쓰려면 .NET 9 SDK.

**관리자 PowerShell**에서:

```powershell
cd <repo>\windhawk
powershell -ExecutionPolicy Bypass -File .\Install-WindhawkMods.ps1 -RestartWindhawk
powershell -ExecutionPolicy Bypass -File .\BatteryTray\Install-BatteryTray.ps1
```

- 첫 줄: 두 모드를 Windhawk 번들 clang으로 빌드해 설치하고, 설정을 그대로 넣고, 원본 `windows-11-taskbar-styler`가
  있으면 비활성화한 뒤 Windhawk를 재시작한다(태스크바가 한 번 깜빡임).
- 둘째 줄: BatteryTray를 `C:\ProgramData\BatteryTray\app`에 게시하고 로그온 예약 작업 `BatteryTray`를 등록·시작한다.
  Razer 무선 마우스 / Sony INZONE Buds / AirPods가 없으면 생략해도 된다 — 미디어 · Lock · 오디오 섹션은 BatteryTray와 무관하고, 배터리 섹션만 값을 받지 못한다.
  - 마우스(`MOUSE`): 이름에 Viper 또는 DeathAdder가 들어간 Razer 기기. DeathAdder V3 Pro처럼 배터리 리포트가
    마우스 컬렉션(MI_00)에 있어 읽기 권한으로 열리지 않는 기기는 쓰기 전용 핸들로 feature report를 주고받는다.
  - 이어폰(`BUDSL`/`BUDSR`): INZONE Buds 동글, 또는 페어링된 AirPods. AirPods는 블루투스 연결 여부를 따르고,
    좌우 배터리(10% 단위)는 AirPods가 내보내는 Apple BLE 광고(proximity pairing)에서 읽는다.
    둘 다 있으면 연결된 쪽이 표시된다.

### 태스크바 막대(독) 길이

막대 길이는 테마 상수 `DockMargin`(막대 좌우의 빈 폭)으로 정해진다: **막대 = 화면 폭 − 2 × DockMargin**.
원본 PC는 3440 폭에 450(막대 2540)이다. 설치 스크립트는 **주 모니터 폭에 비례해 자동 환산**해서
`styleConstants`에 `DockMargin=<값>`을 추가한다(모드 소스는 건드리지 않음).

| 주 모니터 폭 | DockMargin | 막대 길이 |
|---|---|---|
| 3440 (원본) | 450 | 2540 |
| 2560 (QHD 16:9) | 335 | 1890 |
| 1920 | 251 | 1418 |

직접 정하려면 `-DockMargin`을 준다. 설정만 다시 넣으므로 빌드 없이 바로 반영된다:

```powershell
powershell -ExecutionPolicy Bypass -File .\Install-WindhawkMods.ps1 -Mod local@windows-11-taskbar-styler-fork -SettingsOnly -DockMargin 300
```

아이콘이 많아 막대가 좁으면 값을 줄이고(막대가 길어짐), 휑하면 늘린다. Windhawk UI의 모드 설정 →
Style constants에서 `DockMargin=...` 줄을 고쳐도 같다.

### 아일랜드 위치

원본 설정은 특정 모니터(EDID `DEF2700`)의 우하단 8px 여백에 고정이다. 그 모니터가 없는 PC에서는 주 모니터
우하단에 뜬다. 드래그해서 옮기면 그 자리가 저장된다(가장자리 24px 안에서는 8px 여백으로 스냅).
원본 PC의 드래그 위치까지 복원하려면(같은 PC 재설치용) `-IncludeLocalStorage`.

## 원본 PC에서 설정을 바꾼 뒤

```powershell
powershell -ExecutionPolicy Bypass -File .\Export-ModSettings.ps1
```

`settings/*.json`이 갱신되므로 커밋하면 된다. 모드 소스를 고쳤으면
`C:\ProgramData\Windhawk\ModsSource\local@<id>.wh.cpp`를 `mods/`로 복사한다.

## 참고

- 스크립트는 Windows PowerShell 5.1용이며 ASCII로만 작성돼 있다(BOM 없는 한글은 깨짐).
- `-BuildOnly`는 컴파일만 해 본다(관리자 불필요, 시스템 변경 없음).
- 이 묶음에 **포함되지 않은** 것: 셸 전체 톤을 맞추는 다른 모드들(시작 메뉴 / 알림 센터 styler 설정,
  `taskbar-dock-animation-fork`, `taskbar-clock-customization`, `taskbar-start-button-colorizer` 등)과
  Rainmeter 스킨. 태스크바 막대 자체의 모양과 아일랜드는 위 두 모드만으로 재현된다.
- 스타일러 포크는 Windows 11 26200.9711 이후의 태스크바 XAML 구조에 맞춰져 있다(이전 빌드용 규칙도 남아 있음).
- 아일랜드는 `C:\ProgramData\BatteryTray\island3.log`에 로그를 쓴다.
