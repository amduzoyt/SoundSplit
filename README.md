<div align="center">

<img src="logo.png" width="180" alt="SoundSplit"/>

# SoundSplit

**Маршрутизация звука по приложениям в Windows**

Направляй звук любой программы на своё устройство — игру в наушники, музыку в колонки — без ручных переключений в настройках.

[![Release](https://img.shields.io/github/v/release/amduzoyt/SoundSplit?style=flat-square)](https://github.com/amduzoyt/SoundSplit/releases/latest)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-blue?style=flat-square)]()
[![Language](https://img.shields.io/badge/язык-русский%20%7C%20English-informational?style=flat-square)]()

[⬇ Скачать SoundSplit.exe](https://github.com/amduzoyt/SoundSplit/releases/latest) · [🐞 Сообщить об ошибке](https://github.com/amduzoyt/SoundSplit/issues) · [Донаты](https://donationalerts.com/r/ken4ikoff)

</div>

<div align="center">

### Тёмная тема

<img src="screenshot-dark.png" width="560" alt="SoundSplit — тёмная тема"/>

### Светлая тема

<img src="screenshot-light.png" width="560" alt="SoundSplit — светлая тема"/>

</div>

## ✨ Возможности

- 🎯 **Per-app маршрутизация** — звук любого приложения на любое устройство вывода
- 📊 **Панель в трее** — список приложений, ползунки громкости, обмен устройствами двух выбранных приложений
- 🎛 **Профили-задачи** — сохраняй раскладку и переключай её одним сочетанием клавиш
- ⚙ **Настройки в одном окне** — шестерёнка в шапке открывает профили и выбор языка
- 🌐 **Язык интерфейса** — русский и английский, переключается мгновенно и сохраняется
- 🌗 **Тёмная и светлая темы** — значок в трее подстраивается автоматически
- 🛡 **Защита от повторного запуска** — вторая копия просто показывает уже открытую панель

## 🚀 Быстрый старт

1. Скачай [SoundSplit.exe из последнего релиза](https://github.com/amduzoyt/SoundSplit/releases/latest)
2. Запусти — значок появится в системном трее (возле часов)
3. Правый клик по значку: панель, профили, автозапуск, язык, тема

> **Примечание.** Windows SmartScreen может предупредить об «unknown publisher» — это нормально для программы без сертификата подписи. Все исходники открыты в этом репозитории, можно собрать exe самому.

## ⌨️ Горячие клавиши

| Сочетание | Действие |
|-----------|----------|
| `Ctrl+Alt+1…9` | Применить профиль-задачу 1–9 |
| `Ctrl+Alt+A` | Показать / скрыть панель |

Если сочетание занято другой программой, автоматически работают запасные: `Ctrl+Shift+…` и `Alt+Shift+…`

## 🛠 Сборка

Нужен только Windows с .NET Framework 4.x — Visual Studio и .NET SDK не требуются:

```
git clone https://github.com/amduzoyt/SoundSplit.git
cd SoundSplit
build.bat
```

Появятся `SoundSplit.exe` (панель в трее) и `audioroute.exe` (консольная утилита).

## 💻 Консольная утилита

```
audioroute devices              список устройств вывода
audioroute apps                 приложения со звуком и их устройства
audioroute set <PID> <ID>       назначить устройство приложению
audioroute swap <PID1> <PID2>   обменять устройства двух приложений
audioroute reset <PID>          вернуть системное устройство по умолчанию
```

## 🧠 Как это работает

Программа использует недокументированный интерфейс Windows.Media.Internal.AudioPolicyConfig (SetPersistedDefaultAudioEndpoint) — тот же механизм, что и системная настройка «Громкость приложений и настройки устройств».

## 👥 Авторы

- **amduzoyt** — автор идеи и кода
- **Алиса AI (Яндекс)** — соавтор: дизайн интерфейса и помощь в разработке

## ❤️ Поддержать автора

Если SoundSplit оказался полезен — [поддержать автора через DonationAlerts](https://donationalerts.com/r/ken4ikoff).
