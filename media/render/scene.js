'use strict';

const FPS = 60;
const TOTAL_FRAMES = 1800;

// Window client origins and sizes in frame pixels (1 DIP = 2 px).
const M = { x: 312, y: 120, cw: 648, ch: 456 };
const S = { x: 408, y: 128, cw: 552, ch: 448 };
const W = { x: 456, y: 156, cw: 504, ch: 420 };

function P(win, x, y) {
  const w = win === 'M' ? M : win === 'S' ? S : W;
  return { x: w.x + 2 * x, y: w.y + 2 * y };
}

function rect(win, x, y, w, h) {
  const o = win === 'M' ? M : win === 'S' ? S : W;
  return { x: o.x + 2 * x, y: o.y + 2 * y, w: 2 * w, h: 2 * h };
}

// ---------------------------------------------------------------------------
// Cursor flights (frame px). Each flight starts from the previous target.
// ---------------------------------------------------------------------------
const FLIGHT_DEFS = [
  [72, 110, 'M', 556, 37],
  [142, 168, 'M', 523, 87],
  [266, 290, 'M', 557, 39],
  [320, 350, 'M', 517, 135],
  [388, 422, 'M', 603, 39],
  [444, 482, 'S', 223, 407],
  [504, 520, 'S', 193, 354],
  [580, 594, 'S', 225, 405],
  [612, 624, 'S', 190, 266],
  [644, 668, 'S', 211, 31],
  [735, 763, 'S', 395, 405],
  [786, 816, 'M', 416, 39],
  [898, 942, 'W', 348, 378],
  [998, 1028, 'W', 459, 234],
  [1106, 1142, 'W', 348, 378],
  [1212, 1244, 'M', 337, 282],
  [1288, 1326, 'M', 602, 413],
  [1436, 1472, 'M', 331, 343],
  [1574, 1612, 'M', 595, 413],
  [1674, 1710, 'M', 399, 282],
];

const CURSOR_START = P('M', 423, 275);
const FLIGHTS = [];
{
  let prev = CURSOR_START;
  for (let i = 0; i < FLIGHT_DEFS.length; i++) {
    const [a, b, win, x, y] = FLIGHT_DEFS[i];
    const to = P(win, x, y);
    FLIGHTS.push({ a, b, from: prev, to, idx: i });
    prev = to;
  }
}

// Cubic Bezier easing: starts from rest, accelerates, then decelerates longer.
function bezierEase(t) {
  if (t <= 0) return 0;
  if (t >= 1) return 1;
  let lo = 0, hi = 1, u = t;
  for (let i = 0; i < 24; i++) {
    const x = 3 * (1 - u) * (1 - u) * u * 0.30 + 3 * (1 - u) * u * u * 0.25 + u * u * u;
    if (x < t) lo = u; else hi = u;
    u = (lo + hi) / 2;
  }
  return 3 * (1 - u) * u * u + u * u * u;
}

function cursorAt(n) {
  let prev = CURSOR_START;
  for (const f of FLIGHTS) {
    if (n < f.a) return prev;
    if (n <= f.b) {
      const t = (n - f.a) / (f.b - f.a);
      const e = bezierEase(t);
      const dx = f.to.x - prev.x;
      const dy = f.to.y - prev.y;
      const len = Math.hypot(dx, dy);
      const sign = (f.idx % 2 === 0) ? 1 : -1;
      const k = 0.045 * sign;
      const nx = -dy / len;
      const ny = dx / len;
      const off = k * len * Math.sin(Math.PI * e);
      return { x: prev.x + dx * e + nx * off, y: prev.y + dy * e + ny * off };
    }
    prev = f.to;
  }
  return prev;
}

