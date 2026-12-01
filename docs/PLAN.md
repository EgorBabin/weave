# Weave — план работ

Рабочий документ проекта (на русском). Публичная архитектура — в [ARCHITECTURE.md](ARCHITECTURE.md), протокол — в [PROTOCOL.md](PROTOCOL.md).

## Порядок модулей

Каждый модуль: код → тесты → сборка → установка на телефон по ADB → ручная проверка конкретного сценария → git-коммит.

| # | Модуль | Android | Windows | Проверка вручную |
|---|--------|---------|---------|------------------|
| 1 | Транспорт и сопряжение | NSD-поиск, сканер QR, WSS-клиент с mTLS, FGS `connectedDevice`, автозапуск | Kestrel WSS-сервер, mDNS-анонс, окно с QR, трей | Сопрячь телефон по QR, перезагрузить телефон → сам переподключился |
| 2 | Буфер обмена | Плитка, «Поделиться», Shizuku-режим (эксперимент) | Слушатель буфера, анти-эхо | Копировать на ПК → вставить на телефоне и обратно |
| 3 | Уведомления | NotificationListenerService, RemoteInput, фильтры | Toast с ответом, `UserNotificationListener` | Сообщение в Telegram → ответ с ПК |
| 4 | Фокус | `setInterruptionFilter`, `AudioManager` | `DndController` (COM QuietHours + WNF) с fallback | Включить DND на телефоне → включился на ПК |
| 5 | Питание и пульт | Device Admin `lockNow`, «найти телефон», MediaSession | Power-команды, таймер, громкость, медиа-клавиши, заряд в трее | Таймер выключения с отменой |
| 6 | Файлы | Share-target, `Download/Weave` | Drag-and-drop, пункт контекстного меню Проводника | Отправить 3 файла, отменить посередине |
| 7 | Экран | MediaProjection / Shizuku `screencap` | Скриншоты мониторов, запуск scrcpy | Скриншот ПК на телефоне, scrcpy из трея |
| 8 | Онбординг | Мастер разрешений, подсказки HiOS/Xiaomi/Samsung | — | Пройти мастер с нуля |
| 9 | Разблокировка | BLE-маяк, подтверждение с биометрией | Credential Provider (C++), правила, DPAPI | Заблокировать ПК → разблокировать телефоном; пароль доступен всегда |
| — | Публикация | Подписанный APK в CI | MSIX + портативная сборка в CI | Релиз по тегу |

## Ключевые решения

- **Windows UI: WPF на .NET 10.** Зрелый, тема Fluent из коробки (`ThemeMode`), трей через H.NotifyIcon, drag-and-drop на окно без танцев. Портативная (unpackaged) сборка тривиальна. У WinUI 3 нет трея, а unpackaged-режим капризный. Нужные куски Windows App SDK (toast-уведомления с ответом) подключаются к WPF как NuGet.
- **Package identity** нужна только для `UserNotificationListener`. MSIX её даёт. Портативной сборке дадим identity через sparse package (пакет с внешним расположением). Если не выйдет, у портативной сборки не будет только чтения уведомлений Windows.
- **Роли:** ПК — сервер (Kestrel, WSS, порт по умолчанию 47800, mDNS `_weave._tcp`), телефон — клиент. Телефон чаще меняет сеть, а ПК удобнее держать слушателем. Tailscale: ручной ввод IP ПК.
- **Безопасность:** у каждого устройства своя пара ключей ECDSA P-256 и самоподписанный сертификат. Сопряжение по QR передаёт отпечаток сертификата ПК и одноразовый секрет. Дальше mTLS, обе стороны сверяют закреплённый SHA-256 отпечаток. Ключ телефона лежит в AndroidKeyStore и не извлекается.
- **Протокол:** JSON-конверт с версией и бинарные кадры WebSocket для потоков (файлы, скриншоты). Общие тест-векторы в `docs/protocol-vectors/` проверяются тестами обеих сторон.

## Результаты проверки API (декабрь 2026)

| Тема | Что выяснил | Что делаем |
|------|-------------|-----------|
| Локальная сеть, Android 17 | Для target 37 доступ в LAN закрыт по умолчанию, нужно runtime-разрешение `ACCESS_LOCAL_NETWORK` (NSD тоже). | Запрос в онбординге, честное объяснение. |
| Буфер в фоне | Android 10+: фон не читает буфер. Android 16: `READ_CLIPBOARD_IN_BACKGROUND` управляется ролью, `pm grant` от shell отклоняется, appops не помогает. Не-фокусный overlay не проходит проверку фокуса. | Основные способы — плитка и «Поделиться». Shizuku-режим (эксперимент): `READ_LOGS` через Shizuku → ловим в logcat событие смены буфера → на миг открываем прозрачную фокусную активити (запуск из фона разрешён через `SYSTEM_ALERT_WINDOW`). Проверим на Tecno. Если не сработает, честно уберём. |
| OTP в уведомлениях | Android 15+ скрывает «чувствительное» содержимое от сторонних слушателей. | Ограничение в README. С Shizuku: `appops set … RECEIVE_SENSITIVE_NOTIFICATIONS allow`. |
| DND на Windows 11 | Публичного API нет. `FocusSessionManager` требует unlock-токен Microsoft (0x80070005). Запись в WNF не включает режим. Блоб CloudStore требует перезапуска службы. Недокументированный COM `QuietHoursSettings` работает на сборке 26300 без админа. Чтение состояния — подписка на WNF. | `IDndController`: основной `QuietHoursComController`, подтверждение через WNF; fallback `ManualDndController` (показать подсказку и открыть настройки), если COM пропал после обновления. |
| FGS после загрузки | Android 15 запрещает старт FGS из `BOOT_COMPLETED` для dataSync/camera/media*/phoneCall/microphone. `connectedDevice` не в списке. | `connectedDevice` + `CHANGE_NETWORK_STATE` как предусловие типа. |

Ещё проверить перед своими модулями: повторное согласие MediaProjection на Android 14+, контекстное меню Проводника Windows 11 (`IExplorerCommand` + MSIX), авто-вход Credential Provider при `CPUS_UNLOCK_WORKSTATION`, BLE-реклама и RSSI на Windows, «найти телефон» в режиме DND.

## Окружение разработки

- Проект: `C:\dev\weave`. Android SDK: `C:\Android\Sdk`. Gradle: `C:\dev\.gradle`.
- В профиле Windows кириллица, поэтому все Java-процессы запускаются с `TEMP=C:\dev\.tmp`: иначе JDK падает с `Unable to establish loopback connection`. Скрипт: `tools/env.ps1`.
- JDK 21 (Temurin), .NET SDK 10.0.404, VS Build Tools 2019 (v142) + Windows SDK 10.0.19041 для C++.
