# Microsoft Store release checklist

Status checked 2026-12-13 for rounds 10–14. Tick each box as it's done.

## Done (checked)

- [x] Rounds 10–14 are on `main` locally (fast-forward of `round-10`); **push `main`** to publish them.
- [x] Clean checkout of the pushed code: Release build, 533 unit tests, self-contained publish all pass. The MSIX step only runs in CI (needs the Windows SDK).
- [x] No vulnerable NuGet packages (`dotnet list package --vulnerable --include-transitive`).
- [x] Manifest declares `runFullTrust` only (no `unvirtualizedResources`), has the `WavelitStartup` startup task, and uses the reserved identity `NathanDSouza.WaveLit`.
- [x] Privacy policy updated (Studio clipboard check, projects, pictures); it goes live at https://ndnathanrocks.github.io/WaveLit/privacy-policy once `main` is pushed.
- [x] `docs/store-reviewer-notes.md` matches the code (Paste & check, projects).
- [x] Store listing text and screenshots: `docs/store/listing.md` and `docs/store/*`.
- [x] Developer registration for individuals is free (Microsoft removed the fee). If Partner Center still shows a fee before sign-in, continue with "Get started for free" → Individual developer; it's waived after ID verification.

## 1. Get the package

- [ ] GitHub → Actions → **build** → latest run on `main` → Artifacts → download **Wavelit-msix**.
- [ ] Unzip it to get `Wavelit-0.1.N.0-x64.msix`. It's unsigned on purpose (the Store signs it), so it won't install by double-clicking.

## 2. Partner Center submission (first round: private)

- [ ] **Pricing and availability:** price (about $3) with a **7-day free trial**; Visibility → **Private audience** (your own Microsoft account) for the first round.
- [ ] **Properties:** category Personalization; privacy policy URL above.
- [ ] **Age ratings:** complete the questionnaire (user-generated / AI content: yes; web access: yes; safe-search only).
- [ ] **Packages:** upload the `.msix` and confirm it validates.
- [ ] **Store listing:** copy everything from `docs/store/listing.md` (description, features, search terms) and upload the screenshots in `docs/store/` in the order listed there.
- [ ] **Generative AI disclosure:** tick it in Partner Center (policy 11.16).
- [ ] **Notes for certification:** paste `docs/store-reviewer-notes.md` (everything below its `---` line).
- [ ] **`runFullTrust` justification**, if asked: desktop app that embeds wallpaper windows in the desktop layer and starts its bundled helper process.
- [ ] Submit. Certification usually takes 1–3 business days; if it fails, keep the report.

## 3. Test the Store-signed build (install from the private link)

- [ ] App launches; a wallpaper shows on both monitors, including the portrait one (negative coordinates).
- [ ] Settings → Start with Windows → Wavelit appears under Windows Settings → Apps → Startup and starts after a reboot.
- [ ] Desktop page shows the Store note instead of the taskbar options.
- [ ] Dashboard pages open: Home, Discover, Community (Use a setup, then Undo on Home), Studio (Overlay → Design it → Save version → publish), Overlays, Widgets, Library (make a folder, drag a wallpaper in), Displays, Settings (switch to Light and back).
- [ ] Overlays react to the cursor; "Move with the music" responds to real music playing.
- [ ] Desktop widgets lean and pulse when those toggles are on.
- [ ] A fullscreen app (F11 in Edge) pauses Wavelit; returning to the desktop resumes it.
- [ ] Quit from the tray restores the normal Windows wallpaper.
- [ ] Soak test from `docs/soak-testing.md` (12–72 h) on this build.

## 4. Before going public

- [ ] Formal trademark search for "Wavelit" (reserving the Store name is not a trademark check).
- [ ] Decide on Shadertoy in the paid build: get Shadertoy's written OK, or keep Shadertoy search in the GitHub build only (`plan.md` §10).
- [ ] Try one Studio creation with an AI (a chat paste is free).
- [ ] Switch Visibility to public and resubmit. Each upload needs a higher version; CI uses `0.1.<run number>.0`.

## 5. After going public

- [ ] Follow `docs/launch-kit.md` (free launch plan).
