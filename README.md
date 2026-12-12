<div align="center">
  <img src="src/icon.ico" width="128" alt="Resona Logo">
  <h1>Resona</h1>
  <p><b>A modern Windows local music player designed for seamless library management, music downloading, auto-tagging, lyrics & cover fetching, syncing with a friend to listen to the same track, AI playlist prompts, an equalizer, EN/FR support & more.</b></p>
  </div>

<div align="center">
  <video src="https://github.com/user-attachments/assets/d223fa71-47e9-4723-bdf0-acb9b331ecfb" width="100%" controls></video>
  <br>
  <sub><i>Video heavily compressed for GitHub, so quality is reduced.</sub>
</div>

<br>

<details open>
<summary><b>Screenshots</b></summary>
<br>
<div align="center">
  <img src="images/Visuel-App-Themes.png" width="100%" alt="Resona themes preview">
  <br><br>
  <img src="images/Visuel-App-Themes-2.png" width="100%" alt="Resona themes preview 2">
</div>
</details>

---

## Features

* **Modern Design:** Beautiful WinUI 3 interface with support for 3 backdrop materials: Solid Color, Acrylic, and Mica.
* **Listen Together:** Connect with friends and listen in sync, up to 10 people at once. Everyone can share music with the others in real time.
* **Online Search & Download:** Search for music online and download tracks directly from the app into your library.
* **Auto-Tagging:** Identifies tracks using acoustic fingerprinting (Chromaprint/fpcalc) and text search across several music databases (MusicBrainz, iTunes, Deezer...) to fetch accurate metadata (artist, title, album, year). You can pick the right match from the list of search results, edit the fields by hand, and optionally write the tags directly into the audio file.
* **Cover Art Fetching:** Automatically retrieves high-quality covers online.
* **Mini Player:** A compact, always-on-top mini player mode for controlling playback while you work.
* **Normalization:** LUFS-based loudness analysis for a consistent perceived volume between tracks.
* **Synchronized Lyrics:** Automatically fetches and caches synchronized lyrics via [LRCLib](https://lrclib.net), complete with a built-in translation option.
* **Artist Biographies:** Automatically fetches and displays artist biographies and information online.
* **Audio Processing:** Built-in 10-band graphic equalizer with presets to fine-tune your audio experience, and seamless crossfading between tracks.
* **Playlist Management:** Full support for M3U and M3U8 import/export, and smart playlists built from dynamic rules (genre, year, date added, play count, favorites, BPM, mood...) that update automatically.
* **Discord Rich Presence:** Automatically showcase the track you are currently listening to on your Discord profile.
* **AI:** Provides prompts to AI models to generate playlists (suggest tracks), and offer deep insights into your music collection.
* **Bit-perfect Playback:** Uses NAudio (with an option to activate WASAPI Exclusive mode to bypass the Windows mixer for pure, unaltered sound).
* **Language:** Available in English and French. The interface auto-adapts to your OS language.

---

## To-Do List

Here is a big list of features and ideas I'd like to add to Resona. It is simply everything that comes to my mind, so I might not do all of it, and the order doesn't mean anything.

> **Note:** A checked item means it is already implemented internally and will be released in the next update.

<details>
<summary><b>Click to see what's planned</b></summary>

<br>

- [x] Add a right-click menu on the large central cover
- [x] Adapt Discord Rich Presence to Listen Together, and fix the timer still running while inactive
- [x] Be able to resize covers when adding them if they are not square
- [x] Listen Together with more than 2 people (max 10)
- [x] Together no longer requires a Cloudflare server or doing it manually each time. Simply add each other as friends (the status indicator for friends is relayed through a free online relay that contains no information other than this. It is encrypted)
- [x] Make the normalization target adjustable (-14 LUFS by default)
- [x] Improvements to Audio Downloads
- [x] Removed the autotag enhancement option and added a result selector
- [x] Improve performance
- [x] Various improvements and fixes

</details>

---

## Disclaimer

This application was fully coded by AI. Since no other audio player on the market currently offers this blend of modern design, and all these handy features, this AI-generated solution fills the gap.

> [!NOTE]
> The day a human developer creates a similar open-source application with equivalent or superior quality, development will be stopped to prioritize human creation.

---

## Security & Permissions

Since this is AI-generated code, transparency is key:

* **No Administrative Privileges:** This application explicitly runs with standard user permissions (`asInvoker`). It does not require, nor will it ever ask for, Administrator privileges to run.
* **UAC Safety Indicator:** If the application ever prompts you with a Windows UAC (User Account Control) warning asking for admin rights, close it immediately—that means the binary has been altered or compromised.

---

## Built With

* **C# / .NET 11**
* **WinUI 3 (Windows App SDK)**
* **NAudio** - Core audio playback engine
* **TagLibSharp** - Metadata extraction
* **SQLite** - Local library caching

---

## How to Build and Run

1. Open `Resona.csproj` (or the solution file) in **Visual Studio**.
2. Ensure you have the **.NET Desktop Development** workload and **Windows App SDK** component installed.
3. NuGet packages will restore automatically.
4. Select the target platform (e.g., `x64`).
5. Press **F5** to build and launch!

---

## Cache & Application Data Locations

Resona stores its configuration, library cache, and downloaded assets inside your Windows user local directory.

* Main Application Directory:
```
%LOCALAPPDATA%\Resona\
```
*(Equivalent to: `C:\Users\<YourUsername>\AppData\Local\Resona\`)*

Inside this folder, you will find:
- `library_cache.db`: The SQLite database that allows instantaneous app launches. It caches your library's audio metadata, custom user playlists, and all fetched synchronized lyrics to avoid redundant network requests.
- `Covers\`: A directory containing all the cached album art. Resona generates unique album hashes to ensure only one image is saved per album (instead of one per track), saving significant disk space.
- `settings.json`: Your saved preferences, UI states, and configuration (language, theme, equalizer presets, etc.).
- `ai_backup.json`: Backup data for AI-generated playlists and insights.
- `backups\`: Automatic safety backups (`before-import-*.zip`) created before each import; the 5 latest are kept.
- `PlaylistCovers\`: Custom playlist covers restored from an imported backup.
- `fpcalc\`: Contains the Chromaprint fingerprinting executable used for the auto-tagging feature.
- `logs\`: Contains `resona.log`, the error log. It can be viewed, copied or cleared from the Settings page.
---

## Uninstall

**If you used the installer:** uninstall Resona from the Windows **Settings > Apps > Installed apps** list. Your data (library cache, settings, covers) is kept, see the last step below to remove it too.

**If you used the portable zip:**

1. Exit Resona (right-click the tray icon → **Quit** or close the app).
2. Delete the application folder containing the `.exe` file.

In both cases, to also remove your data (cache, settings, logs), delete this folder:
   - `%LOCALAPPDATA%\Resona`
