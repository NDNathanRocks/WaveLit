<p align="center">
  <img src="docs/images/hero.png" alt="Wavelit: live wallpapers for Windows" width="100%">
</p>

<p align="center">
  <a href="https://github.com/NDNathanRocks/WaveLit/actions/workflows/build.yml"><img src="https://github.com/NDNathanRocks/WaveLit/actions/workflows/build.yml/badge.svg" alt="Build"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-GPLv3-8B5CF6" alt="License: GPL v3"></a>
  <img src="https://img.shields.io/badge/Windows-10%20%7C%2011-0EA5E9" alt="Windows 10 and 11">
  <img src="https://img.shields.io/badge/.NET-10-EC4899" alt=".NET 10">
</p>

<p align="center"><b>Live wallpapers, music visualizers and desktop widgets for Windows, seamless across every monitor.</b><br>
Free and open source. No account, no telemetry, and ~0% GPU whenever you can't see it.</p>

---

## Why Wavelit

**One picture across all your screens, done properly.** Wavelit lines the wallpaper up with your real Windows display arrangement, whatever the size, resolution or orientation. It can compensate for bezels and different physical screen sizes, so a horizon stays straight from a 24" landscape monitor to a 27" portrait one. Every screen draws its own slice on a shared clock, so nothing tears or drifts.

<p align="center"><img src="docs/images/extend-two-monitors.png" alt="One wallpaper extended across a landscape and a portrait monitor, with a clock widget" width="85%"></p>

**It gets out of your way.** Games, fullscreen apps, maximized windows, the lock screen, display sleep, battery saver and Remote Desktop all pause or suspend rendering automatically. Covered screens keep their last frame, so un-maximizing a window never flashes the old wallpaper.

## Features

