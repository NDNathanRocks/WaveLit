# Wavelit Privacy Policy

_Last updated: 13 December 2026_

Wavelit is a live-wallpaper app for Windows. This policy explains what data it handles.

## What Wavelit collects

**Nothing is sent to us.** Wavelit has no account system, no analytics, no telemetry, no advertising and no crash reporting service. The developer receives no data from your use of the app.

## Data stored on your PC

Wavelit stores these files in `%LOCALAPPDATA%\Wavelit` on your computer:

- your settings and wallpaper library, including the wallpapers remembered for each monitor setup;
- API keys and tokens you choose to enter, encrypted with Windows Data Protection (DPAPI) so only your Windows account can read them;
- downloaded videos, images, shader data and thumbnails (a cache you can clear in Settings);
- images, live wallpapers and overlays you make in the Studio (`creations`, including your Studio projects and their versions), and the optional Local AI pack (`models`), which you can remove in Settings;
- your Library folders and favourites, and pictures you choose for wallpapers and presets (`pictures`);
- the city you pick for day-and-night wallpapers (used only to work out sunrise and sunset on your PC);
- log files for troubleshooting, kept for 7 days. Logs never contain API keys or prompts (the Studio logs only the number of AI tokens used, so you can see the cost).

Deleting that folder removes all of it. The Microsoft Store version keeps the same files in its package data folder (`%LOCALAPPDATA%\Packages\<Wavelit package>\LocalCache\Local\Wavelit`), which Windows removes when you uninstall the app.

## The mouse cursor (overlays and interactive wallpapers)

When you turn on an **overlay** that reacts to the cursor (or use a wallpaper that reacts to the mouse), Wavelit reads where the mouse cursor is, about 60 times a second, and whether the main button is pressed. It does this only while that wallpaper is visible and only reacts while the cursor is over the bare desktop. It uses no input hooks and never reads the keyboard. The position is passed to the wallpaper on your PC and is never stored, logged or sent anywhere. Choosing no overlay, or the "Still" cursor response, stops it completely.

## Music (audio visualizers)

When a **music wallpaper or overlay** is showing (or "Move with the music" is on), Wavelit listens to what your PC is playing: a loopback of the default speakers or headphones. It **never uses the microphone**. The sound is analysed in memory into a few numbers (loudness per frequency band, beats, tempo) about 60 times a second and passed to the wallpaper on your PC. No audio is recorded, stored, logged or sent anywhere. Listening stops whenever the wallpaper is hidden, paused or covered, and Settings → Music turns it off completely.

## Desktop widgets and the taskbar

The clock, date, greeting and title you put on the desktop are drawn by Wavelit on your PC. The text you type (for example your name in a greeting) is kept only in Wavelit's settings file. If you turn on "Lean towards the cursor" or "Pulse with the music" on the Desktop page, the widgets use the same cursor position and music analysis described above, under the same rules: only while visible, only over the bare desktop, nothing recorded or sent.

If you choose a taskbar option on the Desktop page (icon alignment), Wavelit changes Windows' own per-user taskbar settings. It first saves your previous values in `taskbar-original.json` in the same folder, and puts them back when you turn the option off or quit Wavelit (unless you chose "Keep after quitting"). Wavelit can also apply a see-through taskbar look by editing the appearance section of **TranslucentTB**'s own settings file (only when you pick a look); your original TranslucentTB settings are saved first, and "Undo my changes" restores them. Nothing is injected into Windows Explorer and no administrator rights are used. The Microsoft Store version doesn't offer these taskbar options, because Windows keeps Store apps from changing other apps' settings.

**Notes and to-do lists** you put on the desktop are kept only in Wavelit's settings file on your PC.

**The focus timer** runs on your PC; its state (phase, time left, sessions done today) is kept in the same settings file.

**The weather widget** only works after you pick a place by typing a city name. That search text is sent to OpenStreetMap's Nominatim service to find the place. The place's name and its coordinates (rounded to about 1 km) are then kept in your settings, and every 30 minutes, while a weather widget is on, those rounded coordinates are sent to the Norwegian Meteorological Institute (MET Norway) to get the forecast. Wavelit never detects your location by itself.

**The "Now playing" widget** reads the title, artist and cover art of whatever media app is playing (through Windows' own media controls), only while that widget is on, and shows it on your desktop. Its buttons send play, pause, next and previous to that app. Nothing about what you play is stored or sent anywhere.

If you turn on **Start with Windows** in the Store version, Wavelit asks Windows to register its startup task, which you can see and switch off under Settings → Apps → Startup.

## Sharing setups and the Community page

**Share setup** saves a `.wavelit` file where you choose. It contains the setup's name, your wallpaper (a reference to a built-in or online wallpaper, the shader code, or your picture file if the wallpaper is a picture on your PC), your overlays, your widgets and the text in them (for example your to-do list), and a small picture of your wallpaper with its widgets (your icons and windows aren't in it). Your weather place isn't included. Check your to-do list and other widget text before sharing the file. Videos from your PC and web pages are never included. Wavelit doesn't upload the file anywhere: you decide whom to send it to.

