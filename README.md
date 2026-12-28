# ScanChart browser controller

React frontend and .NET 11 / C# backend controlling a separate, visible Playwright
Microsoft Edge window. Zoom uses normal mouse-wheel gestures; pan uses normal map drags.
No C-MAP web API, iframe manipulation, browser-security disabling or data extraction.
**Save PNG** downloads a screenshot only when you are permitted to copy the chart.
The previous digitizer, calibration, candidate detector and GeoJSON endpoints were removed.
Existing saved data files are left untouched.

## Setup

Requires .NET SDK 11, Node.js 24, npm, PowerShell 7 and installed Microsoft Edge.

```powershell
cd C:\Dev\ScanChart
dotnet restore .\backend\ScanChart.Api.csproj --source https://api.nuget.org/v3/index.json
dotnet build .\backend\ScanChart.Api.csproj --no-restore
cd .\frontend
npm install
```

The explicit NuGet source avoids a missing inherited local package source on this machine.
Playwright uses installed Edge (`msedge` channel); no separate browser download is needed.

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
**Save PNG** downloads the visible webpage viewport as `scanchart-map.png`, including
on-screen controls, overlays and attribution. It is not a full-area map export and performs
no OCR, object detection or analysis. Wait for chart tiles to load and dismiss dialogs first.
Capture requests are serialized with navigation commands. PNG bytes are generated in memory
and streamed to your browser, not stored on the server or sent to an external AI service.
The download is a normal PNG without geographic metadata; it is not a georeferenced chart.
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
- `GET /openapi/v1.json`: API metadata.

Example requests are in `backend/ScanChart.http`.

```powershell
dotnet build .\backend\ScanChart.Api.csproj --no-restore
cd .\frontend
npm run build
npm test
```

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
