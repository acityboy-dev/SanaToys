# US88Control

LIAN LI 8.8" Universal Screen(US88)을 Windows 디스플레이로 등록하지 않고
일반 USB 주변장치로 직접 제어하는 경량 프로그램.

최종 데이터 흐름:

```
실제 모니터 / VDD 가상 모니터
  -> GPU 화면 캡처 (DXGI Desktop Duplication / Windows.Graphics.Capture)
  -> 사용자 지정 영역 Crop + Scale
  -> US88 USB 프로토콜 (WinUSB)
  -> US88 화면 출력
```

목표: **L-Connect 3 없이 완전 동작**, US88은 Windows 모니터로 등록되지 않음.
US88 USB 연결이 끊겨도 Windows 모니터 배열/창 위치는 전혀 영향받지 않음.

## 현재 진행 상태

| 단계 | 상태 |
| --- | --- |
| 환경 조사 | 완료 |
| 프로젝트 골격 | 완료 |
| CaptureAssistant (passive) | 완료 |
| analyze_capture / decode_headers (offline) | 완료 |
| 공개 프로토콜 조사 | 완료 |
| 패널 enumeration 복구 | 완료 — `1CBE:A088` peripheral 모드, WinUSB |
| 캡처 도구 설치 + 재부팅 | 완료 |
| Trofeo 참고 캡처 | **불필요로 판정** (프로토콜 무관함이 확인됨) |
| **US88 정상 통신 캡처** | **완료** — 225.6초, 패널 명령 2,104건 |
| **US88 프로토콜 분석/검증** | **완료** → [docs/US88_PROTOCOL.md](docs/US88_PROTOCOL.md) |
| US88.Core (WinUSB + 프로토콜) | 구현 완료 |
| **US88TestSender 실장치 검증** | **완료** — 초기화 재현 + 727프레임 전송, 오류 0 |
| 설정 변경 명령 캡처/분석 | 완료 — `0x0D` Rotate(0~3), 오프라인 시계 제어 확인 |
| 화면 캡처 파이프라인 | 완료 — GDI + DXGI, 자동 폴백 |
| LED 링 모듈 | **완료** — 정적/레인보우/웨이브/브리딩/Ambient, 실장치 검증 |
| WPF 앱 | 완료 — 트레이 상주, 설정 저장, 자동 재연결, 영역 드래그 선택 |
| **L-Connect 의존성 제거** | **완료** — 서비스 Disabled, 부팅부터 우리 앱만으로 동작 확인 |
| 회전 모델 | 확정 — `0x0D` 는 비트 필드(bit0=90, bit1=180), 이미지엔 bit1만 적용 |
| 오프라인 시계 | 동작 확인 — 전원 사이클 시 표시, 방향은 `0x0D` 전체 값을 따름 |
| DXGI Desktop Duplication | 완료 — 보안 데스크톱(UAC·잠금 화면) 복구 포함 |
| LED 링 실패 분포 분석 | 완료 — 전송률 가설 기각, 재연결 백오프 적용 → docs §4.6 |

프로토콜은 우리 캡처로 검증되었습니다. 주요 확정 사항:

- endpoint `0x01` OUT / `0x81` IN, BULK, mps 512, 단일 interface, WinUSB
- 512바이트 DES-CBC 헤더 (키=IV=`slv3tuzx`), 센티널 `A1 1A` — 2104/2104 검증
- 해상도 **480 × 1920**, JPEG/PNG
- 응답이 요청 opcode를 에코 — 2104/2104
- chunking 없음, 프레임 전체가 단일 bulk write (최대 203,264 B 관측)
- 재연결 초기화 시퀀스 = 최초 연결과 동일
- vendor control transfer 0건

## 실장치 검증 결과 (2026-08-18)

L-Connect 3 를 완전히 정지시킨 상태에서 우리 프로그램만으로 패널을 구동했습니다.

- 초기화 시퀀스 6개 명령 전부 성공, opcode 에코 일치, 펌웨어 `lianli88_0001_0023`
- 480×1920 JPEG 전송 → 패널에 정확히 표시. **회전/반전 보정 불필요**
- 1 → 5 → 10 → 20 → 30 fps 단계별 성공. 총 727프레임, **오류 0**
- **버퍼 레벨이 한 번도 0을 넘지 않음** — 장치가 이 부하에서 전혀 밀리지 않음
- 목표 fps 미달(30 요청 → 21 실측)은 장치가 아니라 Windows `Thread.Sleep`
  해상도(약 15.6 ms) 문제. 최종 앱에서는 다른 페이싱 방식을 써야 함

