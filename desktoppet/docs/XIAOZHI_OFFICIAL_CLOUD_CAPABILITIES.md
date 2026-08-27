# XiaoZhi official cloud capability review

Reviewed: 2026-08-27

Scope: only the current `78/xiaozhi-esp32` main branch, its protocol documents, and the xiaozhi.me workflow described by that official repository. Third-party servers and undocumented xiaozhi.me endpoints are deliberately excluded.

| Feature | Status | Evidence and implementation consequence |
| --- | --- | --- |
| Official Cloud Connection | Supported | The official OTA URL returns a `websocket` object, and the official client opens that URL using the returned token. |
| Desktop Device Activation | Unconfirmed | Activation v1/v2 is implemented for ESP devices. The official source does not state that an arbitrary Windows installation is accepted as a device. The desktop client implements the exact v1 request shape but does not claim cloud acceptance. |
| Persistent Device Binding | Unconfirmed | The firmware persists a UUID and uses a physical MAC as `Device-Id`; xiaozhi.me binds that identity. Desktop acceptance remains undocumented. The app persists an installation UUID and a locally administered MAC-format ID. |
| WebSocket Authentication | Supported | `Authorization`, `Protocol-Version`, `Device-Id`, and `Client-Id` are set by the official WebSocket client. |
| Voice Input | Supported | Device-to-cloud Opus frames after `listen/start` are part of the official protocol. Physical microphone access remains opt-in in this app. |
| TTS Output | Supported | Cloud-to-device Opus frames and TTS lifecycle events are part of the official protocol. Physical speaker output remains opt-in and is disabled by default. |
| Runtime Text Input | Unsupported | The only documented device `listen.text` field is `state=detect` wake-word metadata. No general user-message text method is present in the official protocol. |
| Runtime Persona Injection | Unsupported | No system-prompt/persona field or message is present in the official WebSocket messages or current client source. The app never invents one. |
| Runtime Context Injection | Unsupported | No documented runtime context channel exists in the official client protocol. Local context is built but not transmitted. |
| Agent Persona Configuration API | Unconfirmed | The official repository directs users to the xiaozhi.me console, but exposes no documented external configuration API. No private endpoint is used. |
| MCP | Supported | MCP is an official JSON-RPC channel where the cloud backend is the client and the device exposes tools. It is not documented as a device-to-cloud persona/context injection mechanism. |
| Conversation Memory | Unconfirmed | No official device protocol defines cloud conversation-memory ownership or mutation. Desktop Pet therefore owns local character and conversation memory. |

## Verified bootstrap and activation flow

1. POST the board/system-information JSON to `https://api.tenclass.net/xiaozhi/ota/`.
2. Send `Activation-Version`, `Device-Id`, `Client-Id`, `User-Agent`, `Accept-Language`, and `Content-Type` headers.
3. Parse `activation.message`, `activation.code`, `activation.challenge`, `activation.timeout_ms`, plus the `websocket` settings returned by OTA.
4. For activation version 1, POST `{}` to the OTA URL's `activate` child. HTTP 202 means pending and HTTP 200 means activated.
5. Activation version 2 is tied to an ESP efuse serial number and HMAC key. Desktop Pet does not emulate or bypass that hardware proof.
6. Connect only to the WebSocket URL and token returned by the official OTA response; send the four official handshake headers and protocol hello.

## Persona boundary

`CharacterProfile -> CharacterContextBuilder -> IXiaoZhiPersonaBridge`

The current official bridge reports `PersonaSyncSupported = false` and does not send the generated context. Character profile, relationship state, and memories remain functional locally and are ready for a future documented bridge.

## Primary official sources

- https://github.com/78/xiaozhi-esp32
- https://github.com/78/xiaozhi-esp32/blob/main/docs/websocket.md
- https://github.com/78/xiaozhi-esp32/blob/main/docs/mcp-protocol.md
- https://github.com/78/xiaozhi-esp32/blob/main/docs/mcp-usage.md
- https://github.com/78/xiaozhi-esp32/blob/main/main/ota.cc
- https://github.com/78/xiaozhi-esp32/blob/main/main/application.cc
- https://github.com/78/xiaozhi-esp32/blob/main/main/protocols/websocket_protocol.cc
- https://github.com/78/xiaozhi-esp32/blob/main/main/boards/common/board.cc
- https://github.com/78/xiaozhi-esp32/blob/main/main/Kconfig.projbuild
