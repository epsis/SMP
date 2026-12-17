# Skin engine notes

How SMP shows Windows Media Player skins (`.wmz`) and drives Spotify with them.

## Parts
| File | Job |
|---|---|
| `Skins/SkinPackage.cs` | Reads the `.wmz` into memory. Nothing is unpacked to disk. |
| `Skins/SkinSession.cs` | One loaded skin: its windows, saved preferences, and messages to and from the player. |
| `Skins/SkinWindow.cs` | One view: a borderless see-through WPF window around a WebView2, plus the right-click menu. |
| `Skins/ISkinPlayer.cs` | What a skin needs from a player. `SpotifyBridge` is the real one, `DemoPlayer` a pretend one for tests. |
| `Engine/engine.js` | Runs in the web view: parses the skin, draws it, runs its scripts, and stands in for WMP's `player` object. |
| `Skins/SkinTester.cs` | Developer tool, see Testing. |

Each view gets its own window and its own engine, as in WMP. Views talk to each other through `theme.savePreference`,
which the session passes on to every window.

## Safety rules
- A skin can only load files from its own `.wmz`. It can't reach the network or the disk.
- A skin can only control Spotify (play, skip, volume...) within 1.5 s of a click or key press, so a skin that starts
  playback or resets the volume while loading can't do it to Spotify.
- Double-clicks are recognised by the engine (`secondPress`). WebView2's WPF control sends the second press twice, so the browser's own
  `dblclick` hardly ever comes. Test clicks with `--play "real x y clicks ms"`, which goes through WPF; `click` and `dbl` skip that part.
- `player.launchURL` only opens http/https links, and only after a click.

## WMP behaviour worth knowing
- Definitions are only roughly XML: missing spaces between attributes, repeated attributes, odd nesting. The parser is hand-written and forgiving.
- Text files come as UTF-16, UTF-8 or Windows-1252. Two skins have damaged zip headers, so the zip directory is read directly.
- Names are case-insensitive for WMP objects and elements, but not for the script's own variables.
- `wmpprop:` is a live value (checked 10 times a second), `jscript:` is worked out once at load, `wmpenabled:` follows whether a command is available.
- Inside an event attribute, plain names such as `value` or `down` mean the element's own properties first.
- A negative `zIndex` draws behind the parent's picture, showing through its transparent parts (Headspace's screen).
- A `subview` whose own `zIndex` is lower than that of the `subview` it sits in also goes behind that one's picture. Shutters rely on it: the
  still picture is numbered just below the moving one it belongs to. Only panels do this; buttons inside a panel stay on top.
- A playlist was a real window in WMP, so it is always in front of the skin's pictures, whatever its `zIndex` (`layLists`).
- The visualiser and video only show inside the skin's outline, holes included, or inside a one-colour stencil panel (`cutScreens`).
- Layouts are drawn up for the size in the file. If that is below `minWidth`/`minHeight`, the view is stretched from there after loading.
  Stretched sizes may go below zero for a while, so that growing back ends up right.
- `onResize` also comes once after loading and when a script changes the size.
- Skins set the same animated picture over and over (clock digits). That only restarts the animation after a pause of 1.5 s.
- `loop` in a GIF is the number of times it plays. Frames without a delay last 30 ms. When drawing runs late, frames are skipped.
- `WMPImage_AlbumArtLarge`/`Small` as a picture name means the current album art.
- A view without `scriptFile` uses the script named like the `.wms`.
- Many volume sliders un-mute as soon as the volume changes, so a muted player still reports its old volume.
- Skins write the position into the seek slider all the time; that is ignored while the user holds it and for 0.9 s after.
- Buttons that are always disabled are only pictures: clicks go through them.
- `transparencyColor` makes a colour see-through; `clippingColor` cuts that area out of the element and everything in it.
- `buttongroup`: pixels outside the mapped buttons are not drawn unless `showBackground` is true.
- Slider pictures keep `borderSize` pixels at each end and stretch (or tile) the middle.
- `customSlider`: `image` is a strip of frames, across or down; the grey level in `positionImage` gives the value at each point.
- Some skins never declare their magenta background, so exact magenta is always see-through.
- Animated GIFs play from when they are first drawn, set again or shown again, and stop on their last frame (many skins open "shutters" this way).
- A missing preference reads as `--`.
- The first view loads first. Skins often use it as a splash or a hidden controller, then switch with `theme.currentViewID` or `theme.openView`.

## Differences from WMP
- Stop pauses Spotify and goes back to the start. Loop means repeat all.
- Equaliser, sound effects, balance and play speed work on your own files only (see Pub4); Spotify offers no way to change its sound. Video settings are remembered but change nothing.
- Spotify's videos can't be shown: Windows and Spotify's API only hand out a still picture. The video area shows that, unless a visualiser is in the same spot.
- Mute turns Spotify down to 0 and back, because Spotify has no mute.
- `TWEAKS` in engine.js holds the few fixes meant for one skin only (QuickSilver, Ice).
- The video area shows album art. `imageSourceWidth` is always 0, so skins don't switch to video by themselves.
- Playlists show the current song, queued songs and what follows. The order can't be changed. File open dialogs, libraries and CDs do nothing.

## Upcoming songs (`Spotify/UpNext.cs`)
- Spotify's queue endpoint gives about 20 songs, queued ones first, without saying which are queued. They are told apart by comparing with the
  songs of the album or playlist (read once, kept for 30 minutes, at most 1000 songs). Liked Songs are checked with `me/library/contains`.