새로 발견한 사실: 패널은 **응답 512 B 뒤에 zero-length packet** 을 보냅니다.
0바이트 읽기를 오류로 보면 안 되고, 장치를 열 때 IN 파이프를 비워야 합니다.
캡처(URB 단위 기록)로는 알 수 없었던 부분입니다. → docs 2.8

## US88TestSender 사용법

**주의: WinUSB 접근은 배타적입니다. L-Connect 3 를 먼저 종료해야 합니다.**

단계 순서를 반드시 지킬 것:

```
US88TestSender.exe probe      # 전송 없음. 탐색/상태만
US88TestSender.exe init       # 초기화 시퀀스만
US88TestSender.exe frame1     # 정지 이미지 1프레임
US88TestSender.exe fps 1      # 1 fps
US88TestSender.exe fps 5      # 5 fps
US88TestSender.exe fps 30     # 단계적 증가
```

각 단계는 확인 프롬프트를 띄우고, 단계 종료 후 장치 상태를 되읽어 보고합니다.

내장 안전장치: 전송 타임아웃, 응답 검증(opcode 에코 + `0xC8`),
연속 오류 3회 시 자동 전송 중단, 버퍼 레벨 기반 흐름 제어(레벨 2 이하에서만 push),
FPS 상한 30(관측된 최대값), 명시적 reconnect.

`Reboot`(`0x0B`) 와 `SwitchToDesktop`(`0x96`) 는 **구현되어 있지 않습니다.**

## 구조

```
src/US88.Core/          WinUSB 접근 + 프로토콜 (WPF 앱이 재사용)
src/US88TestSender/     단계별 전송 테스트 콘솔
tools/                  passive 캡처 및 오프라인 분석 (Python)
docs/                   프로토콜 문서
captures/               캡처 파일 (민감 — 공유 주의)
```

## 확인된 사실 (CONFIRMED)

Windows PnP 조회 + 공개 구현 소스 직접 확인. 장치로 아무 것도 전송하지 않았습니다.

### 이 제품은 USB 장치 하나가 아닙니다

프로젝트 초기 전제("US88 = `0416:8050`")는 **틀렸습니다.**
`0416:8050` 은 LED 링 MCU이고 화면 패널은 별개의 장치입니다.

| 역할 | VID:PID | FriendlyName | Class | 이 PC의 상태 |
| --- | --- | --- | --- | --- |
| LED 링 MCU | `0416:8050` | `8.8" LED-1.0` | `USBDevice` (WinUSB) | 연결됨 |
| **패널 (peripheral 모드)** | `1CBE:A088` | `8.8" Universal Screen-1.5` | `USBDevice` (WinUSB) | **연결됨 — 제어 대상** |
| 패널 (desktop 모드) | `1A86:AD21` | 자식 = `LIANLI USB Secondary Display-60hz` | **`Display`** | 없음 (올바른 상태) |

패널은 `Service = WINUSB`, `MI_xx` 자식 없음(단일 interface)으로 확인되었습니다.
→ **Zadig/libusb 없이 Microsoft WinUSB API로 직접 통신 가능합니다.**
이 유닛은 리비전 **1.5** 이므로 공개 프로토콜의 교차검증이 필요합니다.

`1CBE:A088` 과 `1A86:AD21` 의 시리얼이 동일(`2A12F9E524DAC702`)합니다.
→ 같은 물리 패널의 두 가지 동작 모드입니다.

### 원래 문제의 원인이 밝혀졌습니다

"USB가 끊기면 Windows가 모니터 배열을 재계산한다"는 증상은 패널이
**desktop 모드**로 동작했기 때문입니다. 그 모드에서는 자식 장치가
`Class = Display` 로 등록되는 **진짜 Windows 보조 모니터**입니다.

해결책: 패널을 `1CBE:A088` **peripheral 모드**로 두고 USB로 직접 이미지를
전송합니다. 이 모드는 `USBDevice` 이므로 Windows 디스플레이 구성에 전혀
참여하지 않습니다.

### 패널 프로토콜 — 우리 캡처로 검증됨

근거: `captures/us88/us88_USBPcap3.pcap` (패널 명령 2,104건).
재현: `python tools/decode_headers.py captures/us88/us88_USBPcap3.pcap --verify`

