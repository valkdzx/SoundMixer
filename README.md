# SoundMixer

Free, open-source soundboard for Windows that plays sounds straight into your real microphone. No virtual audio cable and no switching input devices: Discord, games and any other app keep using your usual mic, and people hear your sounds mixed with your voice.

[Русская версия ниже](#русский)

## Features

- Sounds go into the microphone through a small audio effect (APO) installed on it
- Global hotkeys that work in games
- Play sounds on top of each other, per-sound volume
- Hear the sounds yourself in headphones, with separate volume
- Push-to-talk: holds your game's voice key while a sound plays
- Editor: trim and normalize
- Record from the microphone or from computer sound
- Categories, favorites, recent, search, drag and drop
- Level meters, seeking, repeat modes
- Tray mode and autostart
- Russian and English interface
- About 7 MB, needs .NET 9 Desktop Runtime (the installer downloads it if missing)

## Install

Download `SoundMixer-Setup.exe` from [Releases](../../releases) and run it. On first launch a setup wizard helps you pick a microphone and install the APO.

Uninstall from Windows Settings → Apps. The uninstaller removes the APO and restores the microphone settings.

## How it works

SoundMixer installs an Audio Processing Object (`SoundMixerAPO.dll`) as an LFX effect on the chosen capture device. The app writes the sound into a shared memory ring buffer, and the APO, running inside Windows' audio engine, mixes it into the microphone signal. Every program that records from that microphone gets the mixed signal.

Installing or removing the APO needs administrator rights and restarts the Windows Audio service, so sound drops out for a couple of seconds.

## Anti-cheat

The APO runs inside `audiodg.exe`, not in games, and does not touch game processes. Still, there is no guarantee every anti-cheat will be fine with it. Use at your own risk.

## Building

Requirements:

- Visual Studio 2022 Build Tools with the C++ workload and Windows SDK
- .NET 9 SDK

```
build_all.bat
```

Output: `dist\SoundMixer.exe` and `dist\SoundMixer-Setup.exe`.

| Folder | What |
|---|---|
| `app` | WPF app (C#, .NET 9, [WPF-UI](https://github.com/lepoco/wpfui), [NAudio](https://github.com/naudio/NAudio)) |
| `apo` | APO DLL and its installer (C++) |
| `setup` | Single-file installer (C++) |

Release builds are made by [GitHub Actions](.github/workflows/build.yml) from this repository.

## Privacy and code signing

- [Privacy policy](PRIVACY.md): no telemetry, the only network request is the update check, which can be turned off.
- [Code signing policy](CODE_SIGNING_POLICY.md)

## License

MIT

---

## Русский

Бесплатный саундборд с открытым кодом для Windows. Проигрывает звуки прямо в настоящий микрофон: без виртуального кабеля и без переключения устройств. Discord, игры и другие программы используют ваш обычный микрофон, а собеседники слышат звуки вместе с вашим голосом.

**Возможности:** звук в микрофон через APO, горячие клавиши в играх, наложение звуков, громкость каждого звука, прослушивание в наушниках, push-to-talk, обрезка и нормализация, запись с микрофона или звука компьютера, категории, избранное, поиск, трей и автозапуск, русский и английский интерфейс.

**Установка:** скачайте `SoundMixer-Setup.exe` в [Releases](../../releases). При первом запуске мастер поможет выбрать микрофон и установить APO. Удаление через «Параметры → Приложения», APO удаляется вместе с программой.

**Конфиденциальность:** телеметрии нет, программа выходит в сеть только для проверки обновлений (выключается в настройках). Подробнее в [PRIVACY.md](PRIVACY.md).

**Античиты:** APO работает внутри `audiodg.exe`, а не в игре. Но гарантировать, что все античиты отнесутся к нему спокойно, нельзя.
