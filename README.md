# ScanChart browser controller

React frontend and .NET 11 / C# backend controlling a separate, visible Playwright
Google Chrome window. Zoom uses normal mouse-wheel gestures; pan uses normal map drags.
No C-MAP web API, iframe manipulation, browser-security disabling or data extraction.
**Save PNG** downloads a screenshot only when you are permitted to copy the chart.
The previous digitizer, calibration, candidate detector and GeoJSON endpoints were removed.
Existing saved data files are left untouched.

## Setup

Requires .NET SDK 11, Node.js 24, npm, PowerShell 7 and installed Google Chrome.

```powershell
cd C:\Dev\ScanChart
dotnet restore .\backend\ScanChart.Api.csproj --source https://api.nuget.org/v3/index.json
dotnet build .\backend\ScanChart.Api.csproj --no-restore
cd .\frontend
npm install
```

The explicit NuGet source avoids a missing inherited local package source on this machine.
Playwright uses installed Chrome (`chrome` channel); no separate browser download is needed.

For KAP conversion on Windows, put `imgkap.exe` and `FreeImage.dll` from the
[imgkap 1.16.2 Windows x64 release](https://github.com/nohal/imgkap/releases/tag/v1.16.2)
in `backend\tools\imgkap`. The converter also requires the Microsoft Visual C++ 2013
x64 runtime; install the official redistributable or place its signed `VCOMP120.DLL`
beside the converter. These third-party files are not included in the repository.
PNG saving still works if the converter is unavailable.
If imgkap reports that it cannot process an image palette, conversion retries with
its reduced-color option and, if necessary, a 64-color RGB image. This last fallback
can reduce visual detail. Other converter errors remain explicit failures.

## Run

Terminal 1:

```powershell
cd C:\Dev\ScanChart
dotnet run --no-build --project .\backend\ScanChart.Api.csproj --urls http://127.0.0.1:5080
```

Terminal 2:

```powershell
cd C:\Dev\ScanChart\frontend
npm run dev -- --strictPort
```

Open http://127.0.0.1:5173 and click **Open chart browser**.
Dismiss any cookie/sign-in dialogs in the separate chart window yourself.
Then use **+ / -**, **North / South / East / West**, or interact directly with the map.
**Save PNG + KAP** downloads the webpage viewport. The "Where to?"
and "Search by coordinates" panel, login, location, zoom and scale controls are hidden only for the
capture and reappear immediately afterward. Other overlays and attribution remain. If a
required control cannot be identified, capture fails rather than silently including it.
It is not a full-area map export and performs
no OCR, object detection or analysis. Wait for chart tiles to load and dismiss dialogs first.
It also requests a separate approximate KAP download from the same capture. Allow multiple
downloads if your browser asks. The browser chooses the download locations and may prompt
separately or rename files on collisions, so the app cannot guarantee the same folder.
When coordinates are available, both filenames use the northwest and southeast screen-corner
latitude and longitude in signed decimal degrees to two decimal places, for example
`NW_57.05_12.25_SE_57.02_12.30.kap`.
When PNG coordinates are unavailable, its name remains `scanchart-map.png` and KAP is skipped.
The KAP assumes north-up, untilted Web Mercator and is **test-only, not for navigation**.
It retains webpage overlays and uses reduced colors. Projection differences and the
experimental coordinate source can produce position errors. KAP conversion is skipped with
an error if coordinates, bearing, pitch, full-canvas coverage or supported corners cannot be
verified; the PNG download is still requested. Crossing the antimeridian is not supported.

**Auto-save area as KAP** selects the current visible map bounds, moves to the upper-left corner,
zooms toward the requested scale-bar distance in metres, then captures overlapping views one at
a time and saves KAPs in a new `Downloads\ScanChart\<run>` folder. The nearest available scale at
the upper-left corner is used and reported; the scale label may vary across the area at the same zoom. The GUI
defaults to 1000 m. Even at the current scale, overlap can require multiple files to retain
coverage after KAP reference points are rounded. The grid uses up to 98% of each viewport dimension,
reserving room for KAP reference margins and gesture drift while avoiding unnecessary captures.
Captures follow a snake path and use combined horizontal/vertical drags of up to 80% of the viewport.
Drag starts are hit-tested to avoid the search panel and other controls; shorter drags are used
when no unobstructed start is available for the full movement. Blocking dialogs remain an explicit error.
The mouse is held briefly before each drag release to suppress inertial flinging and overshoot.
Centering allows 0.5% drift; if centering stalls, capture continues only when the assigned area and
reference margins are fully covered. Small differences can remain at the outer boundary.
There is no file-count limit; large areas can
take a long time and use substantial disk space. Each name contains the screenshot's northwest and
southeast coordinates as above, followed by a capture sequence number so rounded names remain unique.
Existing files are not overwritten. The two-decimal names are approximate; the KAP reference points
retain their usual higher precision. Stop capture stops further work; completed files remain. Keep the chart open and do not move or resize
it during the run. The app checks reported map movement, tile readiness, corner positions and
coverage for each image, including the generated KAP reference points, but cannot independently verify every rendered chart detail or promise
positional accuracy. These KAPs are **test-only and not for navigation**.
Automatic capture waits at least two seconds between map movements, and longer when tiles are
still loading. This shorter gap increases request frequency compared with the previous five-second
gap; respect C-MAP restrictions. If C-MAP returns HTTP 401,
403, 429 or 451 during the capture, it stops and reports the response; previously saved files remain.
Resolve the access issue before manually starting another capture. This does not stop requests made
by the chart itself or guarantee that C-MAP will not restrict access.
Capture requests are serialized with navigation commands. PNG bytes are streamed to your
browser. During KAP conversion, temporary PNG and KAP files are written on the backend
machine and deleted afterward; they are not sent to an external AI service.
The download is a normal PNG with an uncompressed **iTXt** chunk named **ScanChart** containing
UTF-8 JSON: schema version, source, capture time, WGS84 numeric longitude/latitude corner
coordinates, coordinate availability/reason, and the chart canvas rectangle within the screenshot.
Screenshots use CSS-pixel resolution. Coordinate reads bracket capture; if movement/resizing
is observed or either read fails, corners are omitted and an unavailable reason is embedded.
The UI reports whether coordinates were verified. Do not move the map while saving.
Metadata is not drawn over the pixels and may be stripped by image editors or messaging apps.
For example, `exiftool -ScanChart -b scanchart-map.png` can inspect the JSON if ExifTool is
already installed. Most ordinary image viewers will not display this custom metadata.
It is not a GeoTIFF or a certified georeferenced chart; rotated/pitched views are not adequately
described for general pixel georeferencing by four corners alone.
The displayed scale is the page's visible scale label, not an inferred numeric zoom.
The experimental **Screen corner coordinates** fields read the private React component's
Mapbox instance and call its `unproject()` for the actual canvas edges. Longitude/latitude
are WGS84 decimal degrees; the display uses latitude first, then longitude, with N/S and
E/W hemispheres instead of negative signs (for example, `57.050000 N, 12.250000 E`).
API coordinates remain numeric longitude/latitude; longitudes normalize to [-180, 180). The adapter verifies the
canvas identity, dimensions, finite coordinates and screen-midpoint/map-center agreement.
These are read-only in-page library calls, not a C-MAP web API or scale-based estimates.
The reference is undocumented and may disappear after site changes; no stable integration
or positional accuracy is promised. Values clear when moving, on invalid reads or connection
failure, and refresh every three seconds. An observation timestamp identifies the last read.
NW/NE/SW/SE names assume north-up; with rotation they still mean the actual four screen corners.
At map zoom limits a gesture may produce no further change. Directional buttons move
the view toward the named direction. Gestures are serialized to prevent interference.

**Close browser** closes only ScanChart's window. Closing it manually is detected by polling.
Reopening starts a fresh temporary browser session; no personal browser profile is used.
Stopping the backend normally also closes its owned window. A hard process kill may not.
There is no embedded chart preview; the real chart remains in the separate window.

Loopback-only, unauthenticated single-user prototype: do not expose either server publicly.
Host/Origin checks restrict browser-origin requests to the local app, but are not authentication
against other local processes/users. No arbitrary URL, script or mouse coordinates are accepted.
Playwright targets the chart's current visible canvas; site/layout changes can break automation.
Failures are shown explicitly. No guaranteed geographic position or coverage is claimed.
Respect C-MAP terms. Not for navigation.

## API and verification

- `GET /api/health`: server readiness.
- `GET /api/browser`: owned-window status, visible scale and experimental coordinates with
  availability/reason, four corners and observation time.
- `POST /api/browser/open`: open/reuse the visible chart window.
- `POST /api/browser/command`: `{"command":"ZoomIn"}`; supported commands are
  ZoomIn, ZoomOut, North, South, East, West.
- `DELETE /api/browser`: close the owned window.
- `POST /api/browser/snapshot`: download the visible chart webpage as PNG; returns 409
  when the chart is closed and 502 if capture fails.
- `POST /api/browser/kap`: convert the supplied ScanChart PNG into an approximate test-only
  KAP, subject to the calibration checks above.
- `GET /api/browser/batch`: check whether automatic capture is available.
- `POST /api/browser/batch`: capture the current viewport at a requested scale-bar distance,
  stream progress as newline-delimited JSON and save test-only KAPs until coverage or cancellation.
- `GET /openapi/v1.json`: API metadata.

Example requests are in `backend/ScanChart.http`.

```powershell
dotnet build .\backend\ScanChart.Api.csproj --no-restore
dotnet run .\tests\PngMetadataChecks.cs --property RestoreSources=https://api.nuget.org/v3/index.json
dotnet run .\tests\SearchPanelCaptureChecks.cs --property RestoreSources=https://api.nuget.org/v3/index.json
dotnet run .\tests\BatchCaptureChecks.cs --property RestoreSources=https://api.nuget.org/v3/index.json
dotnet run .\tests\BatchCaptureIntegrationChecks.cs --property RestoreSources=https://api.nuget.org/v3/index.json
dotnet run .\tests\BatchCaptureIntegrationChecks.cs --property RestoreSources=https://api.nuget.org/v3/index.json -- --aligned-grid
dotnet run .\tests\BatchCaptureIntegrationChecks.cs --property RestoreSources=https://api.nuget.org/v3/index.json -- --positioning-only
dotnet run .\tests\KapConverterRetryChecks.cs --property RestoreSources=https://api.nuget.org/v3/index.json
node --test .\backend\tests\kap-conversion.mjs
cd .\frontend
npm run build
npm test
```

The KAP integration test requires the backend and converter to be running/installed. The batch
integration test uses a synthetic chart and briefly creates and removes its own test files in
the Downloads\ScanChart folder; it does not contact C-MAP. The palette-retry test uses the
Windows .NET Framework 4 compiler to build a temporary converter fixture.
With the backend running, from the root:

```powershell
pwsh -File .\backend\tests\smoke.ps1
```

The smoke test checks closed-window commands, invalid commands, origin restrictions and
removed endpoints. To verify actual chart zoom, open the chart, dismiss overlays, then run:

```powershell
pwsh -File .\backend\tests\smoke.ps1 -LiveBrowser
```

Live verification checks the screen-corner coordinates change after zooming and pan gestures,
and closes its owned window. It requires internet and a working C-MAP map.
