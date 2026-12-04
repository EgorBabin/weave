<p align="center"><img src="docs/images/icon.png" width="112" alt="Weave icon"></p>

<h1 align="center">Weave</h1>

<p align="center"><b>Your Android phone and Windows PC, working as one.</b><br>
Clipboard, files, Focus, PC screen on the phone, power control — over your local network, with no cloud and no accounts.</p>

<p align="center"><a href="README.ru.md">Читать на русском</a></p>

---

## What it does

| | Phone → PC | PC → Phone |
|---|---|---|
| **Clipboard** | One tap: notification button, Quick Settings tile, share sheet or in-app | Automatic. Copy on the PC, paste on the phone (also delivered when the phone reconnects) |
| **Files** | Share sheet → "Send to PC", or pick in the app. Saved to `Downloads\Weave` | Drag onto the Weave window, Explorer → *Send to → Send to phone (Weave)*, or the "Send files" button. Saved to `Download/Weave` |
| **Links & text** | — | "Link or text" in the PC app: opens on the phone with one tap, also copied |
| **Focus** | Do Not Disturb and silent mode follow the phone, whatever turned them on (schedule, TickTick…) | And the other way round: DND on the PC → DND on the phone; PC muted → phone on vibrate |
| **PC screen** | Watch a single **window** (e.g. a long-running job, a chat waiting for your reply) or a whole monitor, live. Tap to click, drag to scroll, type text | — |
| **Screenshots** | PC screenshot of any monitor, saved or shared from the phone | — |
| **Power** | Lock, sleep, restart, shut down, shutdown/sleep **timer** with a warning and cancel on the PC | — |
| **Find my phone** | — | Rings at full volume, even on silent |
| **Battery** | — | Phone battery in the tray and the PC window, low-battery alert |
| **From anywhere** | Telegram bot on the PC: lock, sleep, shut down, timer, screenshot of the screen or one window, find the phone, status — from any network, only for you | — |

The Android and Windows apps connect directly: over Wi-Fi/LAN when possible, and over **Bluetooth** when the network can't reach the PC (another Wi-Fi, or a phone VPN with "Block connections without VPN"). Both are end-to-end authenticated with the keys exchanged at pairing.

## Install

Requires Android 8 or newer and Windows 10 build 19041 or newer. Connect the devices to the same Wi-Fi/LAN or pair them in Bluetooth settings.

### 1. PC

