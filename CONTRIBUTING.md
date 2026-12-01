# Contributing to Weave

Thanks for helping! A few ground rules keep the project healthy.

## Ground rules

* **No AccessibilityService.** Several firmwares disable it on their own, and it is a security magnet. Use official APIs, Shizuku or a foreground service instead.
* **No cloud, no accounts, no telemetry.** Devices talk to each other directly.
* **Be honest in the UI.** If something can't work on a platform, say so instead of pretending.
* **Protocol changes start in [docs/PROTOCOL.md](docs/PROTOCOL.md)**, together with shared test vectors in `docs/protocol-vectors/` when they apply. Both implementations must keep passing them.

## Layout

* `android/`: Kotlin + Jetpack Compose. `:protocol` is plain Kotlin with JVM unit tests; `:app` is the app.
* `windows/`: .NET 10. `Weave.Core` (protocol, transport, features, platform interop) + `Weave.App` (WPF tray app) + `tests/`.
* `docs/`: protocol, architecture, plan and research notes.

## Before you open a pull request

```powershell
cd windows; dotnet test tests/Weave.Core.Tests
cd ../android; ./gradlew :protocol:test :app:testDebugUnitTest :app:assembleDebug
```

* Add tests for protocol, serialization and decision logic (loop guards, timers, transfers).
* User-visible text goes into resources in **both English and Russian** (`values/` + `values-ru/`, `Strings.resx` + `Strings.ru.resx`).
* Keep commits focused and describe *why* in the message.

## Reporting bugs

Use the issue templates. Include phone model, Android version, firmware (HiOS/MIUI/One UI…) and Windows build. Logs are in `%LOCALAPPDATA%\Weave\logs\weave.log` on the PC and in `adb logcat | findstr Weave` on the phone. Remove anything private before attaching them.