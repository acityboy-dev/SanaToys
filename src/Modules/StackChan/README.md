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
