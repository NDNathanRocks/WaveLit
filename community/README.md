# Community setups

Everything in this folder appears on the **Community** page of every Wavelit install. The app downloads `index.json`
from this repository (cached for 12 hours). A copy of the folder also ships inside the app, so the page works offline.

```
index.json            the gallery: id, name, author, description, tags, preview, file
setups/<id>.json      a setup (the same JSON as setup.json inside a .wavelit file)
setups/<id>.wavelit   or a whole .wavelit file, for setups that carry their own picture
previews/<id>.jpg     1280×720 JPEG shown on the card
```

The app only accepts ids made of `a-z`, `0-9` and `-` (up to 40 characters) and paths of the form
`setups/<id>.json|.wavelit` or `previews/<id>.jpg`. It validates every setup before applying it (no web pages, no
files from someone's PC, shader code must pass the lint, https links only) and asks the user first.

## Adding a submitted setup

1. Download the zip from the "Share a setup" issue and extract the `.wavelit` file. **Open it in Wavelit first** (it
   shows what it contains before applying anything) and check the wallpaper, overlays, widgets and any text (to-do
   lists, place names) are fine to publish. Reject anything that breaks the
   [GitHub Community Guidelines](https://docs.github.com/site-policy/github-terms/github-community-guidelines) or
   that the person doesn't have the rights to share.
2. Copy it to `setups/<id>.wavelit`, or, when it has no picture inside, extract `setup.json` to `setups/<id>.json`.
3. Save its `preview.jpg` (or a better screenshot, 1280×720) as `previews/<id>.jpg`.
4. Add an entry to `index.json` (newest first is nice). Tags: one to three short lowercase words (`calm`, `neon`,
   `focus`, `anime`…); the Community page builds its filter chips from them.
5. Run `dotnet test`: `Community_seed_setups_are_valid_and_indexed` checks every entry. Commit and push; installs
   pick it up within 12 hours.

## Regenerating the starter setups

The eight starter setups are made from Wavelit's own built-ins:

```
dotnet run tools/community/seed.cs -- community
node tools/community/render-community.mjs
```

`render-community.mjs` renders each preview with the real wallpaper page (wallpaper, overlay layers and widgets) on
the GPU in headless Chrome.
