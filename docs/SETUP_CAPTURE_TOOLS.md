# 캡처 도구 설치 안내 (사용자가 직접 수행)

CaptureAssistant는 준비 완료 상태이지만, USB 버스 캡처 드라이버가 없어서
아직 실행할 수 없습니다. 아래 한 번의 설치로 두 도구가 모두 준비됩니다.

## 왜 필요한가

US88은 **WinUSB** 드라이버로 동작합니다 (`USB\MS_COMP_WINUSB`, vendor class 0xFF).
WinUSB 장치는 한 프로세스가 배타적으로 점유하므로, L-Connect 3가 US88과
주고받는 통신을 다른 프로그램이 옆에서 읽을 수 없습니다.
따라서 **커널 레벨 버스 스니퍼(USBPcap)** 가 반드시 필요합니다.

USBPcap은 관찰 전용 필터 드라이버입니다. 장치로 아무 것도 전송하지 않습니다.

## 설치 방법 (권장: Wireshark 설치 시 USBPcap 동시 설치)

Wireshark 공식 Windows 설치 프로그램에는 USBPcap이 **선택 구성요소로 포함**되어
있습니다. 따라서 설치 프로그램 하나만 실행하면 됩니다.

1. 다운로드: <https://www.wireshark.org/download.html>
   - Windows x64 Installer (`Wireshark-x.x.x-x64.exe`)
2. 설치 프로그램을 **관리자 권한으로** 실행합니다.
3. 구성요소 선택 화면에서 아래를 반드시 확인합니다.
   - `TShark` **체크** (오프라인 분석에 사용)
4. 설치 중 나타나는 추가 드라이버 화면에서
   - `Install Npcap` — 체크 (네트워크용, 기본값 유지)
   - **`Install USBPcap`** — **반드시 체크** ← 이것이 핵심입니다
     - 기본값은 체크 해제이므로 직접 켜야 합니다.
5. 설치 완료 후 **반드시 재부팅**합니다.
   - USBPcap은 커널 필터 드라이버이므로 재부팅 전에는 루트 허브에 정상적으로
     붙지 않고, 붙어도 캡처가 비정상 동작할 수 있습니다.

### 설치 확인

재부팅 후 아무 터미널에서:

```bash
D:\US88Control\tools\CaptureAssistant.cmd check
```

다음처럼 표시되면 준비 완료입니다.

```
USBPcap ................... OK   C:\Program Files\USBPcap\USBPcapCMD.exe
Wireshark/tshark .......... OK   C:\Program Files\Wireshark\tshark.exe
관리자 권한 .................... OK
USB 루트 허브 ................. OK   N개 발견
```

`USB 루트 허브 ... 0개` 로 나오면 재부팅이 누락되었거나 USBPcap 구성요소가
설치되지 않은 경우입니다.

## 대안: USBPcap 단독 설치

Wireshark를 설치하고 싶지 않다면 USBPcap만 설치할 수 있습니다.
단, 이 경우 tshark가 없어 오프라인 분석은 Python 파서로만 수행합니다.

- <https://desowin.org/usbpcap/> → `USBPcapSetup-x.x.x.exe`
- 관리자 권한 설치 후 재부팅

## 개인정보 관련 주의

USBPcap은 지정한 **USB 루트 허브 전체**를 캡처합니다.
같은 루트 허브에 USB 키보드가 연결되어 있으면 **키 입력이 pcap에 기록됩니다.**

CaptureAssistant는 이를 완화하기 위해:

- 캡처 시작 전 경고를 표시합니다.
- 캡처 종료 시 대상 장치 트래픽이 없는 pcap 파일을 자동 삭제합니다
  (`--keep-all` 로 비활성화 가능).
- 특정 허브만 캡처하는 `--hubs USBPcap1 USBPcap3` 옵션을 제공합니다.

캡처 중에는 타이핑을 하지 마시고, `captures/` 폴더는 외부에 공유하지 마세요.

## 설치가 완료되면

알려주시면 바로 다음 단계로 진행합니다.

1. `CaptureAssistant.cmd trofeo` — Trofeo Vision 참고 캡처 (연결 시간 최소화)
2. `CaptureAssistant.cmd us88` — L-Connect 3 ↔ US88 정상 통신 캡처