| 항목 | 값 | 검증 |
| --- | --- | --- |
| 해상도 | **480 × 1920** (세로) | 추출한 프레임의 PNG IHDR / JPEG SOF |
| 이미지 포맷 | JPEG(YCbCr) 배경 + PNG(RGBA) 오버레이 | 추출해 직접 열어 확인 |
| 명령 헤더 | 고정 512 B, DES-CBC + PKCS7 | 2104/2104 복호화 성공 |
| DES 키 = IV | ASCII `slv3tuzx` | 패딩 검증 통과 |
| 센티널 | `[510]=0xA1`, `[511]=0x1A` | 2104/2104 |
| 타임스탬프 | `plain[4:8]` **LE** u32 ms, 단조 증가 | 벽시계 대비 비율 1.0000 |
| payload 크기 | `plain[8:12]` **BE** u32 | 235/235 일치 |
| 프레임 전송 | 단일 bulk write, **chunking 없음** | 최대 203,264 B 관측 |
| 응답 | 512 B 평문, `resp[0]` = 요청 opcode 에코 | 2104/2104 |
| 흐름 제어 | `resp[8]` = 버퍼 레벨. 최대 4, 레벨 4에서 push 0건 | 폴링 간격 중앙값 68.8 ms |
| 최대 frame rate | **30** (관측된 최대 선언값) | `0x0F` 파라미터 30, 24 |
| 초기화 시퀀스 | 최초 연결과 재연결이 **동일** | 양쪽 모두 캡처 |
| vendor control transfer | **0건** — 전부 BULK | control 10건 모두 표준 요청 |

헤더에 단조 증가 타임스탬프가 있어 **캡처한 헤더의 replay는 동작하지 않습니다.**
헤더는 매번 생성해야 합니다.

정지 화면에서는 배경을 재전송하지 않습니다 — 패널이 배경을 유지하고, 정상
프로그램은 투명 오버레이만 1 Hz로 갱신합니다. 우리는 매 프레임 배경을
갱신하므로 부하 특성은 L-Connect 의 영상 재생 모드에 가깝습니다.

전체 분석과 CONFIRMED/LIKELY/UNKNOWN 구분: [docs/US88_PROTOCOL.md](docs/US88_PROTOCOL.md)

## USB 안전 규칙 (프로젝트 전체에 적용)

장치 보호가 기능 구현보다 우선합니다.

**금지:**

- command fuzzing / brute force
- 임의 control transfer, 임의 endpoint 탐색 송신
- 알려지지 않은 command 실행
- firmware update / bootloader / EEPROM / flash 쓰기
- 영구 설정 변경, 추측한 reset command 실행
- **정상 프로그램에서 관찰되지 않은 명령의 실행**

**구조적 격리:**

- `capture_assistant.py` 는 **PASSIVE CAPTURE 전용**입니다.
  USB 송신 기능을 절대 추가하지 않습니다. 이 파일이 하는 유일한 장치 관련
  동작은 Windows PnP 목록 조회(`CM_Get_Device_ID_ListW`)이며, 이는 OS
  구성 관리자에 대한 질의로 장치 I/O가 아닙니다.
- 실제 USB 송신은 별도 프로그램 `US88TestSender` 로만 수행합니다.
- 프로토콜의 빈 부분을 추측해서 실제 장치에 시험하지 않습니다.
  안전하게 확인할 수 없으면 진행을 중단하고 보고합니다.

**송신 테스트 순서 (프로토콜 확정 후):**

1 프레임 정지 이미지 → 상태 확인 → 1 FPS → 확인 → 5 FPS → 확인 →
정상 L-Connect 범위 내에서 단계적 증가. 무제한 최대 속도 전송 금지.

## 사용법

```bash
D:\US88Control\tools\CaptureAssistant.cmd check
```

환경만 확인하고 아무 것도 캡처하지 않습니다. 그 다음:

```bash
D:\US88Control\tools\CaptureAssistant.cmd trofeo
```

```bash
D:\US88Control\tools\CaptureAssistant.cmd us88
```

두 모드 모두 **캡처를 먼저 시작한 뒤에** 장치 연결을 요청하고, 데이터가 확보되면
**즉시 저장하고 분리를 요청**합니다. 분석은 장치를 분리한 뒤 오프라인으로만
수행합니다. Trofeo는 화면 상태가 좋지 않으므로 연결 시간을 최소화합니다.
