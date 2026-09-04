# StackChan

SanaToys에서 M5Stack StackChan의 공식 DANCE 앱 BLE 서비스를 제어하는 모듈입니다.

- BLE 검색, 연결, 연결 해제 및 연결 손실 표시
- 머리 좌우/상하 각도와 속도 제어
- 기본 표정 여섯 종류와 좌우 RGB 제어
- 공식 펌웨어의 `AA 55 C3 01` MTU 분할 프레임 지원

StackChan에서 DANCE 앱을 연 뒤 사용합니다. AI-Agent 제어, 펌웨어 설치 및 진단용 펌웨어는 이 모듈의 범위에 포함하지 않습니다.

## USB 인터넷 공유 스크립트

관리자 PowerShell에서 `Scripts\PC-인터넷-공유.ps1`을 실행합니다. 다른 PC에서는 `-InternetAdapter`에 실제 인터넷 연결 어댑터 이름을 지정해야 합니다.

```powershell
.\Scripts\PC-인터넷-공유.ps1 -Action Status -InternetAdapter "이더넷"
.\Scripts\PC-인터넷-공유.ps1 -Action Enable -InternetAdapter "이더넷"
.\Scripts\PC-인터넷-공유.ps1 -Action Disable -InternetAdapter "이더넷"
```

이 기능은 USB 네트워크 시험 펌웨어가 설치된 StackChan에서만 동작합니다. 실행 중 생성되는 `pc-sharing-state.json`은 해당 스크립트가 만든 공유 설정만 안전하게 해제하기 위한 기록입니다.

## USB 브리지 · AI Agent 입출력을 PC로 (05 카드)

USB만 연결하면 AI Agent(xiaozhi) 대화는 서버와 그대로 이어지면서, **음성 출력은 PC 스피커**, **입력은 PC 타이핑(또는 PC 마이크)**으로 바뀝니다. 같은 Wi-Fi가 필요하지 않고, 기기의 인터넷은 기존 방식(Wi-Fi 또는 usb.3의 USB 인터넷 공유)을 그대로 씁니다.

- **링크**: ESP32-S3 기본 USB 포트(USB Serial/JTAG, VID 303A PID 1001 → COMx)를 921600 bps로 엽니다. DTR/RTS를 올리면 칩이 리셋되므로 둘 다 내린 채 엽니다. PC는 1초마다 하트비트를 보내고, 기기는 3초간 하트비트가 없으면 자체 마이크·스피커로 복귀합니다.
- **프레임**: `A5 5A | type | len(u16 LE) | payload | xor8`. 기기→PC: `0x01` 서버 음성(Opus, `u32 sampleRate | u16 frameMs | opus`), `0x02` tts/stt/llm JSON, `0x03` 상태, `0x04` hello. PC→기기: `0x80` 하트비트, `0x81` Opus 입력(16 kHz/60 ms), `0x82` 명령 `{"cmd":"listen|stop|toggle|abort|text","text":…}`.
- **출력**: 서버 Opus를 Concentus로 디코딩해 NAudio로 재생합니다. 기기 스피커에는 들어가지 않습니다.
- **입력**: 타이핑한 글을 Windows 음성 합성(한국어 음성 우선)으로 16 kHz PCM을 만들고 Opus로 인코딩해, `listen`(수동 듣기) → 프레임 전송 → `stop` 순서로 마이크 입력처럼 보냅니다. 어떤 서버든 동작합니다. "텍스트로 직접 전송" 옵션은 `text` 명령으로 서버에 텍스트를 넘기는데, 서버가 이를 질의로 처리해 주는 경우에만 답이 옵니다. "PC 마이크"는 PC 마이크 음성을 그대로 보냅니다.
- 대화 상자에는 서버가 보내 준 stt(내 말)와 tts 문장(StackChan 답)이 표시됩니다.

### 펌웨어 패치 (firmware-patches/)

`firmware-patches/0001-feat-firmware-USB-PC-audio-bridge-for-the-AI-agent.patch`는 공식 `m5stack/StackChan` main(1.5.1, 커밋 `1b57655`) 위에 만든 커밋입니다. 작업 클론은 `D:/repo/StackChan` 브랜치 `pc-bridge`(push 차단됨)입니다. usb.3 펌웨어가 있는 PC에서는 그 저장소에 `git am --3way`로 합칩니다.

패치 내용:

- `main/hal/pc_bridge/pc_bridge.{h,cc}`: 프레임 파서/송신, 하트비트 타임아웃, 활성 상태.
- `main/hal/pc_bridge/pc_bridge_link.cc`: USB Serial/JTAG 전송. **usb.3처럼 TinyUSB가 USB PHY를 쓰는 빌드에서는 이 파일만 TinyUSB CDC 구현으로 바꾸면 됩니다**(open/read/write 세 함수).
- `main/CMakeLists.txt`: `esp_driver_usb_serial_jtag` 의존성 추가.
- `patches/xiaozhi-esp32.patch`(application.cc): 브리지 활성 시 서버 Opus를 스피커 대신 PC로 전달, 기기 마이크 패킷 폐기, PC Opus를 `SendAudio`로 서버에 전송, PC 명령 처리(listen/stop/toggle/abort/text→`WakeWordInvoke`), tts/stt/llm JSON과 상태를 PC로 미러링.

이 PC에는 ESP-IDF가 없어 컴파일 확인은 하지 못했습니다. 다른 PC에서 `python fetch_repos.py` 후 `idf.py build`로 확인해야 합니다. 주의: `fetch_repos.py`가 xiaozhi 패치를 적용하지 못하면 `patches/xiaozhi-esp32.patch`의 줄바꿈이 CRLF로 체크아웃된 경우이므로 LF로 바꿔 다시 적용합니다.

### 빌드된 펌웨어 (firmware-patches/stack-chan-1.5.1-pcbridge-app.bin)

2026-09-04 이 PC(ESP-IDF v5.5.4, `D:\tools\esp-idf-v5.5.4`)에서 위 패치를 적용해 빌드한 앱 파티션 이미지입니다. 기기에 올려 동작을 확인했습니다. 앱 파티션(0x20000)만 쓰므로 NVS·에셋은 유지됩니다. 플래시 전에 SanaToys의 USB 브리지 자동 사용을 꺼서 COM 포트를 비워야 합니다.

```bash
python -m esptool --chip esp32s3 -p COM5 -b 460800 write_flash 0x20000 stack-chan-1.5.1-pcbridge-app.bin
```

빌드는 ESP-IDF PowerShell에서 `idf.py build`, 플래시는 `idf.py -p COM5 app-flash` 입니다. `export.bat`는 Git Bash에서 실행되지 않으므로 PowerShell의 `export.ps1`을 사용합니다.
