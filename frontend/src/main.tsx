import { useEffect, useRef, useState } from 'react';
import { createRoot } from 'react-dom/client';
import './style.css';

type Position = { longitude: number; latitude: number };
type Coordinates = {
  status: 'available' | 'moving' | 'unavailable' | 'closed';
  reason: string | null;
  corners: { northWest: Position; northEast: Position; southWest: Position; southEast: Position } | null;
  observedAt: string | null;
};
type BrowserStatus = { isOpen: boolean; scale: string | null; coordinates: Coordinates };
const closedStatus: BrowserStatus = { isOpen: false, scale: null,
  coordinates: { status: 'closed', reason: 'Open the chart browser to read its corners.', corners: null, observedAt: null } };
type Command = 'ZoomIn' | 'ZoomOut' | 'North' | 'South' | 'East' | 'West';
type BatchProgress = {
  state: 'working' | 'completed' | 'partial' | 'failed';
  message: string; saved: number; total: string | null; directory: string | null; scale: string | null;
};

function isBatchProgress(value: unknown): value is BatchProgress {
  if (typeof value !== 'object' || value === null) return false;
  const p = value as Record<string, unknown>;
  return typeof p.state === 'string' && ['working', 'completed', 'partial', 'failed'].includes(p.state) &&
    typeof p.message === 'string' && typeof p.saved === 'number' &&
    (p.total === null || typeof p.total === 'string') &&
    (p.directory === null || typeof p.directory === 'string') &&
    (p.scale === null || typeof p.scale === 'string');
}

async function request(path: string, method = 'GET', body?: object): Promise<Response> {
  const response = await fetch(`/api/browser${path}`, {
    method, headers: body ? { 'Content-Type': 'application/json' } : undefined,
    body: body ? JSON.stringify(body) : undefined,
  });
  if (!response.ok) {
    const contentType = response.headers.get('content-type') ?? '';
    if (contentType.includes('json')) {
      const problem: { detail?: string; title?: string } = await response.json();
      throw new Error(problem.detail ?? problem.title ?? `Request failed (${response.status}).`);
    }
    throw new Error(`Backend request failed (${response.status}). Check that the C# server is running.`);
  }
  return response;
}

async function api(path: string, method = 'GET', body?: object): Promise<BrowserStatus | undefined> {
  const response = await request(path, method, body);
  return response.status === 204 ? undefined : response.json();
}

