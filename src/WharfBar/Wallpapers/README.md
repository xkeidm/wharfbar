# Bundled wallpapers

Copied next to the executable at build (`WharfBar.csproj`). Shown in the island hub under **WharfBar**. User images go in `%AppData%/WharfBar/wallpapers/` (**Yours**).

Gallery order follows file name (ordinal, case-insensitive).

| Prefix / set | Contents |
|--------------|----------|
| `alpine-lake-*`, `glass-rose-*`, `pier-*` | Abstract / scenic **light–dark pairs** (`name-light.ext` ↔ `name-dark.ext`, same folder) |
| `solid-*` | Flat colors (1920×1080): black, charcoal, dark-gray, white, soft-gray, navy, teal, warm-sand |
| `turkey-*` | City photos (toward end of list): Ankara Anıtkabir, Nevşehir fairy chimneys, İstanbul Yavuz Sultan Selim Bridge |
| `wharfbar-*` | Brand mark PNGs |

**Pairing and theme:** When a pair member was last applied from the island hub, WharfBar remembers the path in `island.lastHubWallpaper` and switches to the matching variant when the **resolved** app theme changes (Appearance light/dark, or Windows + WharfBar in **system** theme). Solids, `turkey-*`, and unpaired brand PNGs have no sibling — theme changes leave them alone. The gallery still lists light and dark as separate thumbnails; pairing is backend-only. See [`docs/05-theme-windows-wallpaper.md`](../../../docs/05-theme-windows-wallpaper.md).

AI-generated art and photos are project defaults; do not treat Downloads or external notes as the source of truth — keep new defaults here.

## Size budget

These files ship **inside the download** (`artifacts/release/*.zip` and the installer payload), and JPEG
data does not compress further under Inno's LZMA — every megabyte here is a megabyte in the release.
Keep the whole folder at **≈7 MB** (`installer/build-release.ps1` warns above 10 MB) and each photo
below **1 MB**; the current set is 6.4 MB, of which 6.1 MB is the 13 photos.

Photos are stored at their **native 2752×1536** in 4:4:4 JPEG at `-q:v 3` (≈ PSNR 38–44 dB against a
lossless source, i.e. no visible difference on a desktop): the previous q100 exports were 5× larger
for no visible gain. Re-encode a new photo with:

```powershell
ffmpeg -i original.jpg -c:v mjpeg -q:v 3 -pix_fmt yuvj444p -huffman optimal -map_metadata -1 out.jpg
```

No ffmpeg at hand? `System.Drawing` at quality 88 in a throwaway PowerShell script is close enough
(~1.2 MB / 38.6 dB for the same photo), but prefer the command above.

Do not commit PNG screenshots, q95+ exports or >1920p upscales here; the flat `solid-*` swatches are
generated 1920×1080 and stay ~32 KB each.
