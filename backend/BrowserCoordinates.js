() => {
  const unavailable = reason => ({ status: 'unavailable', reason, corners: null });
  const containers = document.querySelectorAll('.mapboxgl-map');
  if (containers.length !== 1) return unavailable('A unique chart container was not found.');
  const container = containers[0];
  const canvas = container.querySelector('canvas.mapboxgl-canvas[aria-label="Map"]');
  if (!canvas || canvas.clientWidth <= 0 || canvas.clientHeight <= 0)
    return unavailable('The chart canvas has no usable dimensions.');

  // Undocumented, opt-in adapter: inspect only the bounded ancestor chain and its known map member.
  const key = Object.getOwnPropertyNames(container).find(name => name.startsWith('__reactFiber$'));
  if (!key) return unavailable('The private React map reference is unavailable; the site may have changed.');
  let fiber = container[key];
  let map;
  for (let depth = 0; fiber && depth < 16; depth++, fiber = fiber.return) {
    const candidate = fiber.stateNode?.map;
    if (candidate && ['getCanvas', 'unproject', 'getCenter', 'isMoving'].every(name => typeof candidate[name] === 'function') &&
        candidate.getCanvas() === canvas) {
      map = candidate;
      break;
    }
  }
  if (!map) return unavailable('A matching Mapbox map instance was not found; the site may have changed.');
  if (map.isMoving()) return { status: 'moving', reason: 'The map is moving. Coordinates will refresh when it settles.', corners: null };

  const valid = point => point && Number.isFinite(point.lng) && Number.isFinite(point.lat) &&
    point.lat >= -90 && point.lat <= 90;
  const midpoint = map.unproject([canvas.clientWidth / 2, canvas.clientHeight / 2]);
  const center = map.getCenter();
  const longitudeDifference = (a, b) => ((a - b + 180) % 360 + 360) % 360 - 180;
  if (!valid(midpoint) || !valid(center) ||
      Math.abs(longitudeDifference(midpoint.lng, center.lng)) > 1e-6 ||
      Math.abs(midpoint.lat - center.lat) > 1e-6)
    return unavailable('Map center and screen midpoint disagree; this layout cannot be validated.');

  const raw = [[0, 0], [canvas.clientWidth, 0], [0, canvas.clientHeight], [canvas.clientWidth, canvas.clientHeight]]
    .map(pixel => map.unproject(pixel));
  if (!raw.every(valid)) return unavailable('The map returned invalid corner coordinates.');
  const rectangle = canvas.getBoundingClientRect();
  const position = point => ({
    longitude: ((point.lng + 180) % 360 + 360) % 360 - 180,
    latitude: point.lat,
  });
  return {
    status: 'available',
    reason: null,
    corners: {
      northWest: position(raw[0]), northEast: position(raw[1]),
      southWest: position(raw[2]), southEast: position(raw[3]),
    },
    canvas: {
      x: rectangle.left, y: rectangle.top, width: rectangle.width, height: rectangle.height,
      viewportWidth: window.innerWidth, viewportHeight: window.innerHeight,
    },
    bearing: typeof map.getBearing === 'function' ? map.getBearing() : null,
    pitch: typeof map.getPitch === 'function' ? map.getPitch() : null,
    zoom: typeof map.getZoom === 'function' ? map.getZoom() : null,
    tilesLoaded: typeof map.areTilesLoaded === 'function' ? map.areTilesLoaded() : null,
  };
}
