# Launch kit: getting Wavelit seen (all free)

Wallpaper apps spread through **video**: people share a 10-second clip of their desktop, and others ask "what's that?". Every step below costs nothing; most take under an hour.

## Before you post anything

- [ ] The Store listing is public, with the 7-day free trial on (Partner Center → Pricing and availability).
- [ ] The GitHub README links to the Store page at the top (add the "Get it from Microsoft" badge once the listing is live).
- [ ] GitHub repo: add topics (`live-wallpaper`, `wallpaper`, `windows`, `desktop-customization`, `music-visualizer`, `shaders`, `wpf`) and set `docs/images/social-preview.png` as the social preview (Settings → General).
- [ ] Record 3–5 clips of 10–20 s with the Xbox Game Bar (Win + Alt + R): Synthwave Drive with music, fireflies parting around the cursor, a game launching and Wavelit pausing, a setup applied from Community in one click, the wallpaper spanning both monitors (the portrait one shows it off best). Hide desktop icons with personal file names first.

## Where to post (one a day, not all at once)

| Where | What to post | Tip |
|---|---|---|
| r/desktops, r/Windows11, r/Rainmeter, r/battlestations | A clip of your own desktop, title like "Made a live wallpaper app that pauses itself for games" | Lead with the desktop, not the app. Answer every comment the first 2 hours. Read each subreddit's self-promotion rules first. |
| TikTok, YouTube Shorts, Instagram Reels | The same clips, vertical (record the portrait monitor) | "POV: your desktop reacts to your music". Post 3 different clips over a week. |
| Hacker News ("Show HN") | "Show HN: Wavelit, open-source live wallpapers for Windows (WebView2 + WebGL)" | HN likes the technical story: one Chromium renderer, shared clock across monitors, near-zero GPU when covered. Weekday morning US time. |
| Product Hunt | Launch page with the clips and screenshots | Free. Schedule for a Tuesday–Thursday. |
| AlternativeTo | Add Wavelit as an alternative to other wallpaper apps | Free listing; people search there. |
| GitHub "awesome" lists | Pull request to awesome-windows style lists | Open-source projects are welcome there. |
| Tech news tip lines | Short email to Neowin, Windows Central, XDA "tips" addresses with one clip | "Open-source, $3 on the Store, free on GitHub, no telemetry." |

## Built-in loops that keep it spreading

- **Community setups.** Each shared `.wavelit` setup that's accepted appears in everyone's Community page. Thank people publicly when you add theirs; they'll share it.
- **Studio creations.** Invite people to post what they made ("Describe a wallpaper, AI writes it, it runs on your GPU"). Repost the best.
- **Reviews.** Ask happy users in replies to leave a Store rating; ratings drive Store search ranking.

## What costs money (skip for now)

- Code signing for GitHub downloads (so Smart App Control doesn't block them): **free** through the SignPath Foundation for open-source projects (apply at signpath.org; needs a public repo and a published release). Until then, point people to the Store build, which Microsoft signs for free.
- Ads, paid promotion, a website domain: not needed. GitHub Pages already hosts the privacy policy for free.
