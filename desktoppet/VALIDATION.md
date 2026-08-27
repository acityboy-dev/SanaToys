# Validation report — 2026-08-27

## Passed

- Release build: 0 warnings, 0 errors
- Core test executable: PASS
- Native DirectComposition window starts and exits cleanly
- Startup fade-in and 280ms shutdown fade-out path exercised
- 5x scale test recreated the GPU renderer successfully and exited cleanly
- Win32 hit-test probe: transparent padding returned `HTTRANSPARENT (-1)`; character center returned `HTCLIENT (1)`
- 12-second localized-deformation observation: 0.016 CPU seconds over an 8-second sample, 185.6 MB working set, +0.1 MB working-set change, exit code 0
- Self-contained Windows x64 publish completed
- Release expression assets contain only `normal`, `happy`, `shame`, `pout`, `cry`; no blink frames
- Default capture/playback policy rejects microphone and physical speaker use
- Local deformation field tests: pivot fixed, near pixels deform, distant body unchanged, inverse hit-test roundtrip
- Automated localized-deformation DirectComposition run: exit code 0, clean disposal
- Automated settings-window run: Character UI and SQLite snapshot path opened, exit code 0, clean disposal
- Character Profile JSON roundtrip and SQLite interaction/user-profile/conversation-summary integration: PASS
- Official XiaoZhi OTA request headers, response parsing, activation HTTP 202 mapping, and unsupported Persona/context no-send bridge: PASS

Release apphost SHA-256:

`A52A5F0D914B833D11CEF7C1DFAD17B9A6926CDC829D5037B074E8427F02C9AE`

Release application DLL SHA-256:

`C1953EB7816231514378F2FEF4B4F3626C52A762A13339CA78F2A7E7F8959065`

## External validation still required

- The workstation was locked during the final run, so human visual judgment of breathing strength, expression crossfade, drag feel, and per-monitor DPI transitions could not be performed in this session.
- Live official XiaoZhi cloud activation was not attempted automatically. The official source does not confirm that a Windows-generated persistent identity is accepted; the user-triggered OTA/activation UI and deterministic HTTP tests are complete.
- No physical speaker was opened or tested. No microphone was opened or tested.

The existing desktop pet installation was not overwritten or removed.