1. Download **`Weave-windows-x64.exe`** (or `-arm64`) from [Releases](../../releases/latest). It is a single portable file: put it anywhere, for example in `Documents\Weave`.
2. Run it. Windows SmartScreen may warn that the app is unrecognised (it isn't code-signed). Click **More info → Run anyway**.
3. When **Windows Firewall** asks, allow access on **private networks**. Without this, the phone can't reach the PC.
4. Weave sits in the tray and starts with Windows. You can turn that off from the tray menu.

### 2. Phone

1. Download **`Weave-android.apk`** from [Releases](../../releases/latest) on the phone and install it (allow "Install unknown apps" for your browser when asked).
2. Open Weave → **Add PC** → scan the QR code that **Pair a phone** shows in the PC app.
3. Weave shows a card with anything it still needs, one item at a time, and each item disappears once granted:
   * **Notifications**: for the connection status and links from the PC.
   * **Unrestricted battery**: otherwise the system puts Weave to sleep and the connection drops.
   * **Do Not Disturb access**: for Focus.
   * If Weave notices the firmware still freezes it in the background (HiOS, MIUI, ColorOS do this), it says so and opens the right settings page.

That's it. Next time, the phone finds the PC by itself.

### Phones that kill background apps (Tecno/Infinix HiOS, Xiaomi, Oppo/Realme, Samsung…)

Weave detects this at runtime and tells you. If you want to check by hand: *Settings → Apps → Weave → Battery → **Unrestricted*** (HiOS: *Allow background activity*), and keep notifications on. See [dontkillmyapp.com](https://dontkillmyapp.com) for your brand.

### Bluetooth backup channel (optional, recommended)

Pair the phone with the PC once in **Windows Settings → Bluetooth & devices → Add device**, like headphones, and allow the **Bluetooth** item on Weave’s **Devices** tab. When the network can't reach the PC, Weave switches to Bluetooth and returns to Wi-Fi as soon as it can (it checks every minute). Over Bluetooth everything works, but files and the PC screen are slower. If the phone can't reach the PC over the network when you pair, scanning the QR code pairs over Bluetooth too.

### Telegram bot (optional)

For when you're away from home: in the PC app open the **Telegram bot** tab, create a bot with [@BotFather](https://t.me/BotFather), enter its token and your Telegram username, enable the bot, click **Save**, then send `/start` in a private chat with it. It obeys only you (your account id is bound on first contact). The token is stored encrypted with Windows DPAPI. Clipboard, files and Focus stay local-only on purpose.

## Network: IP addresses change, and that's fine

The PC announces itself on the local network with **mDNS** (`_weave._tcp`) under a stable ID. The phone looks for that ID, not for an IP address. Router reboots, new DHCP leases and different Wi-Fi networks all just work. The addresses in the QR code are only a first hint.

* **Away from home:** install [Tailscale](https://tailscale.com) on both, then on the phone tap the PC → *Address* and enter the PC's Tailscale IP.
* **VPN apps** (on the phone or PC) must let local network traffic bypass the tunnel (most do by default). With Android's *Block connections without VPN* on, no app can reach the LAN; Weave then uses Bluetooth. Android runs only one VPN at a time, so Tailscale and another VPN can't be on together.
* Guest Wi-Fi networks with "client isolation" block device-to-device traffic. Use your normal network.

## Privacy and security

* Wi-Fi and Bluetooth work without an account. If you enable the Telegram bot, Telegram handles commands, replies and requested screenshots.
* Pairing is a one-time QR code exchange. LAN connections use mutual TLS. Bluetooth connections verify pinned certificates and signed challenges. Another device on the same Wi-Fi can't connect or listen in.
* The remote screen asks on the PC the first time a phone uses it (**View only** / **View and control** / **Don't allow**). While someone is watching, the tray says so, and you can stop it there.
* Clipboard content marked as secret by password managers is never sent.

## Honest limitations

* **Phone → PC clipboard needs one tap.** Since Android 10, apps can't read the clipboard in the background. On Android 16 even ADB/Shizuku tricks stopped working. The notification button and Quick Settings tile make it two taps from anywhere.
* **Aggressive firmware.** Tecno/Infinix (HiOS "Hiber") freezes apps seconds after you leave them and cuts their connections, even with a foreground service. Weave notices and guides you to the setting that stops it.
* **Do Not Disturb on Windows** has no public API. Weave uses the same internal interface as the Windows quick settings, verified on Windows 11 24H2–25H2. If an update breaks it, Weave tells you instead of silently failing.
* **Android 15+ Do Not Disturb:** apps may only switch their own DND rule. If you turned DND on *by hand on the phone*, turning it off on the PC won't end it. The other direction works fully.
* **Sleep on Modern Standby laptops** (most current laptops) means *lock + screen off*. Windows then enters standby itself. Weave avoids the old sleep API, which hibernates on these machines.
* **Remote screen** can't click on UAC prompts or the lock screen (Windows forbids it). Minimised windows are restored when you open them.
* **Explorer's compact Windows 11 menu** shows "Send to phone" only under *Show more options* and in *Send to*. The top-level entry needs a packaged (MSIX) build, which is planned.
* **Not yet:** mirroring phone notifications on the PC, media remote, locking the phone from the PC, unlocking the PC with the phone. See the [roadmap](docs/PLAN.md).

## Build from source

```powershell
# PC (needs .NET 10 SDK)
cd windows
dotnet test tests/Weave.Core.Tests
dotnet publish src/Weave.App -c Release -r win-x64 -o ../out/win-x64

# Phone (needs JDK 17+, Android SDK with API 37)
cd android
./gradlew :protocol:test :app:assembleDebug
```

Releases are built by GitHub Actions when a `v*` tag is pushed (see `.github/workflows/release.yml`).

## Docs

* [docs/PROTOCOL.md](docs/PROTOCOL.md): the wire protocol, if you want to write your own client
* [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md): how the pieces fit
* [CONTRIBUTING.md](CONTRIBUTING.md)

## License

[MIT](LICENSE). Third-party: OkHttp, ZXing Android Embedded (Apache-2.0); kotlinx, QRCoder, H.NotifyIcon (MIT/Apache-2.0).
