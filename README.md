# SMP

A skinnable player for Spotify and your own music: a small pop-out controller for Windows that wears classic Windows Media Player skins.

<p>
<img src="docs/skin-rusty.png" alt="The Rusty skin, with bars moving to the music" height="260">
<img src="docs/skin-anemone.png" alt="The anemone skin" height="260">
<img src="docs/skin-claw.png" alt="The claw skin" height="260">
<img src="docs/skin-utomjording.png" alt="The Utomjording skin, with a visualiser" height="260">
</p>

*Skins shown: Rusty, anemone, claw and Utomjording. They belong to their makers and don't come with SMP.*

## What it does
- Loads Windows Media Player skins (`.wmz`) and makes their buttons, sliders, playlists and visualisers work.
- Plays, pauses, skips and seeks in the Spotify app on your PC. After linking Spotify it also likes songs, sets the volume, shows and changes what plays next, plays on your other devices, and searches Spotify and your library.
- Plays your own music files (mp3, flac, m4a, wma, wav, ogg), with a ten-band equaliser, crossfade and volume levelling. Those effects work on your own files only, not on Spotify.
- Shows visualisers: remakes of the classic ones, 491 MilkDrop presets, and presets you add.

## What you need
- Windows 10 (version 2004 or later) or Windows 11, 64-bit.
- The Spotify desktop app, to control Spotify.
- Spotify Premium, only if you want to link Spotify.
- Microsoft's WebView2 Runtime. Windows 11 has it; the installer tells you if it is missing.

## Install it
1. Download `SMP-Setup.exe` from the [Releases page](https://github.com/epsis/SMP/releases).
2. Open it. Windows will probably say "Windows protected your PC", because SMP has no paid certificate. The release page gives the file's SHA-256, so you can check that you have the same file.
3. If you trust it, click **More info**, then **Run anyway**.
4. Click **Install**. It is installed for you only, without an administrator password. SMP is then in the Start menu.

To remove it: Windows Settings > Apps > Installed apps > SMP.

## Get skins
SMP comes without skins. The setup guide in SMP links to sites that have them, such as the [Internet Archive's collection](https://archive.org/details/windowsmediaplayerskinscollection) and the [Windows Media Player Skins Archive](https://wmpskinsarchive.neocities.org/). Drop the `.wmz` files on the SMP window to add them.

Right-click a skin for its menu. Hold Ctrl and turn the mouse wheel to resize it.

## Link Spotify (optional)
Playing, pausing, skipping, skins, visualisers and your own music work without this. Linking needs Spotify Premium and a free Spotify app ID of your own, because Spotify lets an app made by one person serve only a few people.

1. Open [Spotify's developer dashboard](https://developer.spotify.com/dashboard) and log in.
2. Click **Create app**. Any name and description will do.
3. Under "Redirect URIs", add exactly `http://127.0.0.1:8888/callback`.
4. Tick **Web API**, then save.
5. Copy the app's **Client ID** into SMP (the setup guide, or Options > Account) and sign in. SMP never needs the client secret. Don't give it to anyone.

## Visualisers
Click a skin's visualiser button, or choose one under Customise > Visualisers. You can add MilkDrop presets (`.milk`) and try Winamp visualiser plug-ins (`vis_*.dll`), though few have been tested. Plug-ins are programs, so add only ones you trust. Microsoft's own visualisers don't come with SMP: Alchemy is used from your own copy of Windows.

## Something doesn't work?
[Report it](https://github.com/epsis/SMP/issues/new/choose). Everyone can read reports, so leave out private details.

## Privacy
SMP keeps its data on your PC, and its developer receives nothing. It talks to Spotify (if you link it) and to GitHub (to look for a new version, which you can switch off). See the [privacy policy](PRIVACY.md) and the [terms](TERMS.md).

## Build it yourself
Needs the .NET 10 SDK on Windows.

    dotnet run --project src\SkinPlayer

- `src/SkinPlayer`: the program (C#, WPF). `Engine` holds the skin engine (JavaScript, shown in WebView2), `ThirdParty` the work of others.
- `tools/Installer`: `bash tools/Installer/build.sh` builds `dist/SMP-Setup.exe`.
- `tools/SkinLab`: a development tool that presses everything in a skin and reports what doesn't work.
- `ENGINE-NOTES.md`: how the skin engine works, and why.

## Credits and licence
Copyright © 2026 epsis. SMP is free software under the [GNU General Public License, version 3](LICENSE.txt). It comes without any warranty.

- butterchurn, butterchurn-presets and milkdrop-preset-converter by Jordan Berg (MIT), and the many makers of the MilkDrop presets.
- Microsoft Edge WebView2 and .NET. All licences: [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

Not affiliated with or endorsed by Spotify or Microsoft. Windows Media Player is a trademark of Microsoft.
