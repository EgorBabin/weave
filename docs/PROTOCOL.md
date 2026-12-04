# Weave protocol, version 1

This document is the contract between Weave peers. Anyone can write a compatible client from it. Machine-checkable test vectors live in [`protocol-vectors/`](protocol-vectors/); both reference implementations run their unit tests against them.

Status: **draft**. Sections are added as features land and are marked with the module that introduced them.

## 1. Roles and discovery

* The **host** (the Windows PC) listens. The **client** (the phone) connects. A host can serve several clients, and a client can be paired with several hosts.
* The host advertises a DNS-SD service over mDNS:
  * service type `_weave._tcp`, instance name = human-readable host name
  * TXT records: `v=1` (protocol version), `id=<host deviceId>`, `fp=<first 16 hex chars of host fingerprint>`
* Clients may also connect to a manually entered address (for example a Tailscale IP). Default port: **47800**.

## 2. Transport

* WebSocket over TLS (`wss://<host>:<port>/weave/v1`), TLS 1.2 or newer.
* **Both sides present a self-signed certificate** (mutual TLS). Certificate chains are not validated. Instead, each side compares the peer's **fingerprint** with the value pinned at pairing time.
* **Fingerprint** = SHA-256 of the DER-encoded leaf certificate, written as 64 lowercase hex characters.
* Hostname verification is disabled, because pinning replaces it.
* Keep-alive uses WebSocket ping/pong frames. Clients ping every 15 s. A peer that has been silent for 45 s is treated as gone.
* Text frames carry JSON messages (§3). Binary frames carry bulk streams (§6).

### Close codes

| Code | Meaning |
|------|---------|
| 1000 | Normal closure |
| 4001 | Peer certificate not paired (or pairing failed) |
| 4002 | Unsupported protocol version |
| 4003 | Replaced by a newer connection from the same device |
| 4004 | Device was unpaired |

## 3. Message envelope

Every text frame is a UTF-8 JSON object:

```json
{ "v": 1, "type": "hello", "id": "5c0e7f0e-3f8b-4b7e-9a0a-2f1f0d6c9b11", "replyTo": null, "body": { } }
```

| Field | Type | Notes |
|-------|------|-------|
| `v` | int | Protocol version, currently `1` |
| `type` | string | Dotted message type, for example `clipboard.set` |
| `id` | string | Unique message id (a UUID is recommended) |
| `replyTo` | string? | `id` of the request this message answers; omitted or `null` otherwise |
| `body` | object | Type-specific payload; `{}` if empty |

Rules:

* Receivers **must ignore unknown fields** and **must ignore unknown message types** (forward compatibility). A peer that wants an answer to an unknown request gets `error` with code `unsupported`.
* Strings are UTF-8. Timestamps are integer milliseconds since the Unix epoch (UTC).

### `error`

```json
{ "code": "unsupported", "message": "human readable" }
```

Codes: `unsupported`, `bad_request`, `denied`, `busy`, `internal`.

## 4. Pairing (module 1)

Pairing happens once per client/host pair and is started from the host UI.

1. The host creates a **pairing session**: 16 random bytes `secret`, valid for 5 minutes and usable once. It shows a QR code with this URI:

   ```
   weave://pair?v=1&id=<hostId>&n=<url-encoded host name>&h=<ip1>,<ip2>&p=<port>&fp=<host fingerprint>&s=<secret, 32 hex chars>
   ```

2. The client tries the addresses in `h` with its own certificate and pins `fp` during the TLS handshake. If the host has no LAN address it emits an empty `h=`. When all addresses fail or the list is empty, the client tries Bluetooth (§13) and checks the same fingerprint before signing the host's challenge.
3. The client sends `pair.request`:

   ```json
   { "deviceId": "…", "name": "Tecno Spark 40 Pro", "model": "TECNO KM6",
     "platform": "android", "osVersion": "15", "appVersion": "0.1.0",
     "proof": "<hex>" }
   ```

   `proof = HMAC-SHA256(key = secret, data = UTF8("weave-pair-v1|client|" + clientFp + "|" + hostFp))`, as lowercase hex.
   `clientFp` is the fingerprint of the certificate the client presented on this connection.
4. The host checks the proof with a constant-time comparison, using the fingerprint taken from the TLS session (not from the message). On success it stores the client and answers `pair.accept`:

   ```json
   { "deviceId": "<hostId>", "name": "DESKTOP-1", "platform": "windows", "appVersion": "0.1.0",
     "proof": "<hex>" }
   ```

   `proof = HMAC-SHA256(secret, UTF8("weave-pair-v1|host|" + hostFp + "|" + clientFp))`.
   On failure it sends `pair.reject` `{ "reason": "expired" | "bad_proof" | "no_session" }` and closes with 4001.
