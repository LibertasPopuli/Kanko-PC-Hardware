'use strict';
// Küçük arayüz parçaları. Donanım adları her zaman metin olarak eklenir, HTML olarak yorumlanmaz.
const SVG = 'http://www.w3.org/2000/svg';

function add(el, attrs, kids) {
  for (const [k, v] of Object.entries(attrs || {})) {
    if (k.startsWith('on')) el.addEventListener(k.slice(2), v);
    else if (v !== undefined && v !== false) el.setAttribute(k, v === true ? '' : v);
  }
  el.append(...kids.flat().filter(x => x !== null && x !== undefined));
  return el;
}
const h = (tag, attrs, ...kids) => add(document.createElement(tag), attrs, kids);
const s = (tag, attrs, ...kids) => add(document.createElementNS(SVG, tag), attrs, kids);
const text = (el, v) => { if (el.textContent !== v) el.textContent = v; };

const fmt = (v, d = 0) => v === undefined || v === null || !isFinite(v) ? '–'
  : v.toLocaleString('tr-TR', { minimumFractionDigits: d, maximumFractionDigits: d });
function bytes(v) {
  const u = ['B', 'KB', 'MB', 'GB', 'TB'];
  let i = 0;
  while (v >= 1000 && i < 4) { v /= 1024; i++; }
  return `${fmt(v, i > 0 && v < 100 ? 1 : 0)} ${u[i]}`;
}
const rate = v => bytes(v) + '/sn';

/** 270 derecelik göstergeyi çizer. limits: [ılık, sıcak] eşikleri ve durum yazıları. */
function gauge(title, unit, max, limits, words) {
  const N = 41, lines = [];
  for (let i = 0; i < N; i++) {
    const a = (135 + i * 270 / (N - 1)) * Math.PI / 180, c = Math.cos(a), n = Math.sin(a);
    lines.push(s('line', { x1: 110 + c * 80, y1: 110 + n * 80, x2: 110 + c * 98, y2: 110 + n * 98 }));
  }
  const val = s('text', { class: 'val', x: 110, y: 119 }), who = h('div', { class: 'who' }), state = h('div', { class: 'state' });
  const el = h('div', { class: 'card gauge' }, h('div', { class: 'title' }, title), who,
    s('svg', { viewBox: '0 0 220 200', role: 'img', 'aria-label': title }, lines, val, s('text', { class: 'unit', x: 110, y: 144 }, unit)), state);
  return {
    el,
    set(v, name, detail, top = max) {
      const ok = v !== undefined && v !== null, on = ok ? Math.round(Math.min(1, v / top) * N) : 0;
      lines.forEach((l, i) => l.classList.toggle('on', i < on));
      const level = !ok || !limits ? 0 : v >= limits[1] ? 2 : v >= limits[0] ? 1 : 0;
      el.classList.toggle('warm', level === 1);
      el.classList.toggle('hot', level === 2);
      text(val, fmt(v)); text(who, name || ''); who.title = name || '';
      text(state, !ok ? 'Okunamıyor' : detail ?? words?.[level] ?? '');
    }
  };
}

