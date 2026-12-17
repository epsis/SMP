# SkinLab

Measures how much of each skin works, and ranks what stands in the way by the number of skins it affects. For development only: it is its own project, and neither the player nor its installer contains any of it.

    dotnet build -o bin/lab
    bin\lab\SkinLab.exe                      window: test, read the report
    bin\lab\SkinLab.exe run [--only name] [--skins folder-or-files, | between them] [--out dir] [--jobs 5] [--engine engine.js]
    bin\lab\SkinLab.exe compare runA runB    what changed (a run also compares itself with the one before)
    bin\lab\SkinLab.exe report run           writes the report again after changing Analysis.cs or Report.cs
    bin\lab\SkinLab.exe show run skin        one skin as text

Runs are kept in `runs\<date time>`: `report.html`, `compare.html`, `summary.json`, and per skin `result.json` with screenshots.

## How it works

- Each skin runs in a process of its own, off screen, with the pretend player and its own data folder. Nothing reaches Spotify, the web or the user's settings.
- `SkinWindow.EngineFile` is the only hook in the player; it is null there. `One.cs` gives the window an engine with `probe-head.js` and `probe.js` put in. If the engine changes so that an insertion point is gone, SkinLab stops and names it.
- `One.cs` opens the skin as a user would, then every window alone: screenshot, press everything that can be reached (also what opens later), screenshot, resize, player events. What couldn't be pressed gets a second try in a fresh window.
- `probe.js` only measures. `Analysis.cs` judges: whose fault an error is, the score, and the root causes. To change a judgement, edit it and use `report`; no new run is needed.
- `wmp.txt` lists what WMP offers skins. `!none` and `!stub` are features checked by hand that the engine lacks although their names occur in its code: **take a name out when the engine learns it.** Lines with `=` put related gaps under one title.

## The score

45% buttons and sliders that work, 20% WMP features used that the engine has, 20% scripts without an error of ours, 15% parts without a visible fault. 0 if nothing shows. What no music service offers (equaliser, video settings, discs) and the skin's own mistakes don't count.

It can't see whether a skin looks as it did in WMP; that needs screenshots of the real one.
