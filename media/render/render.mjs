#!/usr/bin/env node
// Technical renderer for FancyADBMirror.mp4.
// Uses Edge (headless, local HTTP page) + CDP screenshots + ffmpeg.
// All intermediate files stay outside the repository (in the temp work dir).

import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import http from 'node:http';
import { fileURLToPath } from 'node:url';
import { spawn, spawnSync } from 'node:child_process';
import { once } from 'node:events';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);
const REPO = path.resolve(__dirname, '..', '..');
const MEDIA = path.join(REPO, 'media');
const DESIGN = path.join(REPO, 'design');

const TOTAL_FRAMES = 1800;
const FPS = 60;
const CONTROL_FRAMES = [
  ['01-settings.png', 462],
  ['02-russian.png', 244],
  ['03-paired.png', 1042],
  ['04-live.png', 1432],
  ['05-next.png', 1532],
  ['06-stopped.png', 1760],
  ['07-theme-menu.png', 501],
  ['08-dark.png', 565],
];

function parseArgs(argv) {
  const opts = {
    preview: null,
    keepWork: false,
    crf: 18,
    output: path.join(MEDIA, 'FancyADBMirror.mp4'),
    framesDir: path.join(MEDIA, 'frames'),
  };
  for (let i = 0; i < argv.length; i++) {
    const a = argv[i];
    if (a === '--preview') opts.preview = argv[++i].split(',').map((x) => parseInt(x.trim(), 10)).filter(Number.isFinite);
    else if (a === '--keep-work') opts.keepWork = true;
    else if (a === '--crf') opts.crf = parseInt(argv[++i], 10);
    else if (a === '--output') opts.output = path.resolve(argv[++i]);
    else if (a === '--frames-dir') opts.framesDir = path.resolve(argv[++i]);
    else throw new Error('unknown argument: ' + a);
  }
  return opts;
}

function findTool(envName, candidates, label) {
  const list = [];
  if (process.env[envName]) list.push(process.env[envName]);
  list.push(...candidates);
  for (const p of list) {
    if (p && fs.existsSync(p)) return p;
  }
  throw new Error(`${label} not found. Set ${envName}. Tried: ${list.join('; ')}`);
}

const EDGE = findTool('EDGE_PATH', [
  'C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe',
  'C:\\Program Files\\Microsoft\\Edge\\Application\\msedge.exe',
  'C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe',
  'C:\\Program Files (x86)\\Google\\Chrome\\Application\\chrome.exe',
], 'Edge/Chromium');

const FFMPEG = findTool('FFMPEG_PATH', [
  'C:\\Program Files\\ShareX\\ffmpeg.exe',
  'C:\\Program Files\\Virtual Desktop Streamer\\ffmpeg.exe',
  'C:\\Users\\kirkap\\AppData\\Local\\Programs\\Type\\resources\\bin\\ffmpeg.exe',
  'C:\\Users\\kirkap\\AppData\\Roaming\\com.jelleglebbeek.youtube-dl-gui\\bin\\ffmpeg.exe',
], 'ffmpeg');

const FFPROBE = findTool('FFPROBE_PATH', [
  'C:\\Program Files\\Virtual Desktop Streamer\\ffprobe.exe',
  'C:\\Users\\kirkap\\AppData\\Roaming\\com.jelleglebbeek.youtube-dl-gui\\bin\\ffprobe.exe',
], 'ffprobe');

const PYTHON = process.env.PYTHON_PATH || 'python';

const MIME = {
  '.html': 'text/html; charset=utf-8',
  '.js': 'text/javascript; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.svg': 'image/svg+xml; charset=utf-8',
  '.json': 'application/json; charset=utf-8',
  '.png': 'image/png',
};

