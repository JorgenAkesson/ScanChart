import { useEffect, useState } from 'react';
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
    setBusy(true); setError('');
    try {
      const response = await request('/snapshot', 'POST');
      const coordinateStatus = response.headers.get('X-ScanChart-Coordinates');
      if (coordinateStatus !== 'available' && coordinateStatus !== 'unavailable')
        throw new Error('The backend did not confirm embedded metadata. Restart the updated backend and try again.');
      const blob = await response.blob();
      if (blob.type !== 'image/png' || blob.size === 0)
        throw new Error('The server did not return a PNG image.');
      const url = URL.createObjectURL(blob);
      const link = document.createElement('a');
      link.href = url;
      link.download = 'scanchart-map.png';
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
      kapLink.download = 'scanchart-map-TEST-ONLY-NOT-FOR-NAVIGATION.kap';
      kapLink.click();
      setTimeout(() => URL.revokeObjectURL(kapUrl), 1000);
      setMessage('PNG and approximate KAP downloads requested. Allow multiple downloads if prompted. The KAP is not for navigation.');
    } catch (failure) { setError(failure instanceof Error ? failure.message : String(failure)); }
    finally { setBusy(false); }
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
      <p>Save PNG + KAP hides the search, login, location and zoom controls only for capture; other overlays and attribution remain. The KAP assumes north-up, untilted Web Mercator and is approximate, test-only and not for navigation. Your browser controls download locations and may ask permission for multiple downloads. Only capture charts you are permitted to copy.</p>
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
      <p role="status">{busy ? 'Working...' : message}</p>
      {error && <div role="alert" className="error">{error}</div>}
      {connectionError && <div role="alert" className="error">{connectionError}</div>}
      <div className="note">You can also drag, scroll and search by coordinates directly in the chart window. Handle cookies and sign-in there yourself. PNG capture performs no chart analysis or data extraction. No C-MAP web API is used.</div>
    </section>
    <footer>Local use only. C-MAP policies apply. Not for navigation.</footer>
  </main>;
}

createRoot(document.getElementById('root')!).render(<App />);