// ---------------------------------------------------------------------------
// Clicks, rings, press states.
// ---------------------------------------------------------------------------
const CLICKS = [
  { f: 118, target: 'm-langbtn', pt: P('M', 556, 37) },
  { f: 176, target: 'm-lang-ru', pt: P('M', 523, 87) },
  { f: 298, target: 'm-langbtn', pt: P('M', 557, 39) },
  { f: 358, target: 'm-lang-en', pt: P('M', 517, 135) },
  { f: 430, target: 'm-gear', pt: P('M', 603, 39) },
  { f: 488, target: 's-theme-field', pt: P('S', 223, 407) },
  { f: 526, target: 's-row-dark', pt: P('S', 193, 354) },
  { f: 600, target: 's-theme-field', pt: P('S', 225, 405) },
  { f: 628, target: 's-row-system', pt: P('S', 190, 266) },
  { f: 674, target: 's-tools-tab', pt: P('S', 211, 31) },
  { f: 769, target: 's-save', pt: P('S', 395, 405) },
  { f: 822, target: 'm-wifi', pt: P('M', 416, 39) },
  { f: 950, target: 'w-pair', pt: P('W', 348, 378) },
  { f: 1150, target: 'w-connect', pt: P('W', 348, 378), holdUntil: 1178 },
  { f: 1334, target: 'm-open', pt: P('M', 602, 413) },
  { f: 1480, target: 'm-view', pt: P('M', 331, 343) },
  { f: 1620, target: 'm-stop', pt: P('M', 595, 413) },
];

function isPressed(id, n) {
  for (const c of CLICKS) {
    if (c.target === id && n >= c.f && n < (c.holdUntil ?? c.f + 6)) return true;
  }
  return false;
}

function cursorScale(n) {
  for (const c of CLICKS) {
    if (n >= c.f && n < c.f + 6) return 0.9;
  }
  return 1;
}

// ---------------------------------------------------------------------------
// Scene state at frame n.
// ---------------------------------------------------------------------------
function langAt(n) {
  if (n < 182) return 'en';
  if (n < 364) return 'ru';
  return 'en';
}

function getLangMenu(n) {
  if (n >= 124 && n <= 181) return { lang: 'en', alpha: Math.min(1, (n - 124 + 1) / 6), closing: false };
  if (n >= 182 && n <= 187) return { lang: 'ru', alpha: 1 - (n - 182) / 6, closing: true };
  if (n >= 304 && n <= 363) return { lang: 'ru', alpha: Math.min(1, (n - 304 + 1) / 6), closing: false };
  if (n >= 364 && n <= 369) return { lang: 'en', alpha: 1 - (n - 364) / 6, closing: true };
  return null;
}

function darkAlpha(n) {
  if (n < 532 || n > 639) return 0;
  if (n <= 537) return (n - 532 + 1) / 6;
  if (n <= 633) return 1;
  return Math.max(0, 1 - (n - 634 + 1) / 6);
}

function fieldValue(n) {
  return (n >= 532 && n < 634) ? 'Dark' : 'System';
}

function getS(n) {
  if (n < 436 || n > 784) return null;
  let alpha;
  if (n < 446) alpha = (n - 436 + 1) / 10;
  else if (n >= 775) alpha = 1 - (n - 775) / 10;
  else alpha = 1;
  if (alpha <= 0.0001) return null;
  const tab = n >= 680 ? 'tools' : 'quality';
  let menu = null;
  if (tab === 'quality') {
    if (n >= 494 && n <= 531) menu = { kind: 'day-system', alpha: Math.min(1, (n - 494 + 1) / 6) };
    else if (n >= 606 && n <= 633) menu = { kind: 'night-dark', alpha: Math.min(1, (n - 606 + 1) / 6) };
  }
  return { alpha, tab, darkAlpha: darkAlpha(n), field: fieldValue(n), menu };
}

function getW(n) {
  if (n < 828 || n >= 1188) return null;
  let alpha;
  if (n < 838) alpha = (n - 828 + 1) / 10;
  else if (n >= 1178) alpha = 1 - (n - 1178) / 10;
  else alpha = 1;
  if (alpha <= 0.0001) return null;
  return { alpha, view: n < 974 ? 'pair' : 'connect' };
}

function getM(n, s, w, langMenu) {
  if (n >= 1178) {
    const live = n < 1360 ? 'A' : n < 1486 ? 'C' : n < 1642 ? 'D' : 'B';
    return { mode: 'live', live, lang: 'en', darkAlpha: 0, langMenu: null };
  }
  const lang = s ? 'en' : langAt(n);
  return {
    mode: 'empty',
    lang,
    darkAlpha: s ? s.darkAlpha : 0,
    langMenu: (s || w) ? null : langMenu,
  };
}

function getScene(n) {
  const s = getS(n);
  const w = getW(n);
  const langMenu = getLangMenu(n);
  const m = getM(n, s, w, langMenu);
  return { s, w, m };
}