function startServer(assetsDir) {
  return new Promise((resolve, reject) => {
    const server = http.createServer((req, res) => {
      try {
        const url = new URL(req.url, 'http://127.0.0.1');
        let file = null;
        if (url.pathname === '/' || url.pathname === '/page.html') file = path.join(__dirname, 'page.html');
        else if (url.pathname === '/scene.js') file = path.join(__dirname, 'scene.js');
        else if (url.pathname === '/scene.css') file = path.join(__dirname, 'scene.css');
        else if (url.pathname.startsWith('/assets/')) {
          const name = path.basename(decodeURIComponent(url.pathname.slice('/assets/'.length)));
          file = path.join(assetsDir, name);
        } else if (url.pathname.startsWith('/media/')) {
          const name = path.basename(decodeURIComponent(url.pathname.slice('/media/'.length)));
          file = path.join(MEDIA, name);
        }
        if (!file || !fs.existsSync(file)) {
          res.writeHead(404, { 'Content-Type': 'text/plain' });
          res.end('not found');
          return;
        }
        const ext = path.extname(file).toLowerCase();
        res.writeHead(200, { 'Content-Type': MIME[ext] || 'application/octet-stream', 'Cache-Control': 'no-store' });
        fs.createReadStream(file).pipe(res);
      } catch (e) {
        res.writeHead(500, { 'Content-Type': 'text/plain' });
        res.end(String(e));
      }
    });
    server.on('error', reject);
    server.listen(0, '127.0.0.1', () => resolve(server));
  });
}

async function waitFor(fn, timeoutMs, intervalMs, label) {
  const start = Date.now();
  let lastErr = null;
  while (Date.now() - start < timeoutMs) {
    try {
      const v = await fn();
      if (v) return v;
    } catch (e) {
      lastErr = e;
    }
    await new Promise((r) => setTimeout(r, intervalMs));
  }
  throw new Error(`timeout waiting for ${label}${lastErr ? ': ' + lastErr.message : ''}`);
}

class CDP {
  constructor(wsUrl) {
    this.wsUrl = wsUrl;
    this.nextId = 0;
    this.pending = new Map();
    this.ws = null;
  }
  async open() {
    this.ws = new WebSocket(this.wsUrl);
    await new Promise((resolve, reject) => {
      this.ws.addEventListener('open', () => resolve(), { once: true });
      this.ws.addEventListener('error', (e) => reject(new Error('CDP websocket error: ' + (e.message || e.type))), { once: true });
    });
    this.ws.addEventListener('message', (ev) => {
      let msg;
      try { msg = JSON.parse(typeof ev.data === 'string' ? ev.data : Buffer.from(ev.data).toString('utf8')); }
      catch { return; }
      if (msg.id && this.pending.has(msg.id)) {
        const { resolve, reject } = this.pending.get(msg.id);
        this.pending.delete(msg.id);
        if (msg.error) reject(new Error(`CDP ${msg.error.message || JSON.stringify(msg.error)}`));
        else resolve(msg.result);
      }
    });
  }
  send(method, params = {}) {
    const id = ++this.nextId;
    return new Promise((resolve, reject) => {
      this.pending.set(id, { resolve, reject });
      try { this.ws.send(JSON.stringify({ id, method, params })); }
      catch (e) { this.pending.delete(id); reject(e); }
    });
  }
  close() {
    try { this.ws && this.ws.close(); } catch {}
  }
}

async function launchEdge(profileDir, pageUrl) {
  fs.mkdirSync(profileDir, { recursive: true });
  const args = [
    '--headless=new',
    '--disable-gpu',
    '--hide-scrollbars',
    '--mute-audio',
    '--no-first-run',
    '--no-default-browser-check',
    '--disable-extensions',
    '--disable-background-networking',
    '--disable-component-update',
    '--disable-sync',
    '--disable-default-apps',
    '--disable-features=Translate,MediaRouter,OptimizationHints',
    '--force-device-scale-factor=1',
    '--window-size=1920,1080',
    '--remote-debugging-port=0',
    `--user-data-dir=${profileDir}`,
    pageUrl,
  ];
  const proc = spawn(EDGE, args, { stdio: ['ignore', 'ignore', 'pipe'], windowsHide: true });
  let stderr = '';
  proc.stderr.on('data', (d) => { stderr += d.toString(); if (stderr.length > 8000) stderr = stderr.slice(-8000); });
  const portFile = path.join(profileDir, 'DevToolsActivePort');
  const port = await waitFor(() => {
    if (proc.exitCode !== null) throw new Error('Edge exited early: ' + stderr.slice(-1000));
    if (!fs.existsSync(portFile)) return null;
    const first = fs.readFileSync(portFile, 'utf8').split(/\r?\n/)[0].trim();
    return /^\d+$/.test(first) ? parseInt(first, 10) : null;
  }, 20000, 100, 'Edge DevTools port');
  const target = await waitFor(async () => {
    const res = await fetch(`http://127.0.0.1:${port}/json/list`);
    const list = await res.json();
    return list.find((t) => t.type === 'page' && t.url && t.url.includes('page.html')) || null;
  }, 15000, 100, 'Edge page target');
  return { proc, port, target, getStderr: () => stderr };
}

