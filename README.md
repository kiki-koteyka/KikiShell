English | [Русский](README.ru.md)

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/banner-dark.svg">
    <img src="docs/banner-light.svg" alt="KikiShell" width="340">
  </picture>
</p>

<p align="center"><strong>Native Windows 11 shell customization suite — taskbar, flyouts, and system monitoring in one lightweight app.</strong></p>

<p align="center">
  <img alt="Windows 11 x64" src="https://img.shields.io/badge/Windows-11%20x64-0078D6.svg">
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4.svg">
  <a href="https://github.com/kiki-koteyka/KikiShell/releases"><img alt="GitHub Releases" src="https://img.shields.io/badge/releases-GitHub-007ec6.svg"></a>
</p>

<p align="center">
  <a href="#features">Features</a> ·
  <a href="#get-kikishell">Get KikiShell</a> ·
  <a href="#data">Data</a> ·
  <a href="#third-party-notices">Third-party notices</a>
</p>

## Features

| Module | What you get |
| --- | --- |
| **KikiTB** | Taskbar appearance via native `KikiTbSvc` (C++/WinRT): Blur, Transparent, Tinted, and Windows Default modes, shared blur radius slider, taskbar border toggle, separate light/dark Windows theme profiles, icon dock animation, and read-only TranslucentTB config import. |
| **KikiFlyouts** | Native tray flyouts: volume (Teeth / Ribbon / M3 styles), per-app volume mixer, media controls (SMTC), Lock Keys indicators, and Next Up. Supports KikiTB blur scale, backdrop tint color with recent history and a «No tint» mode, and backdrop opacity. |
| **KikiMon** | System performance monitoring (CPU / GPU / RAM) with a tray ring indicator and an optional desktop widget. |
| **Profiles** | Persistent settings and theme profiles stored locally in `%LOCALAPPDATA%\KikiShell\editor.json`. |
| **Updates** | Manual update check via GitHub Releases (`KikiShell-win-x64.zip`). |

## Get KikiShell

Download the latest build from [GitHub Releases](https://github.com/kiki-koteyka/KikiShell/releases).

| Asset | How to install / run |
| --- | --- |
| **`KikiShell-setup-win-x64.exe`** | Recommended installer (no admin rights required; installs to `%LOCALAPPDATA%\Programs\KikiShell`, creates Start Menu / optional Desktop shortcut and optional `--tray` startup). Self-contained Windows 11 x64 build — no .NET Runtime required. |
| **`KikiShell-win-x64.zip`** | Portable self-contained build. Unzip to a permanent writable folder (e.g. `C:\KikiShell` or `%LOCALAPPDATA%\KikiShell`) and run `KikiShell.App.exe` (or `KikiShell.App.exe --tray` to start minimized to the system tray). |

> Binaries are not EV code-signed yet, so Windows SmartScreen may show a warning on first launch — click **More info → Run anyway**.

## Data

| Item | Path |
| --- | --- |
| Settings & profiles | `%LOCALAPPDATA%\KikiShell\editor.json` |

## Third-party notices

See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