5. The client verifies the host proof, stores `{hostId, name, fp, addresses, port}` and continues on the same connection with `hello`.

A connection from an unpaired certificate may only send `pair.request`, and only while a pairing session is active. Anything else gets close code 4001.

## 5. Session (module 1)

Right after connecting (or after `pair.accept`), the client sends `hello` and the host answers with its own `hello`:

```json
{ "deviceId": "…", "name": "…", "platform": "android", "appVersion": "0.1.0",
  "protocol": 1, "capabilities": ["clipboard", "notifications"] }
```

* `capabilities` lists the feature namespaces the sender implements. Peers send only message types whose namespace the other side has announced.
* If a device opens a second connection, the host closes the older one with 4003.

### `device.unpair`

Either side can send `device.unpair` `{}`. The receiver deletes the pinned fingerprint and closes with 4004.

## 6. Binary streams (files, screenshots)

Bulk data travels in WebSocket **binary frames**, coordinated by `file.*` JSON messages.

Binary frame layout (big-endian):

| Offset | Size | Field |
|--------|------|-------|
| 0 | 1 | Frame kind: `0x01` = file chunk |
| 1 | 16 | `transferId`: the UUID's 16 bytes in textual order (the hex digits of the UUID string without dashes) |
| 17 | 4 | File index inside the transfer (uint32) |
| 21 | n | Payload, at most 256 KiB |

### Transfer flow

1. The sender announces the transfer with `file.offer`:
   ```json
   { "transferId": "uuid", "purpose": "files", "files": [ { "name": "photo.jpg", "size": 1048576, "mime": "image/jpeg" } ] }
   ```
   `purpose` is `files` (user transfer) or `screenshot` (the answer to `screen.capture`, sent with `replyTo` set to the request id).
2. The receiver answers `file.accept` `{ "transferId" }` or `file.reject` `{ "transferId", "reason" }`. Paired devices are trusted, so the reference apps accept automatically.
3. The sender streams each file in order as chunks. After the last chunk of a file it sends `file.end` `{ "transferId", "index", "sha256" }`.
4. When all files are in, the receiver checks sizes and hashes and answers `file.done` `{ "transferId", "ok": true }`, or `ok: false` with `reason`.
5. Either side can abort at any time with `file.cancel` `{ "transferId", "reason"? }`. Partial files are deleted.

The receiver may send `file.progress` `{ "transferId", "bytes" }` (at most about twice a second) so the sender can show progress that reflects real delivery.

## 7. Clipboard (`clipboard`)

`clipboard.set`:
```json
{ "kind": "text", "text": "hello", "hash": "<sha256 hex>", "sensitive": false }
{ "kind": "image", "mime": "image/png", "data": "<base64>", "hash": "<sha256 hex>", "sensitive": false }
```
* `hash` = SHA-256 of the UTF-8 text, or of the raw image bytes.
* Images are limited to 4 MiB raw. Larger content is not synced (use file transfer).
* **Echo protection:** a receiver remembers the hash it last applied. If its own clipboard then changes to content with the same hash, it must not send that content back.
* `sensitive: true` marks content a password manager flagged (Android `EXTRA_IS_SENSITIVE`, the Windows `ExcludeClipboardContentFromMonitorProcessing` format). By default senders don't send sensitive content at all. If a sender does, receivers should keep it out of clipboard history.

## 8. Focus (`focus`)

`focus.state`, sent after `hello` and on every change:
```json
{ "dnd": true, "silent": false }
```
* `dnd`: Do Not Disturb is active on the sender, whatever turned it on (user, schedule, another app).
* `silent`: phone ringer is silent or vibrate / PC system audio is muted.
* Omitted fields are unknown or unsupported on the sender.
* **Loop protection:** after applying a remote value, a peer ignores local change events that report the same value for 5 s, and it never re-sends a value just received from that peer.

## 9. Power (`power`)

* `power.action` `{ "action": "lock" | "sleep" | "hibernate" | "restart" | "shutdown" }`: run now.
* `power.timer.set` `{ "action": "shutdown" | "sleep" | "hibernate" | "restart", "at": <epoch ms> }`: schedule (replaces any existing timer).
* `power.timer.cancel` `{}`.
* `power.timer.state` `{ "action": "...", "at": <epoch ms> }`, or `{}` for no timer. The host sends it after `hello` and on every change. The host warns its own user 60 s before the timer fires and offers to cancel.

## 10. Screen (`screen`)

