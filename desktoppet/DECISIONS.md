# Engineering decisions

- The pet surface uses a native Win32 window and DirectComposition/Direct2D. A normal WinUI 3 XAML window cannot preserve fully transparent client pixels, so WinUI remains available for later settings UI only.
- Drag, spring and inertia share a fixed 120 Hz simulation. Breathing is a global transform, while drag squash/stretch is a radial body-region deformation field rendered as a GPU tile mesh; pixels outside the local radius are unchanged.
- Full expression PNGs are preloaded; no blinking state, blink timer, or blink assets are used.
- Audio capture and playback are disabled by default. Physical output devices are never opened unless `allowPhysicalOutputDevice` is explicitly enabled by the user.
- NAudio 3.0.1 provides the maintained Windows WASAPI device layer (MIT). Concentus 2.2.2 provides a portable managed Opus codec compatible with XiaoZhi raw Opus packets; no Ogg container is used.
- XiaoZhi uses only the official OTA bootstrap and the WebSocket settings returned by it. Persistent installation identity mirrors the official MAC-format Device-Id plus UUID Client-Id. No API-key assumption, private xiaozhi.me endpoint, or protocol extension is used.
- The official protocol exposes no runtime Persona/context or general text-message method. The app-owned Profile, SQLite memory, and ContextBuilder therefore remain independent behind an unsupported persona bridge.
- Microsoft.Data.Sqlite 9.0.19 provides the local WAL-backed character memory store. Profile text remains a small atomic JSON file so it is directly editable and easy to recover.
- Expression bodies are not pixel-identical. Measured lower-body alpha-centroid offsets plus a short GPU crossfade remove the abrupt positional pop without reintroducing face crops or blink dependencies.
- Logs and persistent window state live under LocalAppData so a self-contained release remains writable when installed under a protected directory.
- Build and publish are both self-contained. Keeping the runtime model identical prevents a later framework-dependent build from combining its runtimeconfig with stale self-contained host files in `bin`.
