# Weave architecture

Weave links an Android phone and a Windows PC over the local network: shared clipboard, notifications, Focus/DND sync, power and media control, file transfer, screenshots and phone-based PC unlock. No cloud, no accounts.

## Repository layout

```
android/                 Kotlin + Jetpack Compose app
  app/                   UI, foreground service, feature modules
  protocol/              pure-Kotlin protocol model (JVM unit tests)
windows/                 .NET 10 solution
  src/Weave.Core/        protocol, transport, pairing, crypto (no UI)
  src/Weave.App/         WPF tray app
  src/Weave.ShellExt/    Explorer "Send to phone" command
  tests/Weave.Core.Tests xUnit
  packaging/             MSIX manifest and scripts, portable build
credential-provider/     C++ COM DLL (ICredentialProvider) for unlock
docs/                    PROTOCOL.md, ARCHITECTURE.md, protocol test vectors
tools/                   developer scripts (env, adb helpers)
```

## Topology

```
 Phone (client)                                   PC (server)
 ┌──────────────────────┐   mDNS _weave._tcp     ┌──────────────────────┐
 │ WeaveService (FGS)   │ <───────────────────── │ Kestrel WSS :47800   │
 │  ├ Transport (OkHttp)│ ══ WSS + mutual TLS ══> │  ├ Session per phone │
 │  ├ Features          │    pinned SHA-256      │  ├ Features          │
 │  └ Shizuku (optional)│                        │  └ Tray / toasts     │
 └──────────────────────┘                        └──────────┬───────────┘
                                                            │ named pipe
                                                 ┌──────────▼───────────┐
                                                 │ Credential Provider  │
                                                 └──────────────────────┘
```

* The PC listens and the phone connects. The PC is advertised over mDNS. For Tailscale or other routed networks, the user enters the PC address by hand.
* One PC can hold sessions with several phones, and one phone can be paired with several PCs.
* The transport reconnects with exponential backoff (1 s → 30 s), and also reconnects straight away on network-change callbacks.

## Security model

* Every device has its own ECDSA P-256 identity key and self-signed certificate. On Android the key lives in AndroidKeyStore and cannot be exported. On Windows it is protected with DPAPI (CurrentUser).
* **Pairing** is done once per device pair. The PC shows a QR code holding its address(es), port, certificate SHA-256 and a 128-bit one-time secret valid for 5 minutes. The phone connects, checks the PC fingerprint, and proves it knows the secret with HMAC over both fingerprints. Each side then stores the other's fingerprint.
* After pairing, every connection is mutual TLS. A peer whose fingerprint is not pinned is rejected during the handshake.
* The unlock feature never sends the Windows password over the network. It is stored DPAPI-encrypted on the PC. The phone sends a one-time, signed, short-lived unlock token that the PC verifies (replay protection, rate limiting).

## Features at a glance

| Feature | Phone (Android) | PC (Windows) |
|---------|-----------------|--------------|
| Clipboard | `ClipboardFeature`: writes in the background; reads only with focus (`ClipboardActivity` from notification button / QS tile / share sheet) | `ClipboardSync` + `WpfClipboard` (`AddClipboardFormatListener`); keeps the latest copy for 10 min and delivers it on reconnect |
| Files & screenshots | `FileFeature`: MediaStore `Download/Weave`, progress notifications, OkHttp queue back-pressure | `FileTransfer` (streamed chunks, SHA-256 per file), `ScreenFeature` (GDI capture → PNG) |
| Focus | `FocusFeature`: interruption filter + ringer receivers, loop guard | `FocusSync` + `QuietHours` (undocumented COM + WNF), `SystemAudio` (Core Audio mute) |
| Power | `PcControl` UI → `power.*` | `PowerControl`: lock/sleep (Modern Standby aware)/hibernate/restart/shutdown, timer with warning |
| Remote screen | `RemoteFeature` + `RemoteActivity` (tap/long-press/drag/pinch, text input) | `RemoteScreen` + `Desktop` (`PrintWindow` per window, JPEG frames with ack-based pacing, `SendInput`), consent per device |
| Phone status | `PhoneFeature`: battery, find-my-phone alarm, links as notifications | `PhoneFeature`: battery in tray, low-battery alert, ring/link senders |
| Background health | `FreezeWatch` detects OEM freezing via uptime gaps; `Setup` lists only missing permissions | — |

## Optional "superpower" mode (Shizuku) — planned

Not in 1.0. The plan: with Shizuku running, silent phone screenshots (`screencap`), lock via `input keyevent`, access to sensitive notification content, and turning off DND that the user started on the phone (`cmd notification set_dnd`). Without root, Shizuku must be restarted after every phone reboot; the UI will say so.

## Constraints we design around

* No `AccessibilityService` anywhere: the target firmware keeps disabling it.
* Android restricts background clipboard reads, sensitive notifications and local-network access (Android 17). See [PLAN.md](PLAN.md) for the research behind each workaround.
* Windows has no public API for Do Not Disturb. The DND code sits behind `IDndController` with a fallback implementation.