/** Zaman grafiği. series: [{name, color, get(örnek)}]; en çok iki seri, tek eksen. */
function chart(title, series, opt) {
  const W = 600, H = 150, L = 4, T = 8, B = 20;
  const paths = series.map(x => s('path', { stroke: x.color, 'vector-effect': 'non-scaling-stroke' }));
  const cross = s('line', { class: 'cross', y1: T, y2: H - B, visibility: 'hidden', 'vector-effect': 'non-scaling-stroke' });
  const plot = s('svg', { viewBox: `0 0 ${W} ${H}`, preserveAspectRatio: 'none' },
    [0, .5, 1].map(f => s('line', { class: 'rule', x1: 0, x2: W, y1: T + f * (H - T - B), y2: T + f * (H - T - B), 'vector-effect': 'non-scaling-stroke' })), paths, cross);
  // Yazılar esnemesin diye grafiğin üstüne ayrı bir katman olarak konur.
  const top = h('span'), box = h('div', { class: 'chart' }, plot);
  const label = 'position:absolute;font-size:11px;color:var(--dim);';
  top.style.cssText = label + `right:2px;top:${T + 2}px`;
  const from = h('span'), now = h('span', {}, 'şimdi');
  from.style.cssText = label + 'left:0;bottom:0'; now.style.cssText = label + 'right:0;bottom:0';
  box.append(top, from, now);
  const vals = series.map(() => h('b'));
  const legend = h('div', { class: 'legend' }, series.map((x, i) => {
    const key = h('i'); key.style.background = x.color;
    return h('span', {}, series.length > 1 ? [key, x.name + ' '] : null, vals[i]);
  }));
  let data = [], hover = null;
  const span = 120000;

  function tip() {
    const t = document.getElementById('tip');
    if (!hover || !data.length) { cross.setAttribute('visibility', 'hidden'); return; }
    const r = box.getBoundingClientRect(), last = data[data.length - 1].time;
    const at = last - span * (1 - (hover.x - r.left) / r.width);
    const p = data.reduce((a, b) => Math.abs(b.time - at) < Math.abs(a.time - at) ? b : a);
    const x = W * (1 - (last - p.time) / span);
    cross.setAttribute('x1', x); cross.setAttribute('x2', x); cross.setAttribute('visibility', 'visible');
    t.textContent = new Date(p.time).toLocaleTimeString('tr-TR') + series.map(q => `\n${series.length > 1 ? q.name + ': ' : ''}${opt.format(q.get(p))}`).join('');
    t.hidden = false;
    t.style.left = Math.min(hover.x + 14, innerWidth - t.offsetWidth - 8) + 'px';
    t.style.top = Math.max(8, hover.y - t.offsetHeight - 10) + 'px';
  }
  box.addEventListener('pointermove', e => { hover = { x: e.clientX, y: e.clientY }; tip(); });
  box.addEventListener('pointerleave', () => { hover = null; document.getElementById('tip').hidden = true; tip(); });

  return {
    el: h('div', { class: 'card' }, h('div', { class: 'chart-head' }, h('h2', {}, title), legend), box),
    set(history) {
      const last = history[history.length - 1];
      data = history.filter(p => last.time - p.time <= span);
      const peak = Math.max(...data.flatMap(p => series.map(q => q.get(p) ?? 0)));
      const max = opt.max ?? Math.max(opt.min, peak * 1.15);
      series.forEach((q, i) => {
        let d = '', pen = 'M', prev = 0;
        for (const p of data) {
          const v = q.get(p);
          if (v === undefined || v === null || !isFinite(v)) { pen = 'M'; continue; }
          if (p.time - prev > 5000) pen = 'M'; // uyku sonrası boşluğu çizgiyle doldurma
          prev = p.time;
          d += `${pen}${(W * (1 - (last.time - p.time) / span)).toFixed(1)} ${(T + (1 - Math.min(1, v / max)) * (H - T - B)).toFixed(1)}`;
          pen = 'L';
        }
        paths[i].setAttribute('d', d);
        text(vals[i], opt.format(q.get(last)));
      });
      text(top, opt.format(max));
      text(from, '2 dk önce');
      tip();
    }
  };
}

function stats(names) {
  const map = {}, el = h('div', { class: 'stats' }, Object.entries(names).map(([k, n]) =>
    h('div', { class: 'stat' }, h('div', { class: 'k' }, n), map[k] = h('div', { class: 'v' }, '–'))));
  return { el, set: o => { for (const k in o) text(map[k], o[k]); } };
}

function meter(name) {
  const v = h('span'), fill = h('i'), bar = h('div', { class: 'bar' }, fill), n = h('span', {}, name);
  return {
    el: h('div', {}, h('div', { class: 'row' }, n, v), bar),
    set(pct, label, warn) { fill.style.width = Math.min(100, pct) + '%'; text(v, label); bar.classList.toggle('warn', !!warn); }
  };
}