- Since February 2026 Spotify only lists the songs of playlists the user owns or helps with, at `playlists/{id}/items`, and needs the
  `playlist-read-private` permission. For other playlists a song only counts as queued when it is seen appearing in front of the others.
- Likes: `Likes` asks about 40 songs at a time and keeps answers for 5 minutes. Episodes and local files can't be liked and get no heart.
  Right after a song change the bridge doesn't know the new song's address yet (`_uriIsOld`); until then liking is off.
- The heart next to a title (`titleAt`, `showHeart`) appears on any text that contains the song title, unless something covers it or a
  slider lies below it. `LikeHotkey` is Ctrl+Alt+L. Both can be switched off in the menu under "Like options".
- Double-click: a song of the album or playlist is started there (`me/player/play` with an offset). The next song and queued songs are
  reached by skipping through Windows' media controls, which costs no Web API calls. The log says which way was used.
- The list is read again on track change, 0.7 s after shuffle changes (and once more if it looks the same), every 30 s while a playlist
  is on screen and music plays, and when the mouse moves over it.

## Size, gallery and settings
- The whole skin is scaled with WebView2's `ZoomFactor`, so positions inside the engine stay the same at every size. Kept per skin as `$zoom`.
- Previews are made by opening each skin off screen with the pretend player (`SkinThumbs`), and are kept in `thumbs` under the file's hash.
  Raise `SkinThumbs.Version` after engine changes that alter how skins look.