**Share yours** on the Community page also opens a submission form on GitHub in your browser. Nothing is sent until you submit that form yourself, and submissions on GitHub are public.

**The Community page** downloads the list of shared setups, their previews and the setups you choose to use from the project's GitHub repository (`raw.githubusercontent.com`). These are plain downloads: nothing about you is sent besides the usual web request. Every setup you open, from the Community page or from a file, is checked by Wavelit before anything is applied, and Wavelit asks you first.

## Reporting AI-made content

The **Report** button on AI creations opens a pre-filled report on GitHub in your browser. Wavelit itself sends nothing: you see the report and decide whether to submit it, and the prompt and code are included only if you tick the box. Reports on GitHub are public.

## Third-party services

Wavelit only connects to these services when you use the matching feature. Like any web request, each one sees your IP address.

| Service | When | What is sent |
|---|---|---|
| Wallhaven (`wallhaven.cc`) | Discover searches with Images on | Your search text (safe-for-work results only) |
| Wikimedia Commons (`commons.wikimedia.org`, `upload.wikimedia.org`) | Discover with Videos on (also the Featured videos) | Your search text, or a curated term such as "aurora" |
| NASA Image and Video Library (`images-api.nasa.gov`, `images-assets.nasa.gov`) | Discover searches with Videos on | Your search text |
| Openverse (`api.openverse.org`) and the sites hosting its images | Discover searches with Images on | Your search text |
| Pixabay (`pixabay.com`) | You searched with a Pixabay key | Your search text and your Pixabay key |
| Pexels (`api.pexels.com`, `videos.pexels.com`, `images.pexels.com`) | You searched with a Pexels key | Your search text and your Pexels key |
| Shadertoy (`www.shadertoy.com`) | You searched with a Shadertoy key | Your search text and your Shadertoy key |
| Pollinations (`image.pollinations.ai`) | You create with **Quick try** | Your prompt and the image size |
| Cloudflare Workers AI (`api.cloudflare.com`) | You create with **Cloudflare** (pictures or shaders) | Your prompt and options, the image size, for shaders Wavelit's shader instructions plus the previous shader code and its error messages when fixing or refining, and your Cloudflare account ID and token |
| Anthropic (`api.anthropic.com`) | You make a live wallpaper or overlay with **Claude** in the Studio, or test your key in Settings | Your prompt and options, Wavelit's shader instructions, the previous shader code and its error messages when fixing or refining, and your Anthropic API key. Anthropic bills your own account. |
| OpenStreetMap Nominatim (`nominatim.openstreetmap.org`) | You search for a place for the weather widget | Your search text |
| MET Norway (`api.met.no`) | A weather widget is on (every 30 minutes) | The place's coordinates, rounded to about 1 km |
| GitHub (`raw.githubusercontent.com`) | You open the Community page | Nothing besides the download request |
| Hugging Face (`huggingface.co`) | You download the optional Local AI pack | A normal file download (no prompts, nothing about you) |
| Web pages you add | You set a web page as wallpaper | Normal web browsing requests to that site |

**Creating "On this PC"** (Local AI) runs entirely on your computer: prompts and images never leave it.

**"Any AI chat"** in the Studio sends nothing: Wavelit copies a prompt to your clipboard, and you choose where to paste it. While that option is open in the Studio, Wavelit looks at the text on your clipboard when you switch back to its window, only to offer to check a shader you copied from your chat; that text stays on your PC, isn't saved unless you check it, and the clipboard isn't read anywhere else in the app. No screenshots, files or other data are ever sent to an AI service, and AI-written shaders are only run as graphics code on your PC after Wavelit has checked them.

These services have their own privacy policies: [Wallhaven](https://wallhaven.cc/privacy), [Wikimedia](https://foundation.wikimedia.org/wiki/Policy:Privacy_policy), [NASA](https://www.nasa.gov/privacy/), [Openverse](https://openverse.org/privacy), [Pixabay](https://pixabay.com/service/privacy/), [Pexels](https://www.pexels.com/privacy-policy/), [Shadertoy](https://www.shadertoy.com/terms), [Pollinations](https://pollinations.ai), [Cloudflare](https://www.cloudflare.com/privacypolicy/), [Anthropic](https://www.anthropic.com/legal/privacy), [OpenStreetMap](https://osmfoundation.org/wiki/Privacy_Policy), [MET Norway](https://www.met.no/en/About-us/privacy), [GitHub](https://docs.github.com/site-policy/privacy-policies/github-general-privacy-statement) and [Hugging Face](https://huggingface.co/privacy).

## Children

Wavelit doesn't knowingly collect any personal information from anyone, including children.

## Contact

Open an issue on the project's GitHub page.