// ---------------------------------------------------------------------------
// Interactive targets (frame px).
// ---------------------------------------------------------------------------
function getTargets(n, scene) {
  const out = [];
  const { s, w, m } = scene;
  if (s && s.alpha >= 1) {
    if (s.tab === 'quality' && !s.menu) {
      out.push({ id: 's-theme-field', ...rect('S', 69, 385, 178, 42), radius: 10 });
      out.push({ id: 's-tools-tab', ...rect('S', 180, 14, 80, 34), radius: 8 });
    }
    if (s.tab === 'quality' && s.menu) {
      out.push({ id: 's-row-system', ...rect('S', 77, 244, 162, 44), radius: 8 });
      out.push({ id: 's-row-light', ...rect('S', 77, 288, 162, 44), radius: 8 });
      out.push({ id: 's-row-dark', ...rect('S', 77, 332, 162, 44), radius: 8 });
    }
    if (!s.menu) {
      out.push({ id: 's-save', accent: true, ...rect('S', 292, 388, 128, 36), radius: 8 });
    }
  }
  if (w && w.alpha >= 1) {
    if (w.view === 'pair') {
      out.push({ id: 'w-pair', accent: true, ...rect('W', 166, 360, 206, 36), radius: 8 });
    }
    if (w.view === 'connect' && n >= 1088) {
      out.push({ id: 'w-connect', accent: true, ...rect('W', 240, 360, 132, 36), radius: 8 });
    }
  }
  if (!s && !w) {
    if (m.mode === 'empty') {
      if (!m.langMenu) {
        out.push({ id: 'm-langbtn', ...rect('M', 490, 20, 86, 36), radius: 8 });
        out.push({ id: 'm-wifi', ...rect('M', 244, 20, 200, 36), radius: 8 });
        out.push({ id: 'm-gear', ...rect('M', 584, 20, 32, 32), radius: 8 });
      } else if (!m.langMenu.closing) {
        out.push({ id: 'm-lang-ru', ...rect('M', 400, 65, 170, 44), radius: 8 });
        out.push({ id: 'm-lang-en', ...rect('M', 400, 113, 170, 44), radius: 8 });
      }
    } else if (m.mode === 'live') {
      out.push({ id: 'm-view', ...rect('M', 188.5, 325.5, 163, 35), radius: 10 });
      if (m.live === 'C' || m.live === 'D') {
        out.push({ id: 'm-stop', ...rect('M', 440.5, 392.5, 183, 39), radius: 8 });
      }
      if (m.live === 'A' || m.live === 'B') {
        out.push({ id: 'm-open', accent: true, ...rect('M', 440, 392, 184, 40), radius: 8 });
      }
    }
  }
  return out;
}

function inside(pt, t) {
  return pt.x >= t.x && pt.x <= t.x + t.w && pt.y >= t.y && pt.y <= t.y + t.h;
}

function getHoverLevels(n, cur, targets) {
  const levels = {};
  for (const t of targets) {
    if (!inside(cur, t)) continue;
    let count = 0;
    for (let k = 0; k < 6; k++) {
      const pn = n - k;
      if (pn < 0) break;
      const pt = getTargets(pn, getScene(pn)).find((x) => x.id === t.id);
      if (!pt || !inside(cursorAt(pn), pt)) break;
      count++;
    }
    const ramp = Math.min(1, count / 6);
    levels[t.id] = (t.accent ? 0.12 : 0.07) * ramp;
  }
  return levels;
}

// ---------------------------------------------------------------------------
// DOM rendering.
// ---------------------------------------------------------------------------
const $ = (id) => document.getElementById(id);
let el = null;

function headerMarkup(width, title) {
  const cx = width - 36 - 18;
  const cy = (72 - 18) / 2;
  return (
    `<rect width="${width}" height="72" fill="var(--hdr-bg)"/>` +
    `<line x1="0" y1="71.5" x2="${width}" y2="71.5" stroke="var(--hdr-line)" stroke-width="1"/>` +
    `<text x="32" y="46" font-family="'Segoe UI', sans-serif" font-weight="600" font-size="26" fill="var(--hdr-ink)">${title}</text>` +
    `<path d="M${cx} ${cy} L${cx + 18} ${cy + 18} M${cx + 18} ${cy} L${cx} ${cy + 18}" fill="none" stroke="var(--hdr-ink)" stroke-width="2" stroke-linecap="round"/>`
  );
}

function setSrc(img, name) {
  if (img.dataset.name === name) return;
  img.dataset.name = name;
  img.src = '/assets/' + name;
}