async function evalExpr(cdp, expression, awaitPromise = true) {
  const r = await cdp.send('Runtime.evaluate', { expression, awaitPromise, returnByValue: true });
  if (r.exceptionDetails) {
    const text = r.exceptionDetails.exception?.description || r.exceptionDetails.text || JSON.stringify(r.exceptionDetails);
    throw new Error('page evaluate failed: ' + text);
  }
  return r.result ? r.result.value : undefined;
}

async function capturePng(cdp) {
  let shot;
  try {
    shot = await cdp.send('Page.captureScreenshot', { format: 'png', fromSurface: true, captureBeyondViewport: false, optimizeForSpeed: true });
  } catch {
    shot = await cdp.send('Page.captureScreenshot', { format: 'png', fromSurface: true, captureBeyondViewport: false });
  }
  return Buffer.from(shot.data, 'base64');
}

function runFfmpeg(args, label) {
  return new Promise((resolve, reject) => {
    const p = spawn(FFMPEG, args, { stdio: ['ignore', 'ignore', 'pipe'], windowsHide: true });
    let err = '';
    p.stderr.on('data', (d) => { err += d.toString(); if (err.length > 8000) err = err.slice(-8000); });
    p.on('error', reject);
    p.on('close', (code) => {
      if (code === 0) resolve();
      else reject(new Error(`${label} failed (exit ${code}): ${err.slice(-2000)}`));
    });
  });
}

function runCapture(cmd, args, label) {
  const r = spawnSync(cmd, args, { encoding: 'utf8', windowsHide: true, maxBuffer: 64 * 1024 * 1024 });
  if (r.error) throw r.error;
  if (r.status !== 0) throw new Error(`${label} failed (exit ${r.status}): ${r.stderr || r.stdout}`);
  return r.stdout;
}

function moovBeforeMdat(file) {
  const fd = fs.openSync(file, 'r');
  try {
    const size = fs.fstatSync(fd).size;
    const chunk = Buffer.alloc(Math.min(size, 4 * 1024 * 1024));
    fs.readSync(fd, chunk, 0, chunk.length, 0);
    const moov = chunk.indexOf(Buffer.from('moov'));
    const mdat = chunk.indexOf(Buffer.from('mdat'));
    return { moov, mdat, faststart: moov >= 0 && mdat >= 0 && moov < mdat };
  } finally {
    fs.closeSync(fd);
  }
}