* `screen.monitors` request `{}` → reply (same type, `replyTo` set) `{ "monitors": [ { "id": "\\\\.\\DISPLAY1", "name": "Display 1", "primary": true, "width": 2560, "height": 1440 } ] }`.
* `screen.capture` `{ "monitor": "<id>" | "all" }` → the host answers with a `file.offer` (`purpose: "screenshot"`, `replyTo` = the request id) carrying one PNG, then streams it as in §6.
## 11. Phone status and finding it (`phone`)

* `battery.state` (phone → host) `{ "level": 0-100, "charging": true }`: sent after `hello` and whenever the level or charging state changes.
* `phone.ring` (host → phone) `{ "ring": true | false }`: plays a loud alarm (even in silent mode) until stopped on the phone, until `ring: false`, or for 30 s.
* `link.open` (host → phone) `{ "url": "https://…", "text": "optional" }`: the phone shows a notification. Tapping it opens the link; the text is also put on the phone clipboard. Android doesn't let background apps open activities, so a notification is the honest path.

## 12. Remote screen (`remote`)

Lets a phone watch, and optionally control, one PC monitor or one window.

* `remote.targets` request `{}` → reply `{ "monitors": [MonitorInfo…], "windows": [ { "id": "<hwnd>", "title": "Claude", "app": "claude.exe" } ] }`.
* `remote.start` `{ "target": "monitor:<id>" | "window:<id>", "maxWidth": 1600, "quality": 60 }` → the host answers `remote.started` `{ "streamId", "width", "height", "control": true|false }` with `replyTo`, or `error` (`denied` if the PC user declined).
* Frames arrive as binary frames of kind `0x02`: `[0x02][streamId 16 bytes][seq uint32][JPEG bytes]`. After decoding a frame, the phone sends `remote.ack` `{ "streamId", "seq" }`. The host has at most two unacknowledged frames in flight, so the frame rate adapts to the link and nothing piles up.
* `remote.input` `{ "streamId", "kind": "tap" | "rightTap" | "scroll" | "text" | "key", "x": 0..1, "y": 0..1, "dy": <wheel notches>, "text": "…", "key": "enter" | "backspace" | "escape" | "tab" }`. Coordinates are normalised to the streamed image. The host ignores input unless the PC user allowed control for this device.
* `remote.stop` `{ "streamId" }` from either side. The host also stops when the session ends.
* While a stream is active the host shows that the screen is being watched (tray icon and notification).
## 13. Bluetooth transport (fallback)

Used when the client can't reach the host over IP (another network, or Android's "Block connections without VPN", which drops all non-VPN IP traffic). The protocol above is unchanged; only the carrier differs.

* **Carrier:** Bluetooth Classic RFCOMM, service UUID `6a1e7c2e-5f0b-4c4e-9f3a-77eaafe5a1b0` (advertised via SDP by the host). The devices must be bonded (paired in the OS), so the link is encrypted by Bluetooth.
* **Framing:** `[kind: 1 byte][length: uint32 BE][payload]`. Kinds: `1` JSON text (one envelope), `2` binary (same layouts as §6/§12), `3` close (payload: uint16 close code), `4` ping, `5` pong. Maximum frame size: 16 MiB.
* **Liveness:** both sides send a ping when idle for 5 s and drop the link after 15 s without receiving anything.
* **Authentication:** instead of TLS, before any envelope:
  1. client → host `{ "type": "bt.hello", "cert": "<base64 DER>", "nonce": "<base64, 32 bytes>" }`
  2. host → client `{ "type": "bt.hello", "cert", "nonce", "sig": ECDSA-SHA256-DER over UTF8("weave-bt-v1|host|") ‖ clientNonce }`
  3. client → host `{ "type": "bt.proof", "sig": ECDSA-SHA256-DER over UTF8("weave-bt-v1|client|") ‖ hostNonce }`

  Each side checks the signature with the key in the other's certificate, then treats that certificate's fingerprint exactly like the TLS peer certificate: pinned-fingerprint check, or pairing (§4) if the host doesn't know it yet. A client must reject a host whose fingerprint isn't the pinned one (or the QR one while pairing).
* **Transport choice (client):** try every LAN address first, then Bluetooth. While on Bluetooth, probe the LAN every 60 s. A successful WebSocket upgrade with the pinned certificate triggers reconnection over LAN. The host keeps one session per device (§5).
## Appendix A: capability namespaces

| Namespace | Module | Status |
|-----------|--------|--------|
| `clipboard` | 2 | implemented |
| `notifications` | 3 | planned |
| `focus` | 4 | implemented |
| `power` | 5 | implemented |
| `phone` (battery, ring, links) | 5 | implemented |
| `remote` | 7 | implemented |
| `media` | 5 | planned |
| `files` | 6 | implemented |
| `screen` | 7 | screenshots implemented |
| `unlock` | 9 | planned |