function digitsAt(n) {
  if (n < 1054) return '';
  if (n < 1062) return '3';
  if (n < 1070) return '37';
  if (n < 1080) return '378';
  if (n < 1088) return '3785';
  return '37851';
}

async function init() {
  el = {
    stage: $('stage'),
    mLight: $('mLight'), mDark: $('mDark'), mMenu: $('mMenu'),
    mTitleDark: $('mTitleDark'),
    dim: $('dim'),
    sDialog: $('sDialog'), sHdrLight: $('sHdrLight'), sHdrDark: $('sHdrDark'),
    sLight: $('sLight'), sDark: $('sDark'), sMenu: $('sMenu'), sToolsOk: $('sToolsOk'),
    sBorderLight: $('sBorderLight'), sBorderDark: $('sBorderDark'),
    wDialog: $('wDialog'), wHdrLight: $('wHdrLight'), wLight: $('wLight'),
    wFieldOverlay: $('wFieldOverlay'), wDigits: $('wDigits'), wCaret: $('wCaret'),
    wConnectOk: $('wConnectOk'), wBorderLight: $('wBorderLight'),
    hiLayer: $('hiLayer'), ringLayer: $('ringLayer'), cursor: $('cursor'),
  };
  el.sHdrLight.innerHTML = headerMarkup(1104, 'Settings');
  el.sHdrDark.innerHTML = headerMarkup(1104, 'Settings');
  el.wHdrLight.innerHTML = headerMarkup(1008, 'Connect via Wi-Fi');

  const manifest = await fetch('/assets/assets.json').then((r) => r.json());
  const names = Object.keys(manifest);
  await Promise.all(names.map((name) => {
    const im = new Image();
    im.src = '/assets/' + name;
    return im.decode().catch(() => {});
  }));
  await Promise.all([...document.images].map((im) => im.decode().catch(() => {})));
  if (document.fonts && document.fonts.ready) await document.fonts.ready;
  renderFrame(0);
  return true;
}