async function main() {
  const opts = parseArgs(process.argv.slice(2));
  const workDir = process.env.FANCY_RENDER_WORK || path.join(os.tmpdir(), 'opencode', 'fancyadb-render');
  const assetsDir = path.join(workDir, 'assets');
  const profileDir = path.join(workDir, 'profile');
  const previewDir = path.join(workDir, 'preview');
  const tempOut = path.join(workDir, 'FancyADBMirror.tmp.mp4');

  fs.rmSync(workDir, { recursive: true, force: true });
  fs.mkdirSync(assetsDir, { recursive: true });
  fs.mkdirSync(previewDir, { recursive: true });

  console.log('work dir:', workDir);
  console.log('edge:', EDGE);
  console.log('ffmpeg:', FFMPEG);
  console.log('ffprobe:', FFPROBE);

  const prep = spawnSync(PYTHON, [
    path.join(__dirname, 'prepare_assets.py'),
    '--design', DESIGN,
    '--media', MEDIA,
    '--out', assetsDir,
  ], { stdio: 'inherit', windowsHide: true });
  if (prep.status !== 0) throw new Error('prepare_assets.py failed');

  const server = await startServer(assetsDir);
  const port = server.address().port;
  const pageUrl = `http://127.0.0.1:${port}/page.html`;
  let edge = null;
  let cdp = null;
  let ff = null;
  let ok = false;

  try {
    edge = await launchEdge(profileDir, pageUrl);
    cdp = new CDP(edge.target.webSocketDebuggerUrl);
    await cdp.open();
    await cdp.send('Page.enable');
    await cdp.send('Runtime.enable');
    await waitFor(async () => await evalExpr(cdp, '!!window.__initPromise', false), 15000, 100, 'page script');
    await cdp.send('Emulation.setDeviceMetricsOverride', { width: 1920, height: 1080, deviceScaleFactor: 1, mobile: false });
    await evalExpr(cdp, 'window.__initPromise');
    const dims = await evalExpr(cdp, '({w: window.innerWidth, h: window.innerHeight, dpr: window.devicePixelRatio, href: location.href, ready: !!window.__sceneInfo})', false);
    console.log('viewport:', dims);
    if (dims.w !== 1920 || dims.h !== 1080) throw new Error('unexpected viewport: ' + JSON.stringify(dims));

    if (opts.preview) {
      for (const n of opts.preview) {
        await evalExpr(cdp, `window.renderFrame(${n})`);
        const png = await capturePng(cdp);
        const file = path.join(previewDir, `frame-${String(n).padStart(4, '0')}.png`);
        fs.writeFileSync(file, png);
        console.log('preview', n, '->', file, png.length, 'bytes');
      }
      ok = true;
      return;
    }

    // Cursor diagnostics for the required 766..792 window.
    const motion = await evalExpr(cdp, `(() => {
      const c = window.__sceneInfo.cursorAt;
      const out = [];
      for (let n = 760; n <= 795; n++) {
        const p = c(n);
        const q = c(n + 1);
        out.push({ n, x: +p.x.toFixed(3), y: +p.y.toFixed(3), d: +Math.hypot(q.x - p.x, q.y - p.y).toFixed(3) });
      }
      return out;
    })()`, false);
    const seg = motion.filter((m) => m.n >= 766 && m.n <= 792);
    console.log('cursor 766..792 (n,x,y,delta-to-next):');
    console.log(seg.map((m) => `${m.n}:${m.x},${m.y} d=${m.d}`).join(' | '));

    const ffArgs = [
      '-hide_banner', '-loglevel', 'error', '-y',
      '-f', 'image2pipe', '-framerate', String(FPS), '-vcodec', 'png', '-i', '-',
      '-an',
      '-vf', 'scale=out_color_matrix=bt709:out_range=tv,format=yuv420p,setparams=color_primaries=bt709:color_trc=bt709:colorspace=bt709:range=tv',
      '-c:v', 'libx264', '-preset', 'slow', '-crf', String(opts.crf),
      '-profile:v', 'high', '-level:v', '4.2', '-pix_fmt', 'yuv420p',
      '-r', String(FPS), '-fps_mode', 'cfr',
      '-g', '120', '-keyint_min', '120', '-sc_threshold', '0',
      '-color_range', 'tv', '-colorspace', 'bt709', '-color_primaries', 'bt709', '-color_trc', 'bt709',
      '-x264-params', 'colorprim=bt709:transfer=bt709:colormatrix=bt709',
      '-movflags', '+faststart',
      '-map_metadata', '-1', '-metadata', 'title=FancyADBMirror',
      '-metadata:s:v:0', 'encoder=',
      '-fflags', '+bitexact', '-flags:v', '+bitexact',
      tempOut,
    ];
    ff = spawn(FFMPEG, ffArgs, { stdio: ['pipe', 'ignore', 'pipe'], windowsHide: true });
    let ffErr = '';
    ff.stderr.on('data', (d) => { ffErr += d.toString(); if (ffErr.length > 8000) ffErr = ffErr.slice(-8000); });
    const ffClosed = new Promise((resolve, reject) => {
      ff.on('error', reject);
      ff.on('close', (code) => code === 0 ? resolve() : reject(new Error(`ffmpeg failed (exit ${code}): ${ffErr.slice(-2000)}`)));
    });

    const started = Date.now();
    for (let n = 0; n < TOTAL_FRAMES; n++) {
      await evalExpr(cdp, `window.renderFrame(${n})`);
      const png = await capturePng(cdp);
      if (!ff.stdin.write(png)) await once(ff.stdin, 'drain');
      if (n % 60 === 0 || n === TOTAL_FRAMES - 1) {
        const elapsed = (Date.now() - started) / 1000;
        const rate = (n + 1) / Math.max(elapsed, 0.001);
        console.log(`frame ${n + 1}/${TOTAL_FRAMES}  ${elapsed.toFixed(1)}s  ${rate.toFixed(1)} fps`);
      }
    }
    ff.stdin.end();
    await ffClosed;
    ff = null;

    if (!fs.existsSync(tempOut)) throw new Error('ffmpeg output missing');
    fs.mkdirSync(path.dirname(opts.output), { recursive: true });
    fs.copyFileSync(tempOut, opts.output);
    console.log('encoded:', opts.output, fs.statSync(opts.output).size, 'bytes');

    // Extract control frames from the decoded final MP4.
    fs.mkdirSync(opts.framesDir, { recursive: true });
    for (const [name, frame] of CONTROL_FRAMES) {
      const outFile = path.join(opts.framesDir, name);
      await runFfmpeg([
        '-hide_banner', '-loglevel', 'error', '-y',
        '-i', opts.output,
        '-vf', `select=eq(n\\,${frame})`,
        '-fps_mode', 'passthrough', '-frames:v', '1',
        outFile,
      ], `extract ${name}`);
      console.log('frame', frame, '->', outFile, fs.statSync(outFile).size, 'bytes');
    }

    // ffprobe verification.
    const probeRaw = runCapture(FFPROBE, [
      '-v', 'error', '-count_frames',
      '-show_entries', 'stream=index,codec_type,codec_name,profile,level,width,height,pix_fmt,r_frame_rate,avg_frame_rate,nb_read_frames,nb_frames,duration,color_range,color_space,color_transfer,color_primaries,bit_rate:stream_tags:format=duration,size,bit_rate,format_name:format_tags',
      '-of', 'json', opts.output,
    ], 'ffprobe');
    const probe = JSON.parse(probeRaw);
    const v = (probe.streams || []).find((s) => s.codec_type === 'video');
    const audio = (probe.streams || []).filter((s) => s.codec_type === 'audio');
    const fsInfo = moovBeforeMdat(opts.output);
    const size = fs.statSync(opts.output).size;
    const checks = {
      codec_h264: v && v.codec_name === 'h264',
      profile_high: v && v.profile === 'High',
      level_4_2: v && String(v.level) === '42',
      size_1920x1080: v && v.width === 1920 && v.height === 1080,
      pix_fmt_yuv420p: v && v.pix_fmt === 'yuv420p',
      r_frame_rate_60_1: v && v.r_frame_rate === '60/1',
      avg_frame_rate_60_1: v && v.avg_frame_rate === '60/1',
      frames_1800: v && String(v.nb_read_frames) === '1800',
      duration_30: v && Number(v.duration) === 30 && Number(probe.format.duration) === 30,
      bt709: v && v.color_space === 'bt709' && v.color_primaries === 'bt709' && v.color_transfer === 'bt709' && v.color_range === 'tv',
      no_audio: audio.length === 0,
      faststart: fsInfo.faststart,
      size_under_10mb: size <= 10 * 1024 * 1024,
    };
    const summary = {
      output: opts.output,
      size_bytes: size,
      size_mb: +(size / (1024 * 1024)).toFixed(3),
      format: probe.format,
      video: v,
      audio_streams: audio.length,
      faststart: fsInfo,
      checks,
      cursor_766_792: seg,
    };
    fs.writeFileSync(path.join(workDir, 'ffprobe-summary.json'), JSON.stringify(summary, null, 2));
    console.log('FFPROBE_SUMMARY ' + JSON.stringify(summary, null, 2));
    const failed = Object.entries(checks).filter(([, val]) => !val).map(([k]) => k);
    if (failed.length) throw new Error('ffprobe checks failed: ' + failed.join(', '));
    ok = true;
  } finally {
    if (ff) { try { ff.stdin.end(); } catch {} try { ff.kill(); } catch {} }
    if (cdp) cdp.close();
    if (edge) { try { edge.proc.kill(); } catch {} }
    await new Promise((r) => server.close(r));
    if (ok && !opts.keepWork) {
      try { fs.rmSync(workDir, { recursive: true, force: true }); } catch {}
    } else {
      console.log('work dir kept:', workDir);
    }
  }
}

main().catch((e) => {
  console.error('RENDER FAILED:', e && e.stack ? e.stack : e);
  process.exitCode = 1;
});
