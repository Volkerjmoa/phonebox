// SVG drawings are authored on a 24-unit grid. Shift the frame for artwork whose bounds are off-center.
// The play triangle keeps its optical offset.
const iconOffsets = {
  brush: [0, 0.5],
  car: [0, 1],
  check: [0, -0.5],
  clapperboard: [-0.5, -0.5],
  'cloud-lightning': [0, 0.5],
  'cloud-rain': [0, 0.5],
  coffee: [0.5, -0.5],
  droplet: [0, 0.5],
  flame: [0, 0.5],
  folder: [0, -0.5],
  'folder-open': [0, -0.5],
  folders: [0, 0.5],
  github: [-1, 0],
  house: [0, -0.5],
  laptop: [0, 0.5],
  leaf: [-0.5, -0.5],
  'log-out': [1, 0],
  'music-2': [-0.5, 0],
  projector: [0, -0.5],
  scissors: [-0.5, 0],
  sprout: [-0.5, 0],
  star: [0, -0.5],
  'volume-1': [-2.5, 0],
  wifi: [0, 0.5],
  wrench: [0.5, -0.5],
};

window.PhoneBoxIconViewBox = (name) =>
  Object.prototype.hasOwnProperty.call(iconOffsets, name) ? iconOffsets[name].join(' ') + ' 24 24' : '0 0 24 24';

// The glyph colour on a key's tile (iconStyle "tile"): white, or near black when the key's colour is too light for white
// to read on it (under the 3:1 WCAG asks of graphics); anything that is not #rgb / #rrggbb gets white.
window.PhoneBoxTileFg = (color) => {
  let m = /^#([0-9a-f]{3}|[0-9a-f]{6})$/i.exec(String(color == null ? '' : color).trim());
  if (!m) return '#fff';
  let hex = m[1];
  if (hex.length === 3) hex = hex.replace(/./g, '$&$&');
  const lin = (i) => { const c = parseInt(hex.slice(i, i + 2), 16) / 255; return c <= 0.03928 ? c / 12.92 : Math.pow((c + 0.055) / 1.055, 2.4); };
  const l = 0.2126 * lin(0) + 0.7152 * lin(2) + 0.0722 * lin(4);
  return 1.05 / (l + 0.05) >= 3 ? '#fff' : '#111827'; // white while it keeps the 3:1 an icon needs, else #111827
};