async function renderFrame(n) {
  const scene = getScene(n);
  const cur = cursorAt(n);
  const m = scene.m;

  // Main window content.
  let baseSrc;
  if (m.mode === 'empty') {
    baseSrc = `m-${m.lang}-empty-day.svg`;
  } else {
    const kind = (m.live === 'A' || m.live === 'B') ? 'wifi-ready' : 'wifi-live';
    const mode = (m.live === 'A' || m.live === 'C') ? 'control' : 'view';
    baseSrc = `m-en-${kind}-${mode}-day.svg`;
  }
  setSrc(el.mLight, baseSrc);
  el.mLight.style.opacity = '1';
  if (m.darkAlpha > 0) {
    setSrc(el.mDark, `m-${m.lang}-empty-night.svg`);
    el.mDark.style.opacity = String(m.darkAlpha);
    el.mTitleDark.style.opacity = String(m.darkAlpha);
  } else {
    el.mDark.style.opacity = '0';
    el.mTitleDark.style.opacity = '0';
  }
  if (m.langMenu) {
    setSrc(el.mMenu, `m-${m.langMenu.lang}-language-day.svg`);
    el.mMenu.style.opacity = String(m.langMenu.alpha);
  } else {
    el.mMenu.style.opacity = '0';
  }

  // Dim layer over M including its title bar.
  const dialogAlpha = scene.s ? scene.s.alpha : scene.w ? scene.w.alpha : 0;
  el.dim.style.opacity = String(0.16 * dialogAlpha);

  // Settings dialog.
  if (scene.s) {
    const s = scene.s;
    el.sDialog.style.opacity = String(s.alpha);
    el.sHdrLight.style.opacity = '1';
    el.sHdrDark.style.opacity = String(s.darkAlpha);
    el.sBorderDark.style.opacity = String(s.darkAlpha);
    let lightSrc, darkSrc, menuSrc = null, menuAlpha = 0, toolsOk = false;
    if (s.tab === 'tools') {
      lightSrc = 's-tools-day.svg';
      darkSrc = 's-quality-night-system.svg';
      toolsOk = true;
    } else {
      const field = s.field.toLowerCase();
      lightSrc = `s-quality-day-${field}.svg`;
      darkSrc = `s-quality-night-${field}.svg`;
      if (s.menu) {
        menuSrc = s.menu.kind === 'day-system' ? 's-theme-open-day.svg' : 's-theme-open-night-dark.svg';
        menuAlpha = s.menu.alpha;
      }
    }
    setSrc(el.sLight, lightSrc);
    el.sLight.style.opacity = '1';
    setSrc(el.sDark, darkSrc);
    el.sDark.style.opacity = String(s.darkAlpha);
    if (menuSrc) {
      setSrc(el.sMenu, menuSrc);
      el.sMenu.style.opacity = String(menuAlpha);
    } else {
      el.sMenu.style.opacity = '0';
    }
    el.sToolsOk.style.opacity = toolsOk ? '1' : '0';
  } else {
    el.sDialog.style.opacity = '0';
  }

  // Wi-Fi dialog.
  if (scene.w) {
    const w = scene.w;
    el.wDialog.style.opacity = String(w.alpha);
    setSrc(el.wLight, w.view === 'pair' ? 'w-pair-day.svg' : 'w-connect-day.svg');
    if (w.view === 'connect') {
      el.wFieldOverlay.style.display = 'block';
      const digits = digitsAt(n);
      el.wDigits.textContent = digits;
      const tw = digits.length ? el.wDigits.getComputedTextLength() : 0;
      const cx = 328 + tw + (digits.length ? 0.8 : 0);
      el.wCaret.setAttribute('x1', cx.toFixed(2));
      el.wCaret.setAttribute('x2', cx.toFixed(2));
      el.wConnectOk.style.opacity = n >= 1088 ? '1' : '0';
    } else {
      el.wFieldOverlay.style.display = 'none';
      el.wConnectOk.style.opacity = '0';
    }
  } else {
    el.wDialog.style.opacity = '0';
  }

  // Hover / press highlights.
  const targets = getTargets(n, scene);
  const hover = getHoverLevels(n, cur, targets);
  el.hiLayer.innerHTML = '';
  for (const t of targets) {
    const pressed = isPressed(t.id, n);
    const alpha = t.accent
      ? (pressed ? 0.12 : (hover[t.id] || 0))
      : (pressed ? 0.15 : (hover[t.id] || 0));
    if (alpha <= 0.001) continue;
    const d = document.createElement('div');
    d.className = 'hi';
    d.style.left = t.x + 'px';
    d.style.top = t.y + 'px';
    d.style.width = t.w + 'px';
    d.style.height = t.h + 'px';
    d.style.borderRadius = (t.radius || 8) + 'px';
    d.style.background = t.accent
      ? `rgba(0,0,0,${alpha.toFixed(4)})`
      : `rgba(0,107,100,${alpha.toFixed(4)})`;
    el.hiLayer.appendChild(d);
  }

  // Click rings.
  el.ringLayer.innerHTML = '';
  for (const c of CLICKS) {
    const dt = n - c.f;
    if (dt < 0 || dt >= 24) continue;
    const t = dt / 24;
    const r = 7 + 26 * t;
    const op = 0.85 * (1 - t);
    const mk = (stroke, width) => {
      const circle = document.createElementNS('http://www.w3.org/2000/svg', 'circle');
      circle.setAttribute('cx', String(c.pt.x));
      circle.setAttribute('cy', String(c.pt.y));
      circle.setAttribute('r', r.toFixed(3));
      circle.setAttribute('fill', 'none');
      circle.setAttribute('stroke', stroke);
      circle.setAttribute('stroke-width', String(width));
      circle.setAttribute('opacity', op.toFixed(4));
      el.ringLayer.appendChild(circle);
    };
    mk('#ffffff', 5);
    mk('#007970', 3);
  }

  // Cursor on top.
  const scale = cursorScale(n);
  el.cursor.style.left = (cur.x - 4).toFixed(3) + 'px';
  el.cursor.style.top = (cur.y - 4).toFixed(3) + 'px';
  el.cursor.style.transform = `scale(${scale})`;

  // Wait for images and one paint tick.
  const visible = [el.stage, el.mLight, el.mDark, el.mMenu, el.mTitleDark, el.sLight, el.sDark, el.sMenu, el.sToolsOk, el.wLight, el.wConnectOk, el.cursor];
  await Promise.all(visible.map((im) => im.decode().catch(() => {})));
  await new Promise((resolve) => requestAnimationFrame(() => resolve(true)));
  return true;
}

window.renderFrame = renderFrame;
window.__sceneInfo = { cursorAt, getScene, getTargets, CLICKS, FLIGHTS, TOTAL_FRAMES, FPS };
window.__initPromise = init();
