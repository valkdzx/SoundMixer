# Privacy policy

SoundMixer does not collect personal data, has no telemetry and no accounts. Your sounds, settings and recordings stay on your computer (`%APPDATA%\SoundMixer`).

The program connects to the internet only in these cases:

| When | Where | What is sent | How to turn off |
|---|---|---|---|
| Update check: 5 seconds after start, then every 12 hours | `api.github.com` (GitHub releases of this repository) | A standard HTTPS request with the app version in the User-Agent header | Settings → App → "Check for updates" |
| You click "Update" | `github.com` | A download request for the new installer | Don't click it |
| Installing, only if .NET 9 Desktop Runtime is missing | `aka.ms` / Microsoft download servers | A download request for the runtime installer | Install .NET 9 Desktop Runtime yourself beforehand |

These requests go to GitHub and Microsoft, and their privacy policies apply to them:

- [GitHub Privacy Statement](https://docs.github.com/site-policy/privacy-policies/github-general-privacy-statement)
- [Microsoft Privacy Statement](https://privacy.microsoft.com/privacystatement)

Audio from your microphone is processed only on your computer by the SoundMixer APO and is never sent anywhere by SoundMixer.

## Changes to your system

SoundMixer tells you before it changes system settings:

- The installer copies files to `Program Files\SoundMixer`, creates shortcuts and an entry in Windows "Apps".
- The setup wizard installs the SoundMixer APO on the microphone you choose. This writes the audio effect settings of that microphone in the registry and restarts the Windows Audio service. The original settings are saved and restored when the APO is removed.
- Autostart with Windows is optional and set in the app.

Uninstalling SoundMixer from Windows Settings → Apps removes the program and the APO and restores the microphone settings. Your sounds and settings in `%APPDATA%\SoundMixer` are kept; delete that folder to remove them too.

---

## Конфиденциальность

SoundMixer не собирает личные данные, в нём нет телеметрии и аккаунтов. Звуки, настройки и записи хранятся только на вашем компьютере (`%APPDATA%\SoundMixer`).

Программа выходит в интернет только в трёх случаях:

- **Проверка обновлений.** Через 5 секунд после запуска и потом раз в 12 часов программа обращается к `api.github.com`. Отправляется обычный HTTPS-запрос, в котором указана версия программы. Выключается в настройках: «Программа» → «Проверять обновления».
- **Кнопка «Обновить».** Скачивает новый установщик с `github.com`.
- **Установка без .NET 9.** Если .NET 9 Desktop Runtime нет, установщик скачивает его с серверов Microsoft.

Звук микрофона обрабатывается только на вашем компьютере и никуда не отправляется.

Установка APO меняет настройки звуковых эффектов выбранного микрофона и перезапускает службу Windows Audio. Исходные настройки сохраняются и возвращаются при удалении. Удаление через «Параметры → Приложения» убирает программу и APO. Папку с вашими звуками и настройками удаление не трогает.
