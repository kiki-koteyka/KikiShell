[English](README.md) | Русский

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/banner-dark.svg">
    <img src="docs/banner-light.svg" alt="KikiShell" width="340">
  </picture>
</p>

<p align="center"><strong>Нативная утилита кастомизации Windows 11 — панель задач, флайауты и мониторинг системы в одном приложении.</strong></p>

<p align="center">
  <img alt="Windows 11 x64" src="https://img.shields.io/badge/Windows-11%20x64-0078D6.svg">
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4.svg">
  <a href="https://github.com/kiki-koteyka/KikiShell/releases"><img alt="GitHub Releases" src="https://img.shields.io/badge/releases-GitHub-007ec6.svg"></a>
</p>

<p align="center">
  <a href="#возможности">Возможности</a> ·
  <a href="#установка-и-запуск">Установка и запуск</a> ·
  <a href="#данные">Данные</a> ·
  <a href="#сторонние-компоненты">Сторонние компоненты</a>
</p>

## Возможности

| Модуль | Что умеет |
| --- | --- |
| **KikiTB** | Оформление панели задач через нативный `KikiTbSvc` (C++/WinRT): режимы фона (Размытие, Прозрачный, Затемнённый, Как в Windows), ползунок размытия по общей шкале, граница панели, раздельные профили для светлой и тёмной темы Windows, док-анимация иконок и чтение конфига TranslucentTB. |
| **KikiFlyouts** | Всплывающие карточки у трея: громкость (Зубцы / Лента / M3), микшер приложений, медиа (SMTC), индикаторы Lock Keys и Next Up. Поддержка размытия по шкале KikiTB, цвета подложки с историей и режимом «Без тинта», а также плотности подложки. |
| **KikiMon** | Мониторинг CPU / GPU / RAM с кольцом-индикатором в системном трее и опциональным виджетом на рабочем столе. |
| **Профили** | Хранение и переключение настроек в `%LOCALAPPDATA%\KikiShell\editor.json`. |
| **Обновления** | Ручная проверка обновлений через GitHub Releases (`KikiShell-win-x64.zip`). |

## Установка и запуск

Скачайте свежую сборку из [GitHub Releases](https://github.com/kiki-koteyka/KikiShell/releases).

| Файл | Как запустить |
| --- | --- |
| **`KikiShell-win-x64.zip`** | Самодостаточная сборка для Windows 11 x64 (установка .NET Runtime не требуется). Распакуйте в любую папку и запустите `KikiShell.App.exe`. Параметр `--tray` (`KikiShell.App.exe --tray`) запускает приложение сразу в системный трей. |

## Данные

| Что | Путь |
| --- | --- |
| Настройки и профили | `%LOCALAPPDATA%\KikiShell\editor.json` |

## Сторонние компоненты

См. [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