- A rough picture (`QuickPicture`: the main view's pictures stacked, no scripts) is shown at once; `SkinLibrary` replaces it with the real one.
  One at a time in the background after start-up, up to four at a time while the gallery is open, those in view first.
- While a preview is made, the engine's clock runs 8 times faster (`speedUp`), so opening animations are over sooner.
- `settings.json` holds the skin folders and the last skin, which comes back at the next start. Holding Shift while starting skips that.

## Visualisers

| File | What it does |
|---|---|
| `Visuals/AudioFeed.cs` | Listens to Spotify's sound through Windows' process loopback (Windows 10 2004 or later), or to everything the PC plays if that isn't available. Keeps only the latest 2048 samples, levelled, and puts them in memory that the pages can read. Runs only while a page says `vizAlive`; stops 6 s later. |
| `Visuals/VisualLibrary.cs` | The list: remakes, originals, presets from the user's folders, the 491 bundled ones. Also favourites and the small pictures. |
| `Engine/viz.js` | Draws. `SkinViz.Screen` is one place on screen; `show(id)` and `frame(now)` work the same for all kinds. |
| `Engine/chooser.*`, `VisualGallery.cs` | The window "Choose a visualiser". |
| `Visuals/Originals.cs`, `Visuals/Sandbox.cs`, `Helper/VisHelper.cs` | Microsoft's own visualiser files, run apart from the app. |

Names: `classic/Bars/Scope`, `milk/starter/<name>`, `milk/mine/<path in the folder>`, `film/alchemy/0`, `film/3d/0`–`4`.

- **MilkDrop** presets run through Butterchurn (WebGL). `.milk` files are translated when opened; nothing is written beside them. The page has no way to the internet.
- **`Engine/milk.js`** puts brackets around all shader maths before the converter sees it: version 0.1.2 reads `a*b + c` as `a*b && c` otherwise, and such presets come out as one flat colour. Don't remove it without testing that.
- The bundled presets are 491 of the package's 504. Two stop with an error and eleven stayed black here. `ThirdParty/starters.zip` also holds their small pictures.
- **Remakes**: Bars, Battery, Ambience and Spikes are drawn by our own code, after the idea of WMP's. Nothing of Microsoft's is in the app.
- **Originals**: Alchemy from Windows' `mpvis.dll`, and 3D Alchemy from `mpvis3d.dll` when that very file (checked by SHA-256) is in a visualiser folder. Other `.dll` files are never loaded. Windows' Bars and Battery can't be created outside Media Player.
- **The helper** is a 32-bit program that the app writes to `%LOCALAPPDATA%\SkinPlayer\visualiser-helper`. It runs in an AppContainer named `SkinPlayer.Visualisers` without capabilities: no network, no reading of the user's files, no writing anywhere, no other programs, at most 512 MB. It ends when no page shows its pictures. If it crashes or hangs (5 s), the first remake is shown instead. `Sandbox.Unregister` removes the AppContainer's registration.
- **What skins see**: `currentPreset` is the place in the list that next and previous go through: the favourites, or everything if there are none. The user's choice for a skin is kept in its preferences as `$viz` and wins over what the skin saved itself. Until something is chosen, a skin gets the effect it asks for.
- `butterchurn`, `butterchurn-presets` and `milkdrop-preset-converter` are by Jordan Berg, MIT licence: `ThirdParty/LICENCES.txt`. The bundled presets are by their own authors, whose names are in the preset names.
- `.avs` presets and Winamp's `vis_*.dll` aren't supported.

## Customise window (`Customise.cs`, `Importer.cs`)

One window with two tabs: the skin chooser (`SkinGallery`, now a panel) and the visualiser chooser (`VisualGallery`, a panel
with a composition web view, so that dropped files reach WPF). "Choose skin…" and "Choose visualiser…" open it on their tab.

Files dropped anywhere on it, or chosen with "Add…", are sorted by type, not by the tab they land on:
- `.wmz`, a `.wms` with its folder, or a `.zip` holding a skin or `.wmz` files: checked by opening them as a skin, then copied into the first skin folder.
- `.milk`, folders or `.zip` packs of them: checked (text with at least five `name=value` lines), copied into the first visualiser folder; a pack keeps its own sub-folder and pictures.
- `.avs` goes to `Visualisers\AVS`, a 32-bit `.dll` to `Visualisers\Plug-ins`. Both are only kept: nothing runs them yet.
- Nothing is overwritten. The same file again is "already there"; a different file with the same name gets " (2)". Zip paths can't leave the target folder. Limits: 300 MB a file, 600 MB unpacked, 20,000 files.
- A note per file says what happened. The new skin or preset is selected, so its preview is made first.

Test: `SkinPlayer.exe --customise <output folder> "add C:\a.wmz|C:\b.zip; wait 3000; tab visualisers; js …; shot name; skin"`.

## Pressing the window

Pressing a visible part that doesn't react moves the window, as in WMP, even when the skin marks that part `passThrough` and
nothing lies beneath it (`seeThrough` in `hitIn`). T3 Skynet, Disney Mix Central, QuickSilver, Project Gotham Racing 2, Plus! Mecha,
HueShifter and Professional had such parts.

## Browsing Spotify (`Spotify/Browse.cs`, `Engine/browse.html|js`, `BrowseWindow.cs`)

One page, shown two ways: as a "Browse" tab in skin playlists at least 220×150 (an iframe that takes the playlist's colours and is
see-through over its picture, asking through the skin page: `browseAsk` → host `browse` → `browse` answer), and as the Browse
window ("Browse Spotify…" in the right-click menu), which opens beside the skin and moves with it when windows are locked.

- Library: playlists (`/me/playlists`), Liked Songs (`/me/tracks`), saved albums (`/me/albums`), followed artists (`/me/following`, cursor),
  recently played. Search: songs, albums, artists, playlists, 10 at a time (Spotify's limit since Feb 2026), typing waits 400 ms.
- Albums list their songs, artists their albums (10 at a time), playlists their songs when Spotify allows; otherwise a note and "Play".
- Double-click plays: a song inside its album or playlist (`context_uri` + `offset.uri`), elsewhere the list from that song on (`uris`);
  albums, playlists and artists play whole. "+" or the right-click menu queues (`POST /me/player/queue`); for albums and playlists
  each song in turn, 150 ms apart, at most 50. Hearts use `/me/library`.
- Answers are kept 60 s (library) or 15 min (search, albums, artists); ⟳ asks again. Covers come through the app (`/cover/…`,
  only from Spotify's picture servers), as pages can't reach the internet.
- Needs the scopes `user-follow-read` and `user-read-recently-played`: sign out and in again once.
- Tests use `DemoBrowse` (made-up library); `--play` steps `browse`, `bjs <script>`, `bshot <name>`, `done`.

## Lock windows

"Lock windows" (per skin, `$lock`) moves all of a skin's windows, and the Browse window, by the same amount as the one being
dragged (`SkinSession.Moved`, positions in real pixels via `Place`). Test step: `nudge <dx> <dy>`, `lock on|off`.

## Resizing

Moves only record where the mouse is; once a frame the size is applied, then every `jscript:`/`wmpprop:` value is worked out
again at once (`refreshBindings`), not at the next timer tick. Parts aligned right/bottom/stretch/center are placed from where they
started and how big the window was then, so quick moves can't add up to a drift. The real window grows in 400-pixel steps while
dragging (see-through spare) and takes its exact size on release. Checked: 154 resizable windows of 83 skins, fast random drags
then back, pictures equal to before (apart from animations).

## Queue held by SMP (`Spotify/HeldQueue.cs`)

Spotify's API can add to its queue but not reorder or remove, so songs queued from SMP (Browse "+", "Queue all") are held
by the app (saved in `queue.json`) and shown as "Queued in SMP": drag to reorder, × or Delete to take out. One is handed to
Spotify (`POST /me/player/queue`) when the song playing has 12 s left, or just before Next, but only once Spotify's own queue is
empty (that plays first, so it is shown first). One hand-over per song; paused songs hand nothing over; refused hand-overs stay held
and are tried again 5 s later. Double-clicking any song in Up next starts it in one request (`UpNext.PlayDirectAsync`: inside its album or playlist when it belongs to it, else on its own), never by skipping, so both queues stay; a held song is then taken off the list. Not seen: Next pressed in the
Spotify app itself in the last 12 s (that song then goes one later). Test steps: `left <s>`, `pause`, `resume`, `next`,
`offline on|off`, `held`.

## Without the Spotify app on this PC

When Windows has no Spotify media session but the user is signed in, the state comes from `GET /me/player` (every 4 s while
playing, 15 s otherwise) and the controls go through the Web API (play, pause, next, previous, seek). "Play on" lists
`/me/player/devices` and moves playback (`PUT /me/player`). No sound reaches this PC then, so visualisers move to the demo tune.
"Start Spotify with SMP" (on by default) opens the app minimised at start (`SpotifyLauncher`; not in test folders).
`--apicheck <file>` runs these requests against made-up answers.

## Resizing outside the window

While resizing, the app follows the mouse itself once a frame (`FollowMouse`, cursor position and button state) and sends
`resizeMove`/`resizeEnd` with physical-pixel distances; the page turns them into skin units with `devicePixelRatio`.

## Jumping to a queued song (`Spotify/Rejoin.cs`)

Starting a song with `uris` makes Spotify leave the album or playlist. So a held song is normally queued in Spotify and reached
with one Next (Spotify's own queue empty), which keeps the playlist. When that isn't possible (Spotify has songs of its own
queued first, or the song chosen is one of those), the song starts on its own and `Rejoin` remembers the playlist and its song
that was due next: when nothing is queued any more it queues that song ~12 s before the end, and as it starts moves playback
into the playlist at the same place (`PUT /me/player/play` with context, offset and position). Next on the last queued song goes
there at once. Forgotten when the user starts anything else. The song due next follows shuffle (it is the next one Spotify listed).

## Options and text size

The Options page (`OptionsPage.cs`, in the SMP window) holds every setting that isn't about choosing skins or visualisers: account, starting Spotify, which queue
(SMP's, or Spotify's own as before Vis4; switching moves the held songs over), likes, text size (Small 0.9, Normal 1,
Large 1.15, Larger 1.3, plus a per-skin `$text`), the defaults for Always on top and Lock windows, and visualiser cycling.
In skins the size multiplies text and list fonts (`S.text`); text that would then overflow its width or height shrinks back,
never below the skin's own size. Browse (tab and window) is zoomed by the size instead (`setText` in browse.js), live.

## Testing
    SkinPlayer.exe --test <skin.wmz or folder> <output folder>
    SkinPlayer.exe --play <skin.wmz> "click 10 20; drag 1 2 3 4; wait 300; shot name; screen name" <output folder>

More `--play` steps: `use <view>` (work on another window), `tap <id>` or `tap ~<regex>` (click something wherever it is; add a number from 0 to 1
for sliders), `js <code>` (`¦` stands for `;`). `js watchFrames(4000)` followed later by `js JSON.stringify(window.frames_)` measures animations.

    SkinPlayer.exe --gallery <output folder>

makes all previews and photographs the skin chooser. `--play` also knows `zoom 1.5`, `wheel x y amount` (with Ctrl) and `dbl x y`, `song n` (double-click row n), `heart [n]` and `hotkey`. Run steps with real clicks one skin at a time: parallel runs steal each other's focus.

    SkinPlayer.exe --visuals <output folder> "wait 4000; js chooser.pick('classic/Bars/Bars'); shot name"

opens the visualiser chooser; `tone` plays a very quiet chord to listen to and `crash` ends the helper. `--sound <file>` checks the listening with a quiet tone, and
`--originals <folder>` photographs Microsoft's originals.

Both use the pretend player and never touch Spotify. `--test` saves a picture of every view and a `report.txt` listing script errors and
unknown members. Set `SKINPLAYER_DATA` to another folder to keep test logs apart from the real ones.

`SkinPlayer.exe <skin.wmz>` opens the app straight into a skin.

## Known gaps
- Many skins' scripts call functions or buttons that don't exist in their own files ("... is not defined" in the log). The rest of the skin carries on.
- Unknown members seen: `player.currentEffectType`, `player.playlist`, `equalizerSettings.normalization`, and the typo `gainLeve110`.
- PowerToys works on the Library and on playlists of its own (Lib7); "Place all content in ordered playlists" fails by its own mistake.
- xXx has a small green strip at the bottom. Sports' visualiser lies outside its frame, so it isn't shown.
- Pictures inside `buttongroup`s don't animate.

## The SMP window

`Customise.cs` is the one SMP window, with four pages: Now playing (the panel of `MainWindow.xaml`, which is moved
there; `MainWindow` itself is never shown and keeps the logic), Skins, Visualisers and Options. Every way in (the right-click
menu's Customise…, Options… and Back to main window, and starting with no skin) brings the same window forward on its page.
Files can be dropped anywhere on it. Size, place and page are kept in settings.json (put back on a screen if that screen is
gone). With no skin open it is the program: closing it quits, Escape only minimises it. `--window <folder>` and
`--window2 <folder>` draw its pages off screen.

## Visualisers kept in their place
A visualiser (`effects`) is cut, in `cutScreens()`, to every ancestor subview's shape (its `transparencyColor`
region) and to every `overflow: hidden` box above it, not only to its own box. A negative-zIndex visualiser normally
goes under its parent's picture; when that picture is solid where the visualiser's centre is (Bionic Dot's round
screen frame: zIndex -15 inside a framed subview), `inShape()` sets `overPicture` and it goes above the picture,
still cut to the shape. Bionic Dot's bug was the magenta corners of `visMask` not cutting the visualiser, so a black
box sat over the player.
Check: every skin shot with the visualiser shown and hidden (`visibility: hidden`), pixels that differ outside
the effects boxes counted. All 85 skins: no visualiser pixels outside its box; the only differences outside are
the scrolling title and the clock, which move between the two shots.

## Queue: Remove all
"Remove all" in the "Queued in SMP" group heading (every skin's Up next, the Now playing tab), and in the
right-click menu of a queued song (with "Remove <song>"). No question first; "Undo" for 5 s puts them back in front
(`HeldQueue.Clear` / `UndoClear`). Songs queued in Spotify itself can't be taken out by any app (no Web API call).

## Resizing every window
WMP made some views resizable (they get a new layout, `startResize`); every other skin window is now scaled by its
right or bottom edge (the resize cursor shows within 6 px, not over a button there), or "Size ▸ Resize this window…"
(follows the mouse until a click). The window keeps its shape; its own scale is remembered per view in the skin's
prefs as `$scale:<view>` on top of the skin's Size ("This window back to the skin's size" undoes it).
Tester: `post <json>` sends an app message; `menu x y <start of item>` clicks a menu item.

## Browse: bars tuck away
Scrolling the list down 40 px tucks the search bar (in a skin also the library buttons and the playlist's
"Up next | Browse" tabs, via `parent.browseTucked`) and shrinks the heading; scrolling up 30 px or reaching the top
brings them back. Never while the search box has focus or a menu is open.

## Like album
Albums are saved in the library with the same `PUT/DELETE me/library?uris=` as songs, and `me/library/contains`
answers for songs and albums together (40 a time, cached 60 s; cleared on a change). Hearts on album rows (search,
artist pages, saved albums) and in an album's heading; right-click "Like album / Remove album from library". For the
song playing: "Like album "…"" in a skin's menu, and a heart beside the album name on the Now playing tab; the
bridge asks once per album, not per song.

## Corners, previous searches, live Browse colours (Vis11)
- Skin windows resize from all four edges and corners (corners catch within 14 px, edges 6 px), with the matching
  diagonal cursor; never over a button. Scaling from the left or top keeps the right or bottom side in place
  (`scale` carries `dir`; SkinWindow moves the window by the size change). Note: `CURSORS` already exists in
  engine.js for skin cursors, so the edge ones are `EDGE_CURSORS`.
- Browse's search box no longer shows the browser's own (Windows-looking) list of earlier entries
  (`autocomplete="off"`). Its own "Previous searches" (localStorage `browse.recent`, 8 kept) show above the
  heading while the box has focus, as rows in the page's (or the skin's) colours, each with a × to forget it.
  Saved when a search finds something; while typing the longer text replaces the shorter.
- The Browse tab's colours: `setColors(fg, bg, see)` in browse.js; the playlist's redraw (which comes with every
  colour or background change) passes them on when they differ (`browseColours`).
- "Show more" is gone: the next page loads when the list is scrolled within 120 px of its end (searches too), one
  page at a time, and again if the list doesn't fill its space yet.
- (Vis12) Previous searches float as a drop-down right under the search box (inside `header`, over the results, an
  opaque `--solid` colour worked out from the skin's text colour when the playlist is see-through). Shown only while
  the box has focus; hidden on blur, Escape, a click elsewhere, choosing an entry, Enter or a Songs/Albums/… button.

## Setup guide, start-up and quitting (Setup1)
- `SetupWindow`: Welcome → Link Spotify (the usual sign-in; "Try again" / "Skip for now") → Get skins (three download
  sites, `SetupWindow.Sources`; drop zone, Add skins…, Open skins folder) → Choose a skin (the gallery). Setup is done
  (`Settings.SetupDone`) once the chosen skin is on the screen. Existing profiles with a LastSkin count as set up.
  Options > "Run setup again". Test: `--setup <folder> <skin|skin>` (pretend sign-in, first try fails).
- Start: setup when not done; else straight into the last skin; the Skins page only when there is none or it fails.
- Closing the skin (its own close, Exit) ends SMP; a skin that never showed opens the Skins page instead.
  Closing the last window (SMP window, skinless player, setup) also ends it. "Also close Spotify when Skin
  Player exits" (on by default) asks Spotify's windows to close (WM_CLOSE), nothing is killed; in a test folder it
  only logs.
- Tabs: Skins, Visualisers, Options. The old Now playing page is the "skinless player" (Options), a window of its own
  holding MainWindow's controls. Add… per tab; the drop tip at the bottom, per tab.
- Folders: `Settings.AppSkins` / `AppVisualisers` = "Skins"/"Visualisers" beside SkinPlayer.exe, or
  %LOCALAPPDATA%\SkinPlayer\... when that can't be written to; listed first (added files go there); other folders stay.
  Empty folders of other copies of the program are dropped from the lists.
- Skin favourites: `SkinCard.Favourite` (Settings.SkinFavourites), stars on cards and beside "Use this skin", filter.
- Visualisers: filters All / ★ Favourites / WMP / WinAmp (all MilkDrop presets, built-in and added); "My presets" gone.
- Skin right-click menu: Customise…, Browse Spotify…, Play on ▸, Options…, Size ▸, Exit (plus Remove … on a queued
  song). Always on top, lock windows and album art instead of a visualiser are in Options.

## Spotify browser window in the skin's look (Setup2)
- Menu item "Open Spotify browser…"; the window is titled "Spotify browser".
- engine.js `skinPalette()` (fg, bg, font, picture) from the skin's playlist, else from its first visible text; sent as
  `{t:'palette'}` on load, on list redraws and once a second when it changed. SkinSession.Palette → BrowseWindow →
  browse.js `applySkin`: uses the picture only when the text reads on its average colour (≥3.5:1), makes up a plain
  background when the skin has none, and keeps the usual look when the text wouldn't read (<3:1) or the skin offers
  nothing (e.g. Alienware Invader: no text or playlist). Selected rows use `--onhi` (dark text on light skins).

## Screens in a panel's hole; skin-coloured menu (Setup3)
- cutScreens: a panel's transparencyColor shape keeps a visualiser inside it only when at least a quarter of the
  screen lies on the panel. A screen sitting in a hole of the shape (Headspace's face, Vario) shows through; Bionic
  Dot (64% on its panel) stays cut. Before this, Headspace's visualiser was cut to 7% (since Vis10).
- Skins/SkinMenu.cs: the right-click menu and its submenus take SkinSession.Palette (the same as the Spotify
  browser): background, text, highlight, font; the usual Windows menu when the skin gives nothing or it wouldn't
  read (<3:1). Test menus open relative to the off-screen window, and the `menu x y` step saves menu.png and
  menu-size.png.

## Library: your own music (Lib1)
- Library/LocalLibrary.cs: Settings.MusicFolders (default Windows' Music folder; tests: SKINPLAYER_MUSIC or none),
  scanned in the background; tags and covers read by Windows (StorageFile music properties, thumbnail; folder.jpg /
  cover.jpg first), kept in <data>\library.json + library-art\ (path, size, mtime: a rescan only reads what changed);
  FileSystemWatcher for changes. Files are only read. No packages needed (WinRT).
- Library/LocalPlayer.cs: Windows.Media.Playback.MediaPlayer (mp3/flac/m4a/wma/wav; ogg/opus with Web Media
  Extensions), in Windows' media controls (media keys, Next/Previous handled).
- Library/MixedPlayer.cs: ISkinPlayer around SpotifyBridge (or DemoPlayer) + LocalPlayer; everything (skins,
  skinless player) uses it. Mixed queue: HeldQueue takes file:/// items; a file first in the queue isn't handed to
  Spotify; with <0.8 s left of Spotify's song, Spotify is paused and the file plays here (no blip of Spotify's next
  song). After files: next queued Spotify song (Next hands it over), else Spotify's context's next song (paused at the
  end) / resume (paused mid-song) / nothing (Spotify wasn't playing). Spotify started elsewhere >4 s after our pause
  takes over. AudioFeed.ListenToMe: visualisers listen to SMP's own process while a file plays.
- Library/LibraryBrowse.cs: browse protocol with "lib" requests: list albums/artists/songs/genres/folders, open
  lib:album:/lib:artist:/lib:genre:/lib:folder:<base64>, search, play (context continues), queue. MixedBrowse routes.
  Covers at /libart/<name>.
- browse.js: ?lib=1 = Library only (skin tab); the browser window has "Spotify" and "Your music" sections.
  engine.js: playlist tabs Up next | Browse | Library (el.browsing '' / 'spotify' / 'lib'); player.mediaCollection
  (getAll, getByAttribute/Author/Album/Genre/Name, getAttributeStringCollection) from the library (init "library",
  updates {t:'library'}); setting currentPlaylist to such a list, or playing such a media, sends cmd playLibrary.
- Tests: --libtest <dir> (makes tagged tone songs with Windows' encoder, checks pages and a mixed queue, muted),
  --libscan <dir> <music> (read-only scan report), play.sh with SKINPLAYER_MUSIC set, tester step `open <view>`.

## Lib2 / Lib3
- engine.js followsParent: an effects/video element sized "JScript:<its subview>.width/height" stays a live binding (WMP keeps it
  matching its subview as that stretches; 9 Series).
- MixedPlayer: queued files play next even when Spotify's "queued" marks are guesses (QueueIsSure false); a Spotify song handed
  over during this one (Held.HandedDuring) still goes first. Spotify moving on before its end was seen: the new song is paused,
  the file plays, then that song from 0:00. Back to Spotify (BackToSpotifyAsync) always from 0:00, waiting for Next to show.
  Up next while a file plays: queue, rest of the local album, then Spotify's upcoming ("Next from").
- SpotifyWebApi: 404 NO_ACTIVE_DEVICE on a me/player/* command → PickDeviceAsync (active, this PC's Computer device, last used,
  only one; starts Spotify and waits ~15 s) and the command again with device_id. Long 429 waits are kept in
  <data>\spotify-wait.txt across restarts; Browse says until when and serves older cached pages meanwhile. Queue re-read while
  a playlist is shown: every 30 s at most (was 8 s). Bridge Play with no media session starts Spotify and plays through
  Windows' media controls. Test: --apitest <dir> (pretend server).

## Lib4: fewer requests to Spotify
- Spotify publishes neither its quota nor its window ("not published and subject to change"); it is shared by all Personal
  apps of one developer account. 429 + QUOTA_EXCEEDED = that group of endpoints; 429 without a reason = too fast.
- Spotify/WebUsage.cs: Kind() sorts requests into our own types; one line per request in <data>\spotify-requests.txt (kept
  since yesterday; several copies may append); waits per type in spotify-waits.json ("*" = all). Lib3's spotify-wait.txt is
  still read, as a wait for everything, while it lasts. Replaces the Lib3 note on waits above. Shown in Options > Advanced.
- PollPace (same file): following Spotify on another device every 15 s and at the song's end; idle 15, 30, then 60 s; quick
  after a button (SoonRemote). RefreshFromWebAsync only does that when Remote. One missed answer doesn't clear the song.
- Poll while playing here 2 min (was 30 s); Up next on screen 2 min (was 30 s).
- Hearts: kept 30 min; Up next asks for 20 songs when one of the next 5 is unknown. Browse keeps its answers 5 min.
- Test: --apitest <dir> (all of this against a pretend server, plus options.png).

## Lib5: a skin can't lock the user out
- 5kin: alphaBlend = theme.loadPreference(...) is "--" before anything is saved; that became 0 (see-through), and the skin
  then saved the 0. coerce() now ignores an alphaBlend that isn't a number, and a window's saved one below 10 is dropped.
- SingleInstance.cs: one copy per program file + data folder, over a named pipe. "--do options|skins|back" comes from the
  taskbar button's right-click list (MainWindow.SetJumpList); a second start brings the first forward or opens its .wmz.
- MainWindow.HelpIfUnseenAsync: ~3 s after a skin is ready, SkinSession.LookAsync looks at the windows' pixels and place; when
  nothing can be seen (twice), the Skins page opens with a help line and "Bring it back" (BringBackAsync: move on screen, else
  restart the skin without its saved values, copy in <name>.json.bak). KeepTaskbarButton: one window always has the button.
- Quit: a backstop ends the process after 6 s. A Lib4 copy once stayed alive after "exit"; cause not found or reproduced.
- Tests (off screen, no Spotify): --rescue <dir> "<5kin>|<ordinary>|<blank>"; --quittest <skin> <ms> quit|close|hang;
  --play step "look". SKINPLAYER_OFFSCREEN=1 also stops an ordinary start.

## Lib6: clicks, old scripts, "Open file"
- Clicks follow WMP's rules (Microsoft's skin docs). A button gets clicks on its see-through parts too; only clippingColor /
  clippingImage take parts away. So that nothing seen loses its clicks, `hit` gives a press first to a control that is visible there
  and only then to the see-through button or passThrough slider remembered in `faint`.
- What merely decorates a passThrough panel lets clicks through. A visualiser raised above the buttons by `overPicture` is only drawn
  there: for clicks it counts as lowest, unless it can be clicked itself.
- Visualisers and videos only get clicks inside their clipping shape.
- A backgroundImage that is nothing but the clipping colour is a placeholder and cuts nothing (`any` in `cutout`). Before this, such
  windows (BLUE TRANSPARENCY's playlist) lost their whole frame.
- Not changed: in 5kin and Ursula a panel really is cut to its picture, with controls outside it.
- Old scripts: `eq.gainLevels(3) = 5` becomes `$put(eq, "gainLevels", [3], 5)` (`assignCalls`); bands are 1-10. A handler that only
  names something (`onMouseDown="jscript:PLDerA.;"`) counts as none (`idle`), so the window can be dragged there.
- Scripts may name elements of other windows (`View3.visible`, `viewYummy.width`, `eq.wowLevel`). Each window is its own page, so
  `farElement` stands in: it knows the skin's file plus what the other window reports (`farState`, sent from `tick` when changed) and
  passes settings and calls on (`far` -> `SkinSession` -> `farAsked`). Own ids, stored names and WMP's names win over it.
  Functions and variables of another window's script are not shared.
- `theme.openDialog` (only right after a press or key) posts `openLibrary`: the Library tab of an open playlist of at least
  220 x 150, or else the browser window at Your music > Albums. It returns '', as WMP did when the dialog was cancelled.

## Lib7: the playlist, WMP's way
- One renderer (`drawList`, `songRows`) for every playlist element. Columns come from `columns` / `columnOrder` / `setColumnResizeMode` /
  `setColumnWidth`; headings from `columnsVisible`. Without any, the old title/artist look stays. Columns Spotify has nothing for (rating,
  bit rate, ...) are left out when they would be empty all the way down. Never scrolls sideways.
- Song facts (album, length, track number, playable) are picked out of answers we already ask for (`Spotify/SongFacts.cs`): no extra requests.
- A heading sorts the view only (up, down, back to playing order). Spotify's order can't be changed by apps.
- Colours: itemPlaying*, itemSelected* (and FocusLost), disabledItemColor (songs that can't be played), statusColor, statusTextColor,
  backgroundImage (also "gradient"), font. What the skin doesn't set keeps our look.
- Drop-down: `el.src` is the playlist shown instead of Up next ({name, uri, songs, more, ask}). The user's Spotify playlists are asked
  for only when it is opened. Where the skin hides the songs (`playlistItemsVisible=false`, DROPDOWNPLAYLIST), choosing one plays it.
- Scripts: `playlistObject` with `edit` functions. `getAll()` and the like return copies, so emptying one never touches files or Spotify.
  Adding to currentPlaylist joins the held queue and needs a press (`userActing`). Removing a song only Spotify can take out hides it from
  scripts (`S.gone`, until the queue changes): loops that empty the list must end, the song still plays.
- Playlists made by scripts (`playlistCollection`) are shared by all skins: `playlists.lists` in the skins' settings folder, pref `$lists`.
- Not done: tick boxes are kept but not drawn, toolbar and edit button (CD copying, WMP 10's extras), editing a song's details.

## Lib8: one card per skin, hidden skins, stripes, tiled screens
- Skins are told apart by content (`SkinThumbs.HashOf`): the same file in several folders is one `SkinCard` (`Paths`); SMP's own
  copy is the one used. Favourites are kept by that hash (older entries, by path, still count).
- "Remove from library" only hides a skin: `HiddenSkins`, in hidden-skins.json. "Also delete the file" is offered for a copy in the
  program's own Skins folder only, and moves it to the Recycle Bin. Adding a skin again un-hides it.
- A playlist background that is nothing but stripes (`stripesOf`) gives its two colours to the rows, so they scroll along. Other
  pictures stay put behind the songs.
- In Up next the number column counts the songs; elsewhere it is the track number on the album.
- `<bars transparent="true">` blends the visualiser with what is behind it (5kin).
- A visualiser is also cut to the shape of a panel with a tiled picture (`regionOf`). SkinLab reports "visualiser over the frame"
  (`overFrame` in probe.js): the frame's colour, followed from outside the visualiser's box, goes on underneath it.

## Lib9

- Words that do nothing let clicks through to a button or slider under them (`inert` in `hit`).
- Two parts with the same id: scripts get the first one (The Sentinel: drawer pieces and sliders are both "eq1").
- `toBool("false; jscript:...")` is false (Doobie Brothers).
- A `showBackground` group listed after its own sliders with the same zIndex goes behind them (HueShifter's equaliser).
- Tooltips: Engine/tips.js takes every "title" off the page and WebTips.cs shows it at the mouse; the browser's own came up far away. The engine reports its parts with `skinTip`. Not used in SkinLab (they would show at the user's mouse).
- SkinLab presses an opener back when it revealed nothing, so overlapping drawers get shut one at a time.

## Pub1

- No Spotify app ID in the program: each user makes their own (SpotifyIdPanel.cs), kept in spotify-client-id.txt in the data folder. One beside the exe is taken over once (for the developer's own builds; never ship it).
- Your own files play through an AudioGraph (LocalPlayer.cs) with a ten-band equaliser (Equaliser.cs, one for all skins; engine prefs $eq1-10, $eqp, $eqoff). `--eqtest <folder>` measures it, muted. Its place in Windows' media controls comes from a MediaPlayer that plays nothing.
- Tabs: "Library" is now "Local"; Options can hide Browse and Local (`S.tabs`).

## Pub2

- Visualiser plug-ins (Visuals/PlugIns.cs): .dll files made for Media Player or Winamp, 32-bit or 64-bit, run in the sandboxed helper (two builds of Helper/VisHelper.cs). What one contains is asked once and remembered in visualiser-helper/plug-ins.json.
- A WMP plug-in isn't registered: the helper offers every GUID-like place in the file to its DllGetClassObject.
- A Winamp plug-in draws in a window of its own. Windows drops drawing in a window that is off the screen, so it sits at the corner of the screen: transparent, click-through, never active, behind everything. Ordinary drawing is copied with BitBlt; if that stays blank, PrintWindow is used (OpenGL, DirectX: not tried with a real plug-in yet).
- `--originals <folder>` draws a picture of each one. AVS presets are still only kept.

## Pub3
- A window's clippingColor cuts only where its picture is (`beyond`): Microsoft's Radio opens a drawer below its frame. Panels are still cut to their picture, as before.
- `height=""` and other empty places/sizes count as not given (Beck, Spider-man). `visible="false"` on a <view> is ignored unless a script sets view.visible (gnome).
- A visualiser lifted over its panel's picture (`overPicture`) stays below buttons that lie on it (`buttonsOn`, Pharaoh).
- `<popup>` is a menu (`openMenu`), `<automenu>.show` opens the Local tab. videoSettings.reset and slider.reset exist.
- player.fullScreen is always false: there is no video.

## Pub4
- Sound of your own files: file > mix > AudioFrameOutputNode > `SoundStage.Process` (our own code, sound thread) > AudioFrameInputNode > device. Windows' equaliser effect is gone: it needed the whole sound turned down by the biggest boost, so raising one band made the rest quieter. Now a limiter (and, while something is turned up, a soft knee) holds back only peaks.
- Everything in `Equaliser.cs` is one setting for all skins. Engine: `EQ_PREF` maps WMP's names to prefs. Skins set WOW, bass, speaker, crossfade, levelling, balance and rate only within 1.5 s of the user's input (userActing), so a skin's start-up script can't change them. Quiet mode isn't in WMP's object model: Options only.
- splineTension (1-10) links bands only while the user drags that band's slider; per skin, not kept. Options has its own.
- The preset lists in Equaliser.cs and EQ in engine.js must be the same, "Custom" last. Settings keep the preset by name.
- `upsideDown`: an equaliser custom slider whose position map is darkest at the top (Ice) is turned round, map and picture, so up is louder.
- Play speed: PlaybackSpeedFactor changes the pitch too; `Pitch` puts it back. Not kept after closing.
- Crossfade: MixedPlayer.TickAsync starts the next file early; only file to file.
- `--eqtest <folder> [songs]` (SoundTest.cs) measures what comes out at the very end, muted. One very loud song stays level at some bands: it has no room left.

## 1.5.0 (Pub8)
- PRIVACY.md, TERMS.md and LICENSE.txt are built into the program (Agreements.cs). Agreeing is asked for only under "Link Spotify" in the setup guide.
- `SpotifyAuth.SignedOut` deletes what came from Spotify, as PRIVACY.md says. If SMP starts keeping something new, change PRIVACY.md too.
- A release tag may be "v1.5.0" or "SMP_v1.5.0"; 1.4.1 only reads the first.
- `SpotifyBridge.OpenOrGetSpotify`: the labels OPEN SPOTIFY and GET SPOTIFY FREE are the ones Spotify's design rules name.

## Pub5
- The program is called SMP (exe, data folder and install folder are still SkinPlayer, so settings carry on). Never write out a longer name with Spotify in it. Icon: branding/make-icon.ps1. The accent colour is #4FA3E0, not Spotify's green.
- PlaybackClock: a new track length is believed at once only after `NewTrack`; otherwise it must last 2 s, and 5 s must have passed since a seek (it used to be believed as soon as the seek was confirmed, so the bar jumped). On another device the bar moves at once and the first late answer is ignored. `--synctest <folder>`.
- Updates.cs: `Repo` is the GitHub "owner/name"; while that is private or has no release, GitHub answers 404 and nothing is shown. Release tags are versions ("v1.5.0"). Keep `<Version>` in SkinPlayer.csproj, `Version` in tools/Installer/Setup.cs and the read-me the same.
- PathMap keeps the build PC's folder names out of the program.

## SkinLab (development tool, tools/SkinLab)
- "The skin's window stopped answering" (seen 2026-12-17) was SkinLab, not the player: `reach` takes ~250 ms for a covered part and was called for dozens in a row with no pause, longer than the 10 s the tool waits. Every loop over parts must `await sleep(0)`; `find` remembers what is blocked until the arrangement changes. Only buttons count as openers, not sliders.
- `SkinLab one` run by hand now makes its own scratch data folder. Older builds (lab9 and before) write to the real one unless SKINPLAYER_DATA is set.

Measures how much of every skin works and ranks root causes by skins affected; see its README. Run it before and after an engine change: the second run writes `compare.html`. The player has only a null hook for it (`SkinWindow.EngineFile`).