| | |
|---|---|
| 🎵 **Music visualizers** | Synthwave Drive, Neon Bars and Resonant Stardust follow whatever your PC is playing (never the microphone), idle calmly in silence, and never flash. Any overlay can also move with the music. |
| ✨ **Overlays** | Stardust, fireflies, petals, snow, embers, aurora and more, layered over any wallpaper and reacting gently to your cursor. Stack up to four (snow over fireflies, sparks over speed streaks). Turn on "Move with the music" and petals fall faster on every kick. |
| 🕰️ **Desktop widgets** | A clock, date, to-do list, focus (pomodoro) timer, weather and "Now playing" drawn right on the wallpaper, under your icons. Tick off to-dos, start the timer and skip tracks straight from the desktop. Themes, a drag-and-drop editor with snapping, and optional life: they lean towards your cursor and pulse with the beat. |
| 🧩 **Setups and Community** | Share your whole desktop (wallpaper, overlays and widgets) as one `.wavelit` file, or use one from the Community page in a click (and undo it just as fast). |
| 🌗 **Light or dark** | The app follows your taste: dark, light, or whatever Windows uses (*Settings → Appearance*). Your wallpaper never changes with it. |
| 🪟 **Taskbar** | Centred or left icons, and a clear, tinted, glass or acrylic taskbar through [TranslucentTB](https://github.com/TranslucentTB/TranslucentTB). Your own settings come back with one click. |
| 🎨 **Studio** | Pick what you want to make: a live wallpaper, an overlay or a picture. Build an overlay in the **Overlay Designer** from choices alone (shape, motion, cursor, music; no key or account), or describe anything in words and an AI writes it as a shader. Everything is checked for safety and speed on your own GPU before you see it, with sliders to tweak it. Bring your own Claude key, use a free Cloudflare account, or paste from any chat AI. Every try is kept as a version in a named **project**, a wallpaper and its matching overlay stay together, and nothing reaches your Library until you publish it. |
| 📚 **Your Library** | Folders (drag wallpapers onto them), favourites, search and sort, hide the included wallpapers you don't use, pick several at once, rename, change a picture or open a shader in the Studio. Save your whole look as a **preset** and switch from Home or the tray. |
| 🖼️ **Create pictures** | Wallpapers shaped exactly like your screens, generated on your own GPU (private, unlimited) or in the cloud, then sharpened to full resolution. |
| 🌍 **Discover** | Wallhaven, NASA space videos and Openverse with no keys, plus Pixabay, Pexels and Shadertoy with free keys. Your own videos, images, web pages and Shadertoy-style shaders work too. |
| 🌗 **Smart** | Day and night wallpapers switched at your local sunrise and sunset, wallpapers remembered for each monitor setup, and seamless crossfaded video loops. |

<p align="center">
  <img src="docs/images/neon-bars.png" alt="Neon Bars music visualizer" width="49%">
  <img src="docs/images/resonant-stardust.png" alt="Resonant Stardust forming a Chladni pattern on a held note" width="49%">
</p>

### Built-in wallpapers

<p align="center">
  <img src="src/Wavelit.App/Assets/BuiltIn/aurora.jpg" width="24%" alt="Aurora">
  <img src="src/Wavelit.App/Assets/BuiltIn/synthdrive.jpg" width="24%" alt="Synthwave Drive">
  <img src="src/Wavelit.App/Assets/BuiltIn/ink.jpg" width="24%" alt="Ink in Water">
  <img src="src/Wavelit.App/Assets/BuiltIn/moonlake.jpg" width="24%" alt="Moonlit Lake">
  <img src="src/Wavelit.App/Assets/BuiltIn/nebula.jpg" width="24%" alt="Nebula">
  <img src="src/Wavelit.App/Assets/BuiltIn/lava.jpg" width="24%" alt="Lava Lamp">
  <img src="src/Wavelit.App/Assets/BuiltIn/skyline.jpg" width="24%" alt="Night Skyline">
  <img src="src/Wavelit.App/Assets/BuiltIn/rainglass.jpg" width="24%" alt="Rain on Glass">
</p>

All 19 built-ins are original shaders written for Wavelit. They need no download and no key, and most cost under 0.1 ms per frame on a modern GPU.

## Install

| Option | For |
|---|---|
| **Microsoft Store** (coming soon) | One-click install, automatic updates, signed by Microsoft. |
| **Build from source** (below) | Developers. Free forever. |

> Windows 11 **Smart App Control** blocks unsigned programs. Source builds run fine with `dotnet Wavelit.dll`. The Store build is signed by Microsoft and is never blocked.

## Build from source

You need Windows 10 (2004 or later) or Windows 11, the [.NET 10 SDK](https://dotnet.microsoft.com/download), and the Microsoft Edge WebView2 Runtime (preinstalled on Windows 11).

```powershell
git clone https://github.com/NDNathanRocks/WaveLit.git
cd WaveLit
dotnet build Wavelit.sln -c Release
dotnet test tests/Wavelit.Core.Tests
dotnet src/Wavelit.App/bin/Release/net10.0-windows/Wavelit.dll
```

Every push is built and tested by GitHub Actions. Each run produces a portable build and an MSIX package (see `packaging/`).

| Switch | Effect |
|---|---|
| `--background` | Start in the tray without opening the dashboard (used by start-with-Windows). |
| `--quit` | Ask the running instance to exit cleanly. |
| `--verbose` | Debug-level logs, including every pause and resume decision. |
| `--frame-stats` | Log each wallpaper's frame rate, jitter and adaptive resolution. |
| `--soak` | Write resource usage to `logs/resources.csv` every minute (leak hunting). |
| `--no-wallpaper` | Dashboard only (UI debugging). |
| `--snapshot` | Save what every wallpaper window draws, laid out like your monitors, to `logs/snapshot.png`. |

Logs, settings and the cache live in `%LOCALAPPDATA%\Wavelit`.

## Optional free keys

Wavelit works without any key: the built-in wallpapers, visualizers and widgets, the Overlay Designer, Wallhaven, NASA and Openverse, local AI, the Studio's copy-paste mode, and your own files.

The Microsoft Store build declares only `runFullTrust`. Because Windows virtualizes a packaged app's writes to Explorer's settings, the Store build hides the taskbar options and uses a Windows startup task (Settings → Apps → Startup) for start-with-Windows; the source build has both.

- **Pixabay** (instant): sign up at [pixabay.com](https://pixabay.com/accounts/register/) and copy your key from [the API docs](https://pixabay.com/api/docs/). Paste it in *Settings → Pixabay videos*.
- **Cloudflare Workers AI** (free daily allowance): copy your Account ID and create an API token with the "Workers AI" template. Paste both in *Settings → Cloudflare*.
- **Anthropic** (best Studio results, billed to your own account): create a key at [console.anthropic.com](https://console.anthropic.com) and paste it in *Settings → Studio*.
- **Pexels** keys are paused by Pexels; existing keys still work. **Shadertoy** needs an account, or use *Library → Paste a shader*.

## How it works

Wavelit places a child window between the desktop wallpaper and the icons. This is the standard "WorkerW" technique, and it supports both the classic layout and the Windows 11 24H2+ layout. Each monitor's window hosts a WebView2 that plays video (hardware-decoded), runs a Shadertoy-compatible WebGL2 runtime, or shows a web page. A governor watches windows, display power, the lock screen and battery: covered screens freeze, then fully suspend. If frames start dropping, an adaptive guard lowers the resolution and recovers it later.

Privacy: [privacy policy](docs/privacy-policy.md). AI-made content is labelled "Made with AI" and can be reported from inside the app ([issues](https://github.com/NDNathanRocks/WaveLit/issues)).

## Credits and licenses

- Wavelit is licensed under the **GNU GPL v3** (see [LICENSE](LICENSE)). The Wavelit name and logo are not covered by the license.
- For third-party components and models, see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). Online media belongs to its creators and is credited on every card.
- Weather data from [MET Norway](https://api.met.no) (CC BY 4.0); place search by [OpenStreetMap Nominatim](https://nominatim.org) (© OpenStreetMap contributors, ODbL).
- Built with [WPF-UI](https://github.com/lepoco/wpfui), [H.NotifyIcon](https://github.com/HavenDV/H.NotifyIcon), [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet), [VirtualizingWrapPanel](https://github.com/sbaeumlisberger/VirtualizingWrapPanel), [NAudio](https://github.com/naudio/NAudio), [Serilog](https://serilog.net) and Microsoft Edge WebView2. The see-through taskbar is powered by TranslucentTB, a separate app that Wavelit configures but doesn't bundle.

## Sharing a setup with the Community

In Wavelit, open **Community → Share yours**. It saves your setup as a `.wavelit` file and opens the [submission form](https://github.com/NDNathanRocks/WaveLit/issues/new?template=share-setup.yml). Setups that follow the guidelines are added to [`community/`](community/) and appear in everyone's Community page. Maintainers: see [`community/README.md`](community/README.md).

## Contributing

Issues and pull requests are welcome. Contributions are accepted under the GPL v3. Please run `dotnet test` before opening a pull request.