function App() {
  const [status, setStatus] = useState<BrowserStatus>(closedStatus);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [connectionError, setConnectionError] = useState('');
  const [message, setMessage] = useState('Open the chart to start.');
  const [scaleMeters, setScaleMeters] = useState('1000');
  const [batchRunning, setBatchRunning] = useState(false);
  const [batchAvailable, setBatchAvailable] = useState(false);
  const [batchDirectory, setBatchDirectory] = useState('');
  const batchAbort = useRef<AbortController | null>(null);
  useEffect(() => {
    let active = true;
    const check = async () => {
      try {
        const response = await fetch('/api/browser/batch');
        if (active) setBatchAvailable(response.ok);
      } catch {
        if (active) setBatchAvailable(false);
      }
    };
    void check();
    const timer = setInterval(() => void check(), 3000);
    return () => { active = false; clearInterval(timer); };
  }, []);
  useEffect(() => {
    let active = true;
    let polling = false;
    const refresh = async () => {
      if (polling) return;
      polling = true;
      try {
        const result = await api('');
        if (active && result) { setStatus(result); setConnectionError(''); }
      } catch (failure) {
        if (active) {
          setConnectionError(failure instanceof Error ? failure.message : String(failure));
          setStatus(previous => ({ ...previous, coordinates: { status: 'unavailable', reason: 'Connection failed; previous coordinates have been cleared.', corners: null, observedAt: null } }));
        }
      } finally { polling = false; }
    };
    if (busy) return;
    void refresh();
    const timer = setInterval(() => void refresh(), 3000);
    return () => { active = false; clearInterval(timer); };
  }, [busy]);

  async function act(path: string, method: string, body: object | undefined, success: string) {
    setBusy(true); setError('');
    setMessage('Working...');
    setStatus(previous => ({ ...previous, coordinates: { status: 'moving', reason: 'Waiting for the chart operation to finish.', corners: null, observedAt: null } }));
    try {
      const result = await api(path, method, body);
      setStatus(result ?? closedStatus);
      setMessage(success);
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : String(failure));
      setStatus(previous => ({ ...previous, coordinates: { status: 'unavailable', reason: 'The chart operation failed; previous coordinates have been cleared.', corners: null, observedAt: null } }));
    }
    finally { setBusy(false); }
  }
  const command = (value: Command) => void act('/command', 'POST', { command: value },
    `${value} gesture sent. Check the chart window; zoom is limited by C-MAP.`);
  async function savePng() {
    setBusy(true); setError(''); setMessage('Capturing the chart...');
    try {
      const response = await request('/snapshot', 'POST');
      const coordinateStatus = response.headers.get('X-ScanChart-Coordinates');
      if (coordinateStatus !== 'available' && coordinateStatus !== 'unavailable')
        throw new Error('The backend did not confirm embedded metadata. Restart the updated backend and try again.');
      const fileStem = response.headers.get('X-ScanChart-File-Stem');
      if (coordinateStatus === 'available' && !fileStem)
        throw new Error('The backend did not provide the coordinate filename. Restart the updated backend and try again.');
      const blob = await response.blob();
      if (blob.type !== 'image/png' || blob.size === 0)
        throw new Error('The server did not return a PNG image.');
      const url = URL.createObjectURL(blob);
      const link = document.createElement('a');
      link.href = url;
      link.download = `${fileStem ?? 'scanchart-map'}.png`;
      link.click();
      setTimeout(() => URL.revokeObjectURL(url), 1000);
      setMessage('PNG download requested.');
      if (coordinateStatus !== 'available')
        throw new Error('PNG download requested, but KAP skipped because corner coordinates could not be verified.');
      const kapResponse = await fetch('/api/browser/kap', {
        method: 'POST', headers: { 'Content-Type': 'image/png' }, body: blob,
      });
      if (!kapResponse.ok) {
        const problem: { detail?: string; title?: string } = await kapResponse.json();
        throw new Error(`PNG download requested. ${problem.detail ?? problem.title ?? `KAP conversion failed (${kapResponse.status}).`}`);
      }
      const kap = await kapResponse.blob();
      if (kap.size === 0) throw new Error('PNG download requested, but KAP conversion returned an empty file.');
      const kapUrl = URL.createObjectURL(kap);
      const kapLink = document.createElement('a');
      kapLink.href = kapUrl;
      kapLink.download = `${fileStem}.kap`;
      kapLink.click();
      setTimeout(() => URL.revokeObjectURL(kapUrl), 1000);
      setMessage('PNG and approximate KAP downloads requested. Allow multiple downloads if prompted. The KAP is not for navigation.');
    } catch (failure) { setError(failure instanceof Error ? failure.message : String(failure)); }
    finally { setBusy(false); }
  }
  async function saveArea() {
    const scale = Number(scaleMeters);
    if (!Number.isFinite(scale) || scale <= 0 || scale > 10000000) {
      setError('Enter a scale-bar distance between 0 and 10,000,000 metres.');
      return;
    }
    const controller = new AbortController();
    batchAbort.current = controller;
    setBusy(true); setBatchRunning(true); setError(''); setBatchDirectory('');
    setMessage('Preparing the selected viewport...');
    setStatus(previous => ({ ...previous, coordinates: { status: 'moving', reason: 'Batch capture is running.', corners: null, observedAt: null } }));
    try {
      const response = await fetch('/api/browser/batch', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ scaleMeters: scale }), signal: controller.signal,
      });
      if (!response.ok) {
        const problem: { detail?: string; title?: string } = await response.json();
        throw new Error(problem.detail ?? problem.title ?? `Batch capture failed (${response.status}).`);
      }
      if (!response.body) throw new Error('The backend did not provide capture progress.');
      const reader = response.body.getReader();
      const decoder = new TextDecoder();
      let pending = '';
      let finished = false;
      const consume = (line: string) => {
        const parsed: unknown = JSON.parse(line);
        if (!isBatchProgress(parsed)) throw new Error('The backend returned invalid capture progress.');
        if (parsed.directory) setBatchDirectory(parsed.directory);
        setMessage(parsed.message);
        if (parsed.state === 'failed') { setError(parsed.message); finished = true; }
        if (parsed.state === 'completed' || parsed.state === 'partial') finished = true;
      };
      while (true) {
        const { value, done } = await reader.read();
        pending += decoder.decode(value, { stream: !done });
        const lines = pending.split('\n');
        pending = lines.pop() ?? '';
        for (const line of lines) if (line.trim()) consume(line);
        if (done) break;
      }
      if (pending.trim()) consume(pending);
      if (!finished) throw new Error('The capture connection ended before completion; saved files may be incomplete.');
    } catch (failure) {
      if (controller.signal.aborted) setMessage('Capture stopped. Already saved files remain; coverage may be incomplete.');
      else {
        setMessage('Capture stopped. Already saved files remain; coverage may be incomplete.');
        setError(failure instanceof Error ? failure.message : String(failure));
      }
    } finally {
      batchAbort.current = null;
      setBatchRunning(false);
      setBusy(false);
    }
  }
  return <main>
    <header><span className="logo">SC</span><div><h1>ScanChart</h1><p>Live chart browser controller</p></div></header>
    <section>
      <div className="status"><span className={status.isOpen ? 'dot open' : 'dot'} />{status.isOpen ? 'Chart window open' : 'Chart window closed'}</div>
      <h2>Explore the chart</h2>
      <p>C-MAP opens in a separate browser window. These controls send real mouse-wheel and drag gestures, not visual magnification.</p>
      <div className="actions">
        <button className="primary" disabled={busy} onClick={() => void act('/open', 'POST', undefined, 'Chart window opened. Dismiss any cookie dialog there before using the controls.')}>{status.isOpen ? 'Reconnect to chart' : 'Open chart browser'}</button>
        <button disabled={busy || !status.isOpen} onClick={() => void act('', 'DELETE', undefined, 'Chart browser closed.')}>Close browser</button>
        <button disabled={busy || !status.isOpen} onClick={() => void savePng()}>Save PNG + KAP</button>
      </div>
      <p>Save PNG + KAP hides the search, login, location, zoom and scale controls only for capture; other overlays and attribution remain. The KAP assumes north-up, untilted Web Mercator and is approximate, test-only and not for navigation. Your browser controls download locations and may ask permission for multiple downloads. Only capture charts you are permitted to copy.</p>
      <div className="batch">
        <h3>Capture the visible area</h3>
        <label>Target scale-bar distance (metres)
          <input type="number" min="0.01" max="10000000" step="any" value={scaleMeters}
            disabled={busy} onChange={event => setScaleMeters(event.target.value)} />
        </label>
        <div className="actions">
          <button disabled={busy || !status.isOpen || !batchAvailable} onClick={() => void saveArea()}>Auto-save area as KAP</button>
          <button disabled={!batchRunning} onClick={() => { setMessage('Stopping capture...'); batchAbort.current?.abort(); }}>Stop capture</button>
        </div>
        {!batchAvailable && <p>Automatic capture is unavailable; start or restart the updated backend.</p>}
        <p>Uses the currently visible map as the area, starts at its upper-left corner and captures one view at a time at the nearest available scale. Saves KAPs automatically to Downloads\ScanChart until the area is covered or you stop the capture. Large areas may take a long time and use substantial disk space. Overlap can require multiple files even at the current scale. Do not move or resize the chart during capture. Test only; not for navigation.</p>
        {batchDirectory && <p>Output folder: {batchDirectory}</p>}
      </div>
      <div className="controls">
        <div><h3>Map zoom</h3><div className="zoom">
          <button aria-label="Zoom out" disabled={busy || !status.isOpen} onClick={() => command('ZoomOut')}>-</button>
          <button aria-label="Zoom in" disabled={busy || !status.isOpen} onClick={() => command('ZoomIn')}>+</button>
        </div><p>Visible chart scale: <strong>{status.scale ?? 'Not available'}</strong></p></div>
        <div><h3>Move the view</h3><div className="pan">
          <button className="north" disabled={busy || !status.isOpen} onClick={() => command('North')}>North</button>
          <button className="west" disabled={busy || !status.isOpen} onClick={() => command('West')}>West</button>
          <button className="east" disabled={busy || !status.isOpen} onClick={() => command('East')}>East</button>
          <button className="south" disabled={busy || !status.isOpen} onClick={() => command('South')}>South</button>
        </div></div>
      </div>
      <div className="corners">
        <h3>Screen corner coordinates <span className="experimental">EXPERIMENTAL</span></h3>
        <p>WGS84 decimal degrees, latitude then longitude, with N/S and E/W hemispheres. These are the map canvas edges in the separate browser, not this control panel.</p>
        <div className="corner-fields">
          {([['northWest', 'Top left (NW)'], ['northEast', 'Top right (NE)'], ['southWest', 'Bottom left (SW)'], ['southEast', 'Bottom right (SE)']] as const).map(([key, title]) => {
            const point = status.coordinates.status === 'available' ? status.coordinates.corners?.[key] : null;
            return <label key={key}>{title}<input readOnly value={point
              ? `${Math.abs(point.latitude).toFixed(6)} ${point.latitude < 0 ? 'S' : 'N'}, ${Math.abs(point.longitude).toFixed(6)} ${point.longitude < 0 ? 'W' : 'E'}`
              : 'Unavailable'} /></label>;
          })}
        </div>
        <p role="status">{status.coordinates.reason ?? (status.coordinates.observedAt
          ? `Last read: ${new Date(status.coordinates.observedAt).toLocaleTimeString()} (refreshes every 3 seconds)`
          : 'Coordinates unavailable.')}</p>
        <small>Uses an undocumented, read-only C-MAP/React map reference. Site changes can break it. Values clear on movement or failed reads; no scale-based estimates are used. Screen-corner labels assume north-up; a rotated map still reports the actual screen corners.</small>
      </div>
      <p role="status">{message}</p>
      {error && <div role="alert" className="error">{error}</div>}
      {connectionError && <div role="alert" className="error">{connectionError}</div>}
      <div className="note">You can also drag, scroll and search by coordinates directly in the chart window. Handle cookies and sign-in there yourself. PNG capture performs no chart analysis or data extraction. No C-MAP web API is used.</div>
    </section>
    <footer>Local use only. C-MAP policies apply. Not for navigation.</footer>
  </main>;
}

createRoot(document.getElementById('root')!).render(<App />);
