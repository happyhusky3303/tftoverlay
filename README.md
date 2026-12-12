# TFT screenshot OCR

This C# console MVP reads one PNG and writes one JSON snapshot to stdout. The crop profile is calibrated for the attached 1919 × 1079 screenshot, with the highlighted local player in row six and their name visible over the board. The `streak` object contains the displayed `count` and a `type` of `win` for orange, `draw` for zero, or `lose` for blue. An unreadable count or inconclusive classification is emitted as `null`.

Each player has a `condition` field. It is `alive` above zero health, `dead` at zero, and `null` when health is unreadable. After local elimination the leaderboard can still be read, with `gold` and streak fields set to `null` while the shop is absent.

## Windows desktop app

Open [TftOverlay.exe](dist/TftOverlay.exe) from the `dist` folder. Keep `Tesseract.dll`, `x64`, and `tessdata` beside it. The package targets Windows x64 with .NET Framework 4.8 and the Microsoft Visual C++ x64 runtime.

- Use **Start live capture** for a match or **Preview screenshot** to open a supported PNG or saved snapshot JSON. Preview stays local.
- Once the server starts, use **Open overlay** or **Copy OBS URL**. The default Browser Source URL is `http://127.0.0.1:8765/` at **360 × 620**.
- Set the optional **Upload URL** before starting live capture to POST changed snapshots. The latest JSON appears in the app. **Stop** ends the capture or preview and closes its local server.

To rebuild the desktop and command-line executables from an extracted Tesseract package and the model directory described below, run:

```powershell
.\Build-TftOverlay.ps1 -Package 'C:\path\to\extracted-package' -Tessdata 'C:\path\to\tessdata'
```

## Build and run on Windows x64

Extract the [Tesseract 5.2.0 NuGet package](https://www.nuget.org/packages/Tesseract/5.2.0) to a folder. Put `eng.traineddata` and `vie.traineddata` from [tessdata_best](https://github.com/tesseract-ocr/tessdata_best) into a separate tessdata directory. The wrapper uses the Microsoft Visual C++ x64 runtime.

```powershell
$package = 'C:\path\to\extracted-package'
$tessdata = 'C:\path\to\tessdata'
$bin = Join-Path $env:TEMP 'tft-screenshot-bin'

New-Item -ItemType Directory -Force "$bin\x64" | Out-Null
Copy-Item -LiteralPath "$package\lib\net48\Tesseract.dll" -Destination $bin
Get-ChildItem "$package\x64" -File | Copy-Item -Destination "$bin\x64"

& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 "/out:$bin\TftScreenshot.exe" "/reference:$bin\Tesseract.dll" /reference:System.Drawing.dll /reference:System.Web.Extensions.dll /reference:System.Net.Http.dll /resource:TftOverlay.html,TftOverlay.html TftScreenshot.cs TftLiveCapture.cs TftSnapshotPublisher.cs TftOverlayServer.cs
if ($LASTEXITCODE -eq 0) {
    & "$bin\TftScreenshot.exe" 'C:\path\to\screenshot.png' $tessdata
}
```

The sample result contains raw OCR text. All numeric fields matched the screenshot. Two display names lost accents or special characters.

## Live capture

```powershell
& "$bin\TftScreenshot.exe" --live $tessdata
& "$bin\TftScreenshot.exe" --live $tessdata 'your TFT display name'
```

Run either command before opening TFT. Use a foreground, unobscured 1920 × 1080 borderless game window with the HUD layout and scale shown in the sample. Live mode checks the foreground window's process and uses the highlighted leaderboard row together with readable shop and player digits to detect the match. It locates the local leaderboard row on each frame. The optional name supplies your local display name, which is absent from the leaderboard and can move around the board. Without it, the local name is `null`.

The app samples once per second when OCR completes within that interval. It writes one compact JSON line for the first readable snapshot and each subsequent change. Status goes to stderr. Capture pauses when you switch away or minimize the game. Use Ctrl+C to stop.

## Upload live snapshots

```powershell
& "$bin\TftScreenshot.exe" --live $tessdata --post-url 'https://your-server.example/tft/snapshots'
& "$bin\TftScreenshot.exe" --live $tessdata 'your TFT display name' --post-url 'https://your-server.example/tft/snapshots'
```

The app still prints each changed snapshot to stdout and queues the same JSON for an HTTP POST with `Content-Type: application/json; charset=utf-8`. Uploads run in order with a five-second request timeout. The queue holds up to 32 waiting snapshots. Failed requests and snapshots skipped when the queue is full are reported to stderr. Ctrl+C gives queued uploads up to five seconds to finish. Leave off `--post-url` for local output only.

## OBS Browser Source overlay

```powershell
& "$bin\TftScreenshot.exe" --live $tessdata 'your TFT display name' --overlay-port 8765
```

In OBS, add a Browser Source with **Local file** off, URL `http://127.0.0.1:8765/`, width **360**, and height **620**. Place it on the right side of the scene. The page background is transparent. The app serves the overlay on the loopback address and pushes the same snapshots it prints as server-sent events. The browser reconnects automatically after a brief disconnect. Match resets clear the standings. You can combine `--overlay-port` with `--post-url`.

To try the design without opening a match, run the command below from the project directory. Use Ctrl+C to stop either mode.

```powershell
& "$bin\TftScreenshot.exe" --preview .\screenshot-result.json --overlay-port 8765
```

### Update timing

The overlay receives a change after OCR publishes it. In a 30-update headless Edge test, measured p95 delivery and render time fell from about 768 ms with polling to about 4 ms with streaming. These timings exclude TFT capture and OCR. Live capture still targets one sample per second, and HUD-to-overlay latency during an actual TFT match in OBS remains unmeasured. If you already have a Browser Source open from an older build, refresh its browser cache once after restarting the app.
