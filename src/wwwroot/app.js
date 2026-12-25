'use strict';
const host = window.chrome?.webview;
const app = { version: '', inventory: null, update: { state: 'checking' }, extras: { state: 'off' }, settings: { games: [] }, widgets: [], fps: { state: 'off' }, battery: [], reports: { items: [] }, clips: [], convert: { files: [], targets: [], results: [], mb: 5 }, clipQuery: '', clipFound: null, islandTab: 'small', setTab: 'general', help: new Set(), guide: 'home', settled: false, history: [], stats: new Map(), page: 'home', view: null, shape: '' };
const send = m => host?.postMessage(m);
const A = 'var(--a)', B = 'var(--b)';

// ---- Veri yardımcıları ----
function gpuOf(sample) {
  // Birden fazla kart varsa sıcaklık ve watt bilgisi en zengin olan (genelde harici kart) öne çıkar.
  return sample.gpus.reduce((a, b) => !a || b.sensors.length > a.sensors.length ? b : a, null);
}
function pick(gpu, type, ...names) {
  if (!gpu) return undefined;
  for (const n of names) {
    const x = gpu.sensors.find(q => q.type === type && q.name.toLowerCase().includes(n));
    if (x) return x.value;
  }
}
const gpu = {
  temp: g => pick(g, 'Temperature', 'gpu core', 'core', 'gpu'),
  hot: g => pick(g, 'Temperature', 'hot spot'),
  mem: g => pick(g, 'Temperature', 'memory junction', 'memory'),
  power: g => pick(g, 'Power', 'gpu package', 'package', 'gpu', 'core'),
  load: g => pick(g, 'Load', 'gpu core', 'd3d 3d'),
  clock: g => pick(g, 'Clock', 'gpu core'),
  memClock: g => pick(g, 'Clock', 'gpu memory'),
  volt: g => pick(g, 'Voltage', 'core'),
  used: g => pick(g, 'SmallData', 'gpu memory used', 'dedicated memory used'),
  total: g => pick(g, 'SmallData', 'gpu memory total'),
  fan: g => pick(g, 'Fan', 'fan'),
};
// İşlemci ve anakart sensörleri yalnızca kullanıcı açtıysa gelir.
const extraOf = (x, kind) => (x.extra || []).filter(q => q.kind === kind);
const cpuHw = x => extraOf(x, 'cpu')[0];
const real = v => v > 0 ? v : undefined; // sürücü okuyamadığında 0 döner
const cpuTemp = x => real(pick(cpuHw(x), 'Temperature', 'tctl/tdie', 'tdie', 'cpu package', 'core max', 'core average'));
const cpuPower = x => real(pick(cpuHw(x), 'Power', 'package'));
function boardTemp(x) {
  const parts = extraOf(x, 'board'), valid = v => v > 5 && v < 120;
  for (const p of parts) { const v = pick(p, 'Temperature', 'motherboard', 'system'); if (valid(v)) return v; }
  // Adları tanımlanmamış ASUS kartlarında Nuvoton NCT679x'in üçüncü girişi anakart sensörüdür.
  const v = pick(parts.find(p => /NCT679/.test(p.name)), 'Temperature', 'temperature #3');
  return valid(v) ? v : undefined;
}
function coreRows(x) {
  const rows = new Map();
  for (const q of cpuHw(x)?.sensors || []) {
    const m = /^(?:CPU )?Core #(\d+)( VID| \(SMU\))?$/.exec(q.name);
    if (!m) continue;
    const r = rows.get(+m[1]) || {}; rows.set(+m[1], r);
    if (q.type === 'Voltage') r.volt = q.value; else if (q.type === 'Power') r.power = q.value; else if (q.type === 'Clock') r.clock = q.value; else if (q.type === 'Temperature') r.temp = q.value;
  }
  return [...rows].sort((a, b) => a[0] - b[0]);
}
const devices = kind => (app.inventory || []).filter(d => d.kind === kind);
const diskName = d => [d.letters?.join(' '), devices('disk').find(q => q.index === d.index)?.name || `Disk ${d.index}`].filter(Boolean).join(' ');
const field = (d, label) => d?.fields.find(f => f.label === label)?.value;
const fanName = i => app.settings.fanNames?.[i] || `Fan ${i + 1}`;
const volt = v => v === undefined ? '–' : fmt(v, 3) + ' V';
const unit = (f, u, d) => v => v === undefined ? '–' : `${fmt(f ? f(v) : v, d)} ${u}`;
const deg = unit(null, '°C'), pct = v => v === undefined ? '–' : '%' + fmt(v), ghz = unit(v => v / 1000, 'GHz', 2), watt = unit(null, 'W', 0);

function uptime(ms) {
  const m = Math.floor(ms / 60000), d = Math.floor(m / 1440), hr = Math.floor(m / 60) % 24;
  return [d && d + ' gün', hr && hr + ' sa', !d && (m % 60) + ' dk'].filter(Boolean).join(' ');
}

// ---- Bütün sensörler tek listede; en düşük, en yüksek ve ortalama burada tutulur ----
const units = { Temperature: ['°C', 0], Load: ['%', 0], Clock: ['MHz', 0], Power: ['W', 1], Voltage: ['V', 3], Fan: ['RPM', 0], Control: ['%', 0], SmallData: ['MB', 0], Data: ['GB', 1], Throughput: ['MB/sn', 2] };
const kinds = { Temperature: 'Sıcaklık', Load: 'Kullanım', Clock: 'Saat hızı', Power: 'Güç', Voltage: 'Voltaj', Fan: 'Fan', Control: 'Fan hızı', SmallData: 'Bellek', Data: 'Veri', Throughput: 'Aktarım' };
function flatten(x) {
  const out = [], put = (group, id, name, value, u, d = 0) => { if (value !== undefined && value !== null) out.push({ group, id, name, value, u, d }); };
  const cpu = devices('cpu')[0]?.name || 'İşlemci';
  put(cpu, 'cpu', 'Toplam kullanım', x.cpu.load, '%', 0);
  x.cpu.cores.forEach((c, i) => { put(cpu, 'cl' + c.id, `İş parçacığı ${i + 1}, kullanım`, c.load, '%'); put(cpu, 'cc' + c.id, `İş parçacığı ${i + 1}, saat hızı`, c.clock, 'MHz'); });
  put('Bellek', 'mu', 'Kullanılan', x.mem.used / 2 ** 30, 'GB', 1);
  put('Bellek', 'mc', 'Ayrılan (sayfa dosyası dahil)', x.mem.commitUsed / 2 ** 30, 'GB', 1);
  for (const g of [...(x.extra || []), ...x.gpus]) for (const q of g.sensors) {
    const [u, d] = units[q.type] || ['', 1];
    put(g.name, q.id, `${q.name}, ${(kinds[q.type] || q.type).toLocaleLowerCase('tr')}`, q.type === 'Throughput' ? q.value / 2 ** 20 : q.value, u, d);
  }
  for (const k of x.disks) {
    const n = diskName(k);
    put(n, `dt${k.index}`, 'Sıcaklık', k.temp, '°C'); put(n, `da${k.index}`, 'Etkin süre', k.active, '%');
    put(n, `dr${k.index}`, 'Okuma', k.read / 2 ** 20, 'MB/sn', 1); put(n, `dw${k.index}`, 'Yazma', k.write / 2 ** 20, 'MB/sn', 1);
  }
  x.fans?.rpm.forEach((r, i) => { put('ARCTIC fan kontrolcüsü', 'fr' + i, `${fanName(i)}, devir`, r, 'RPM'); put('ARCTIC fan kontrolcüsü', 'fp' + i, `${fanName(i)}, hız ayarı`, x.fans.pct[i], '%'); });
  for (const n of x.net) { put(n.device, 'nd' + n.id, 'İndirme', n.down / 2 ** 20, 'MB/sn', 2); put(n.device, 'nu' + n.id, 'Yükleme', n.up / 2 ** 20, 'MB/sn', 2); }
  return out;
}
function track(list) {
  for (const q of list) {
    const t = app.stats.get(q.id);
    if (!t) app.stats.set(q.id, { min: q.value, max: q.value, sum: q.value, n: 1 });
    else { t.min = Math.min(t.min, q.value); t.max = Math.max(t.max, q.value); t.sum += q.value; t.n++; }
  }
}

// Ana ekrandaki tek cümle buradan çıkar. Sıcaklık beş saniye boyunca yüksekse söylenir, anlık sıçramalar söylenmez.
const full = v => v.used / v.total > .97;
const known = x => gpu.temp(gpuOf(x)) !== undefined || cpuTemp(x) !== undefined;
function concerns(x, hist) {
  const out = [], last = hist.slice(-5), held = (get, limit) => last.length === 5 && last.every(p => get(p) >= limit);
  const hot = (id, name, get, limit, hint) => { if (held(get, limit)) out.push({ id, page: id === 'board' ? 'hw' : id, text: `${name} çok sıcak, ${fmt(get(x))}°.`, hint }); };
  hot('cpu', 'İşlemci', cpuTemp, 92, 'Ağır bir iş sürüyorsa kısa süre normaldir. Uzun sürerse fanlara ve toza bak.');
  hot('gpu', 'Ekran kartı', p => gpu.temp(gpuOf(p)), 84, 'Oyunda kısa süre normaldir. Uzun sürerse kasanın hava akışına bak.');
  hot('board', 'Anakart', boardTemp, 70, 'Kasanın hava akışına bak.');
  hot('disk', 'Disk', p => Math.max(...p.disks.map(d => d.temp ?? 0)), 72, 'Büyük kopyalamalarda ısınır, iş bitince düşmesi gerekir.');
  if (held(p => p.mem.used / p.mem.total * 100, 92)) out.push({ id: 'mem', page: 'mem', text: 'Bellek neredeyse dolu.', hint: 'Kullanmadığın programları ve tarayıcı sekmelerini kapatmak yardımcı olur.' });
  for (const v of x.volumes) if (full(v)) out.push({ id: 'vol' + v.letter[0], page: 'disk', text: `${v.letter} diski dolmak üzere, ${bytes(v.total - v.used)} boş.`, hint: 'Kullanmadığın dosyaları silebilir ya da başka diske taşıyabilirsin.' });
  app.battery.forEach((b, i) => { if (b.online && !b.charging && b.percent !== null && b.percent <= 20) out.push({ id: 'bat' + i, page: 'hw', text: `${b.name} pili azaldı, %${b.percent}.`, hint: 'Yakında şarj etmen gerekecek.' }); });
  return out;
}

// ---- Sayfalar: her biri {el, set(örnek, geçmiş)} döndürür ----
// Donanım sekmelerinde ortak başlık ve sekmeler, diğer sayfalarda sayfanın kendi başlığı görünür.
const hardware = ['hw', 'cpu', 'gpu', 'mem', 'disk', 'fans', 'net', 'reports', 'sensors', 'parts'];
const tabRow = (label, list, now, go) => h('div', { class: 'views', role: 'group', 'aria-label': label }, list.map(([k, n]) => h('button', { id: 'v-' + k, 'aria-current': k === now && 'true', onclick: () => go(k) }, n)));
const title = (name, sub) => hardware.includes(app.page)
  ? [h('h1', {}, 'Donanım'), tabRow('Donanım bölümleri', hardware.map(k => [k, pages[k].name]), app.page, open), sub ? h('p', { class: 'sub' }, sub) : null]
  : [h('h1', {}, name), sub ? h('p', { class: 'sub' }, sub) : null];
const cpuChart = () => chart('Kullanım', [{ color: A, get: p => p.cpu.load }], { max: 100, format: pct });

const pages = {
  home: { name: 'Genel bakış', build() {
    const line = h('h1', { role: 'status' }), lead = h('p', { class: 'lead' }), list = h('div', { class: 'alerts' });
    const way = (k, n, t) => h('button', { id: 'w-' + k, onclick: () => open(k) }, h('strong', {}, n), h('span', {}, t), icon('go'));
    let shown = null, buttons = [];
    return { el: [line, lead, list, h('div', { class: 'ways' }, way('hw', 'Donanım', 'Sıcaklık, kullanım ve bağlı cihazlar'), way('convert', 'Dönüştür', 'PDF, Word, UDF ve resimler arasında çevir'), way('clip', 'Pano', 'Kopyaladıklarını bul, yeniden kullan'))],
      set(x, hist) {
        const all = concerns(x, hist), key = all.map(q => q.id).join();
        text(line, !all.length ? 'Her şey yolunda.' : all.length === 1 ? all[0].text : `${all.length} konuya bakmanda fayda var.`);
        text(lead, all.length ? all.length === 1 ? all[0].hint : '' : known(x) ? 'Sıcaklıklar normal, disklerde yeterince yer var.' : 'Disklerde yeterince yer var.');
        if (key !== shown) { shown = key; buttons = all.map(q => h('button', { class: all.length > 1 ? 'alert' : 'btn', id: 'a-' + q.id, onclick: () => open(q.page) })); list.replaceChildren(...buttons); }
        buttons.forEach((b, i) => text(b, all.length > 1 ? all[i].text : 'Ayrıntıya bak'));
      } };
  } },
  hw: { name: 'Özet', build(x0) {
    const sub = h('p', { class: 'sub' }), list = h('div', { class: 'rows' }), rows = {};
    const row = (k, page, name) => {
      const small = h('small'), n = h('div', { class: 'n' }), bar = h('i'), p = h('em'), use = h('div', { class: 'u' }, h('span', { class: 'bar' }, bar), p);
      rows[k] = (info, temp, level, share, warn, words) => { text(small, info); text(n, temp === undefined ? '' : fmt(temp) + '°'); n.dataset.level = level || 0;
        use.classList.toggle('words', !!words); bar.parentElement.hidden = share === undefined; bar.parentElement.classList.toggle('warn', !!warn); if (share !== undefined) bar.style.width = Math.min(100, share) + '%'; text(p, words ?? (share === undefined ? '' : pct(share))); };
      list.append(h('button', { id: 'r-' + k, onclick: () => open(page) }, h('div', {}, h('b', {}, name), small), n, use));
    };
    row('cpu', 'cpu', 'İşlemci'); row('gpu', 'gpu', 'Ekran kartı'); row('mem', 'mem', 'Bellek'); row('disk', 'disk', 'Depolama');
    if (x0.extra) row('board', 'parts', 'Anakart');
    if (x0.fans) row('fans', 'fans', 'Fanlar');
    row('net', 'net', 'Ağ');
    return { el: [...title(), sub, list, app.battery.length ? batteryCard() : null, app.extras.state === 'on' || localStorage.getItem('hideExtras') ? null : extrasCard(true)],
      set(x) {
        const g = gpuOf(x), heat = (v, a, b) => v >= b ? 2 : v >= a ? 1 : 0, m = x.mem.used / x.mem.total * 100;
        text(sub, `Bilgisayar ${uptime(x.uptimeMs)} süredir açık.`);
        rows.cpu(devices('cpu')[0]?.name || '', cpuTemp(x), heat(cpuTemp(x), 80, 92), x.cpu.load);
        rows.gpu(g?.name || 'Bulunamadı', gpu.temp(g), heat(gpu.temp(g), 70, 84), gpu.load(g));
        rows.mem(`${bytes(x.mem.total)} içinde ${bytes(x.mem.used)} kullanılıyor`, undefined, 0, m, m >= 92);
        const t = Math.max(...x.disks.map(d => d.temp ?? -1)), sum = k => x.volumes.reduce((a, v) => a + v[k], 0);
        rows.disk(x.volumes.map(v => `${v.letter} ${bytes(v.total - v.used)} boş`).join(', '), t > 0 ? t : undefined, heat(t, 60, 72), sum('total') ? sum('used') / sum('total') * 100 : undefined, x.volumes.some(full));
        rows.board?.(devices('board')[0]?.name || '', boardTemp(x), heat(boardTemp(x), 55, 70));
        if (x.fans) rows.fans?.(`${x.fans.rpm.filter(Boolean).length} fan dönüyor`);
        rows.net(x.net.map(n => n.device).join(', ') || 'Bağlı ağ yok', undefined, 0, undefined, false, x.net.length ? `↓ ${rate(x.net.reduce((a, n) => a + n.down, 0))}  ↑ ${rate(x.net.reduce((a, n) => a + n.up, 0))}` : '');
      } };
  } },
  cpu: { name: 'İşlemci', build(x) {
    const on = !!x.extra, st = stats({ ...(on && { temp: 'Sıcaklık', power: 'Güç' }), load: 'Kullanım', clock: 'En hızlı çekirdek', up: 'Açık kalma süresi' });
    const c = [cpuChart(), ...(on ? [chart('Sıcaklık', [{ color: A, get: cpuTemp }], { max: 100, format: deg }), chart('Güç', [{ color: A, get: cpuPower }], { min: 100, format: watt })] : [])];
    const cores = coreRows(x).map(([n]) => { const t = stats({ volt: 'İstenen voltaj', power: 'Güç' }); return { n, el: h('div', {}, h('b', {}, `Çekirdek ${n}`), t.el), set: t.set }; });
    const m = x.cpu.cores.map((_, i) => meter(`İş parç. ${i + 1}`));
    return { el: [...title('İşlemci', devices('cpu')[0]?.name || ''), h('div', { class: 'grid' }, h('div', { class: 'card' }, st.el), c.map(q => q.el),
      on ? cores.length ? h('div', { class: 'card' }, h('h2', {}, 'Çekirdek voltajı ve gücü'), h('div', { class: 'fans' }, cores.map(q => q.el))) : null : extrasCard(),
      h('div', { class: 'card' }, h('h2', {}, 'İş parçacıkları'), h('div', { class: 'cores' }, m.map(q => q.el))))],
      set(y, hist) {
        st.set({ ...(on && { temp: deg(cpuTemp(y)), power: watt(cpuPower(y)) }), load: pct(y.cpu.load), clock: ghz(y.cpu.clock), up: uptime(y.uptimeMs) });
        c.forEach(q => q.set(hist));
        const now = new Map(coreRows(y)); cores.forEach(q => { const r = now.get(q.n); if (r) q.set({ volt: volt(r.volt), power: unit(null, 'W', 1)(r.power) }); });
        y.cpu.cores.forEach((q, i) => m[i]?.set(q.load, `${pct(q.load)}  ${ghz(q.clock)}`));
      } };
  } },
  gpu: { name: 'Ekran kartı', build(x) {
    const k0 = gpuOf(x);
    if (!k0) return { el: [...title('Ekran kartı', ''), h('div', { class: 'card' }, h('p', { class: 'note' }, 'Okunabilen bir ekran kartı bulunamadı.'))], set() {} };
    const st = stats({ temp: 'Sıcaklık', hot: 'En sıcak nokta', mem: 'Bellek sıcaklığı', power: 'Güç', volt: 'Voltaj', load: 'Kullanım', clock: 'Çekirdek hızı', memClock: 'Bellek hızı', fan: 'Fan', vram: 'Bellek' });
    const line = (n, f, o) => chart(n, [{ color: A, get: p => f(gpuOf(p)) }], o);
    const c = [line('Sıcaklık', gpu.temp, { max: 100, format: deg }), line('Güç', gpu.power, { min: 100, format: watt }),
      line('Kullanım', gpu.load, { max: 100, format: pct }), line('Çekirdek hızı', gpu.clock, { min: 1000, format: ghz })];
    return { el: [...title('Ekran kartı', k0.name), h('div', { class: 'grid' }, h('div', { class: 'card' }, st.el)), h('div', { class: 'grid g2' }, c.map(q => q.el))],
      set(y, hist) {
        const k = gpuOf(y), used = gpu.used(k), total = gpu.total(k), fan = gpu.fan(k);
        st.set({ temp: deg(gpu.temp(k)), hot: deg(gpu.hot(k)), mem: deg(gpu.mem(k)), power: watt(gpu.power(k)), volt: volt(gpu.volt(k)), load: pct(gpu.load(k)),
          clock: ghz(gpu.clock(k)), memClock: ghz(gpu.memClock(k)), fan: fan === undefined ? '–' : fan < 1 ? 'Duruyor' : `${fmt(fan)} RPM`,
          vram: used === undefined ? '–' : `${fmt(used / 1024, 1)}${total ? ' / ' + fmt(total / 1024) : ''} GB` });
        c.forEach(q => q.set(hist));
      } };
  } },
  mem: { name: 'Bellek', build() {
    const st = stats({ used: 'Kullanılan', free: 'Boş', total: 'Toplam', commit: 'Ayrılan' });
    const c = chart('Kullanım', [{ color: A, get: p => p.mem.used / p.mem.total * 100 }], { max: 100, format: pct });
    return { el: [...title('Bellek', `${devices('ram').length || ''} modül`.trim()), h('div', { class: 'grid' }, h('div', { class: 'card' }, st.el), c.el), h('div', { class: 'grid g2' }, devices('ram').map(card))],
      set(x, hist) { st.set({ used: bytes(x.mem.used), free: bytes(x.mem.total - x.mem.used), total: bytes(x.mem.total), commit: bytes(x.mem.commitUsed) }); c.set(hist); } };
  } },
  disk: { name: 'Depolama', build(x) {
    const vols = x.volumes.map(v => meter(`${v.letter} ${v.label}`));
    const ds = x.disks.map(d => {
      const st = stats({ temp: 'Sıcaklık', active: 'Etkin süre', health: 'Windows sağlık durumu' }), get = (p, k) => p.disks.find(q => q.index === d.index)?.[k];
      const c = chart(diskName(d), [{ name: 'Okuma', color: A, get: p => get(p, 'read') }, { name: 'Yazma', color: B, get: p => get(p, 'write') }], { min: 2 ** 20, format: v => rate(v ?? 0) });
      st.el.style.marginTop = '14px'; c.el.append(st.el);
      return { el: c.el, set(y, hist) { const q = y.disks.find(z => z.index === d.index); c.set(hist); if (q) st.set({ temp: deg(q.temp ?? undefined), active: pct(q.active), health: field(devices('disk').find(z => z.index === d.index), 'Windows sağlık durumu') || '–' }); } };
    });
    return { el: [...title('Depolama', ''), h('div', { class: 'grid' }, h('div', { class: 'card' }, h('h2', {}, 'Doluluk'), h('div', { class: 'stack' }, vols.map(q => q.el)))), h('div', { class: 'grid g2' }, ds.map(q => q.el))],
      set(y, hist) {
        y.volumes.forEach((v, i) => { const p = v.used / v.total * 100; vols[i]?.set(p, `${bytes(v.used)} / ${bytes(v.total)}`, p > 90); });
        ds.forEach(q => q.set(y, hist));
      } };
  } },
  fans: { name: 'Fanlar', build(x) {
    if (!x.fans) return { el: [...title('Fanlar', ''), h('div', { class: 'card' }, h('p', { class: 'note' }, 'Bu sürüm, ARCTIC 10 kanallı USB fan kontrolcüsüne bağlı fanları gösterir. Kontrolcü bulunamadı. Takılıysa USB kablosunu ve SATA gücünü kontrol et, uygulama cihazı birkaç saniyede bir yeniden arar.'))], set() {} };
    const f = x.fans.rpm.map((_, i) => {
      const input = h('input', { value: fanName(i), maxlength: 24, 'aria-label': `Kanal ${i + 1} adı`, spellcheck: 'false', id: 'fan-' + i, onchange: e => { const v = e.target.value.trim(); send(`fan-name:${i}:${v}`); e.target.value = v || `Fan ${i + 1}`; },
        onkeydown: e => { if (e.key === 'Enter') e.target.blur(); } });
      const rpm = h('div', { class: 'v' }), m = meter(`Kanal ${i + 1}`);
      return { el: h('div', { class: 'card fan' }, input, h('div', { class: 'stat' }, rpm), m.el), set(r, p) { text(rpm, r ? `${fmt(r)} RPM` : 'Dönmüyor'); m.set(p, pct(p)); } };
    });
    return { el: [...title('Fanlar', 'Fan adına tıklayıp değiştirebilirsin, örneğin "Alt sol" ya da "Arka".'), h('div', { class: 'fans' }, f.map(q => q.el))],
      set(y) { y.fans?.rpm.forEach((r, i) => f[i].set(r, y.fans.pct[i])); } };
  } },
  net: { name: 'Ağ', build(x) {
    const c = x.net.map(n => {
      const get = (p, k) => p.net.find(q => q.id === n.id)?.[k];
      return chart(n.name, [{ name: 'İndirme', color: A, get: p => get(p, 'down') }, { name: 'Yükleme', color: B, get: p => get(p, 'up') }], { min: 100 * 1024, format: v => rate(v ?? 0) });
    });
    return { el: [...title('Ağ', x.net.map(n => n.device).join(', ') || 'Bağlı ağ yok'), h('div', { class: 'grid' }, c.map(q => q.el))], set(_, hist) { c.forEach(q => q.set(hist)); } };
  } },
  sensors: { name: 'Tümü', build(x) {
    const rows = new Map(), body = h('tbody');
    let group;
    for (const q of flatten(x)) {
      if (q.group !== group) body.append(h('tr', { class: 'group' }, h('td', { colspan: 5 }, group = q.group)));
      const c = [0, 1, 2, 3].map(() => h('td')); rows.set(q.id, c); body.append(h('tr', {}, h('td', {}, q.name), c));
    }
    return { el: [...title(), h('div', { class: 'head' }, h('p', { class: 'sub' }, 'Uygulama açıldığından beri en düşük, en yüksek ve ortalama'), h('button', { class: 'btn', id: 'stats-clear', onclick: () => { app.stats.clear(); } }, 'Değerleri sıfırla')),
      h('div', { class: 'card' }, h('table', {}, h('thead', {}, h('tr', {}, ['Sensör', 'Şu an', 'En düşük', 'En yüksek', 'Ortalama'].map(t => h('th', {}, t)))), body))],
      set(y) { for (const q of flatten(y)) { const c = rows.get(q.id), t = app.stats.get(q.id); if (c && t) [q.value, t.min, t.max, t.sum / t.n].forEach((v, i) => text(c[i], `${fmt(v, q.d)} ${q.u}`)); } } };
  } },
  parts: { name: 'Parçalar', build() {
    const names = { cpu: 'İşlemci', board: 'Anakart', gpu: 'Ekran kartı', ram: 'Bellek', disk: 'Diskler', monitor: 'Monitörler', net: 'Ağ', audio: 'Ses', os: 'İşletim sistemi' };
    if (!app.inventory) return { el: [...title('Donanım', 'Donanım listesi hazırlanıyor…')], set() {} };
    return { el: [...title('Donanım', 'Bu bilgisayarda takılı parçalar'), ...Object.entries(names).filter(([k]) => devices(k).length).map(([k, n]) => [h('h2', {}, n), h('div', { class: 'grid g2' }, devices(k).map(card))]).flat()], set() {} };
  } },
  convert: { name: 'Dönüştür', build() {
    const c = app.convert, one = c.files.length === 1;
    const zone = h('button', { class: 'drop' + (c.files.length ? ' small' : ''), id: 'conv-pick', disabled: c.busy, onclick: () => send('conv-pick') }, c.files.length ? null : icon('convert'), h('strong', {}, c.files.length ? 'Dosya ekle' : 'Dosyanı buraya bırak'), h('span', {}, c.files.length ? 'Bırak ya da tıkla' : 'ya da tıklayıp seç: PDF, Word, UDF, metin, resim'));
    const size = h('input', { id: 'conv-mb', class: 'mb', inputmode: 'decimal', value: String(c.mb).replace('.', ','), disabled: c.busy, 'aria-label': 'En fazla kaç MB', onchange: e => { const v = parseFloat(e.target.value.replace(',', '.')); if (v >= .1 && v <= 500) send('conv-mb:' + v); else e.target.value = String(app.convert.mb).replace('.', ','); } });
    const run = t => h('button', { class: 'btn', id: 'conv-' + t.id, disabled: c.busy, onclick: () => send('conv-run:' + t.id) }, t.name);
    const shrink = c.targets.find(t => t.id === 'shrink'), others = c.targets.filter(t => t.id !== 'shrink'), merge = c.targets.some(t => t.id === 'merge');
    return { el: [title('Dönüştür', 'Dosyaların bilgisayarından çıkmaz, asıl dosyan değişmez.'),
      zone, c.notice ? h('p', { class: 'note empty', role: 'status' }, c.notice) : null,
      c.files.length ? h('div', { class: 'card conv' },
        h('div', { class: 'head' }, h('h2', {}, one ? '1 dosya' : `${c.files.length} dosya`), h('button', { class: 'btn', id: 'conv-clear', disabled: c.busy, onclick: () => send('conv-clear') }, 'Listeyi boşalt')),
        h('ol', { class: 'files' }, c.files.map((f, i) => h('li', {}, h('span', {}, f), h('div', { class: 'mini' },
          merge && i ? h('button', { class: 'btn', id: 'up-' + i, disabled: c.busy, 'aria-label': `${f} yukarı`, onclick: () => send('conv-up:' + i) }, 'Yukarı') : null, h('button', { class: 'btn', id: 'rm-' + i, disabled: c.busy, 'aria-label': `${f} çıkar`, onclick: () => send('conv-remove:' + i) }, 'Çıkar'))))),
        c.busy ? h('div', { class: 'working', role: 'status' }, h('p', {}, c.total > 1 ? `Dönüştürülüyor, ${Math.min(c.done + 1, c.total)} / ${c.total}` : 'Dönüştürülüyor…'), h('div', { class: 'progress' }, h('i', { style: `width:${Math.max(6, 100 * c.done / Math.max(1, c.total))}%` }))) : [
          others.length ? [h('h3', {}, 'Şuna çevir'), h('div', { class: 'actions wrap' }, others.map(run))] : null,
          merge ? h('p', { class: 'note order' }, 'Tek PDF, dosyaları yukarıdaki sırayla birleştirir.') : null,
          shrink ? [h('h3', {}, 'Boyutunu küçült'), h('div', { class: 'actions wrap' }, h('label', { class: 'limit' }, 'En fazla', size, 'MB'), run(shrink))] : null].flat()) : null,
      c.results.length ? h('h2', {}, 'Son dönüştürülenler') : null,
      c.results.length ? h('div', { class: 'clips' }, c.results.map(convRow)) : null,
      h('div', { class: 'quiet' }, h('p', {}, 'E-imza dönüştürülen kopyaya geçmez. Oluşan UDF dosyasını göndermeden önce UYAP Editör’de kontrol et.'),
        h('p', {}, 'Kayıt klasörü: ', h('span', { class: 'path' }, c.folder || ''), ' ', h('button', { class: 'link', id: 'conv-open-folder', onclick: () => send('conv-folder-open') }, 'Aç')))].flat(), set() {} };
  } },
  clip: { name: 'Pano', build() {
    const { clip, clipPaused, tray } = app.settings;
    const list = h('div'), search = h('input', { id: 'clip-search', type: 'search', class: 'search', placeholder: 'Kopyaladıklarında ara', 'aria-label': 'Kopyaladıklarında ara', spellcheck: 'false', value: app.clipQuery, oninput: e => findClips(e.target.value) });
    let shown;
    return { el: [h('div', { class: 'head' }, h('div', {}, title('Pano', !clip ? 'Kopyaladıklarını saklar, sonra tek tıkla yeniden kopyalarsın.' : clipPaused ? 'Duraklatıldı, yeni kopyalar kaydedilmiyor.' : 'Bir kayda tıklayınca panoya kopyalanır, istediğin yere yapıştırırsın.')),
        h('div', { class: 'actions top' }, clip ? h('button', { class: 'btn', id: 'clip-pause', onclick: () => send(`set:clipPaused:${clipPaused ? 0 : 1}`) }, clipPaused ? 'Devam et' : 'Duraklat') : null,
          h('button', { class: 'btn', id: 'clip-clear', onclick: e => confirmClick(e.target, 'Silmek için tekrar bas', () => send('clip-clear')) }, 'Geçmişi sil'))),
      clip ? null : h('div', { class: 'card intro' }, h('p', { class: 'note' }, 'Kopyaladığın yazılar, linkler ve resimler şifrelenip yalnızca bu bilgisayarda saklanır, internete gönderilmez. Parola yöneticilerinin gizli işaretlediği kopyalar kaydedilmez, ama elle kopyaladığın bir parola kaydedilir.'),
        h('p', { class: 'note' }, 'Yazılar biçimsiz saklanır: kalın yazı ve renk gibi özellikler geri gelmez.'),
        h('div', { class: 'actions' }, h('button', { class: 'btn main', id: 'clip-on', onclick: () => send('set:clip:1') }, 'Pano geçmişini aç'))),
      clip && !tray ? h('p', { class: 'note tip' }, "Pencereyi kapatınca kayıt durur. Sürmesi için Ayarlar'dan “Tepside çalış” seçeneğini aç. ", h('button', { class: 'link', id: 'to-tray', onclick: () => goSettings('general') }, "Ayarlar'a git")) : null,
      search, list,
      clip ? h('p', { class: 'quiet' }, h('button', { class: 'link', id: 'clip-settings', onclick: () => goSettings('tools') }, 'Pano ayarları')) : null],
      set() {
        const key = [app.clips, app.clipFound];
        if (shown && key.every((k, i) => k === shown[i])) return;
        shown = key;
        const focus = list.contains(document.activeElement) && document.activeElement.id;
        const items = app.clipFound ? app.clips.filter(c => app.clipFound.has(c.id)) : app.clips;
        const part = (name, all) => all.length ? [h('h2', {}, name), h('div', { class: 'clips' }, all.map(clipRow))] : [];
        search.hidden = !app.clips.length; document.getElementById('clip-clear')?.toggleAttribute('disabled', !app.clips.some(c => !c.pinned));
        list.replaceChildren(...part('Sabitlenenler', items.filter(c => c.pinned)), ...part('Son kopyalananlar', items.filter(c => !c.pinned)),
          ...(items.length ? [] : [h('p', { class: 'note empty' }, app.clipFound ? 'Aramana uyan kayıt yok.' : clip ? 'Henüz bir şey kopyalanmadı. Herhangi bir programda bir şey kopyala, burada görünür.' : '')]));
        if (focus) document.getElementById(focus)?.focus();
      } };
  } },
  reports: { name: 'Oyunlar', build() {
    const { active, items } = app.reports, on = app.settings.report;
    const intro = active ? `${active} açık, değerler kaydediliyor.` : on ? 'Oyun bekleniyor. En az 2 dakika süren oyunların raporu çıkar.' : 'Oyun raporu kapalı.';
    return { el: [...title(), h('div', { class: 'head' }, h('p', { class: 'sub' }, intro), items.length ? h('button', { class: 'btn', onclick: e => confirmClick(e.target, 'Tümünü silmek için tekrar bas', () => send('reports-clear')) }, 'Raporları sil') : null),
      on || items.length ? null : h('div', { class: 'card' }, h('p', { class: 'note' }, 'Açarsan her oyundan sonra süre, sıcaklık ve güç özeti burada görünür.'), h('div', { class: 'actions' }, h('button', { class: 'btn main', onclick: () => send('set:report:1') }, 'Oyun raporunu aç'))),
      h('div', { class: 'grid' }, items.map(reportCard))], set() {} };
  } },
  guide: { name: 'Nasıl kullanılır', build() { return { el: guidePage(), set() {} }; } },
  settings: { name: 'Ayarlar', build() {
    const v = app.settings, msg = h('p', { class: 'note' }), check = h('button', { class: 'btn', id: 'update-check', onclick: () => send('check') }, 'Güncelleme denetle'), go = h('button', { class: 'btn main', onclick: () => send('install') }, 'İndir ve yeniden başlat');
    const devs = app.battery.map(b => b.name).join(', ');
    const part = (name, ...kids) => h('section', {}, name ? h('h2', {}, name) : null, ...kids);
    const days = h('select', { id: 'clip-days', onchange: e => send('clip-days:' + e.target.value) }, [[1, '1 gün'], [3, '3 gün'], [7, '7 gün'], [30, '30 gün']].map(([d, n]) => h('option', { value: d, selected: d === v.clipDays }, n)));
    const tabs = {
      general: ['Genel', () => [part('Çalışma şekli',
          toggle('tray', 'Tepside çalış', 'Pencereyi kapatınca saatin yanında çalışmaya devam eder.'),
          toggle('autostart', 'Windows ile birlikte aç', v.tray ? 'Bilgisayar açılınca tepside sessizce başlar.' : 'Bilgisayar açılınca pencere de açılır.', v.tray ? null : 'Pencere görünmeden sessizce başlaması için “Tepside çalış” seçeneğini de aç.')),
        part('Güncelleme', msg, h('div', { class: 'actions' }, go, check, h('button', { class: 'btn', id: 'show-news', onclick: () => welcome(true) }, 'Yenilikleri göster'))),
        part('Hakkında', h('p', { class: 'note' }, 'Uygulama donanımı yalnızca okur, hiçbir ayarını değiştirmez. İnternete yalnızca güncellemeler ve sürücü kurulumu için bağlanır.'), h('div', { class: 'actions' }, h('button', { class: 'btn', id: 'repo', onclick: () => send('repo') }, 'GitHub sayfasını aç')))]],
      windows: ['Ada ve mini pencere', () => [part('Ada',
          toggle('island', 'Adayı göster', 'Ekranın üst ortasında durur, fareyi götürünce büyür.', 'Küçükken altındaki pencereye tıklamanı engellemez.'), v.island ? islandPanel(v) : null),
        part('Mini pencere', toggle('mini', 'Mini pencereyi göster', 'Hep üstte duran küçük gösterge.', 'Sürükleyip istediğin monitöre koyabilirsin. Çift tıklayınca ana pencere açılır.'),
          v.mini ? h('div', { class: 'panel' }, h('h3', {}, 'Görünenler'), itemPicker('mini', v.miniItems), v.miniItems.includes('clip') ? h('p', { class: 'info' }, 'Son kopyaladıkların mini pencerede hep açıkta durur. Ekranını paylaşırken aklında olsun.') : null, fpsStatus(v.miniItems)) : null)]],
      devices: ['Donanım', () => [extrasCard(),
        part('Oyunlar ve cihazlar', toggle('report', 'Oyun raporu', 'Her oyundan sonra süre, sıcaklık ve güç özeti çıkarır.', 'Oyunları yalnızca çalışan programların adından tanır, oyuna hiçbir şekilde dokunmaz.'), v.report ? gamesBox() : null,
          toggle('battery', 'Kablosuz cihazların pili', v.battery && devs ? `Bulunan: ${devs}` : v.battery ? 'Şu anda bağlı kablosuz cihaz bulunamadı.' : 'Fare, klavye ve kulaklık gibi cihazların pilini gösterir.', 'Bluetooth cihazların ve Logitech, Razer, SteelSeries, Corsair, HyperX, JBL gibi markaların USB alıcılı birçok modelinin pili okunur.'))]],
      tools: ['Pano ve Dönüştür', () => [part('Pano', toggle('clip', 'Pano geçmişi', 'Kopyaladıklarını şifreli olarak bu bilgisayarda saklar.', 'Kapatınca yeni kopyalar kaydedilmez, eski kayıtlar durur. Silmek için Pano sayfasındaki “Geçmişi sil” düğmesini kullan.'),
          h('label', { class: 'field' }, h('span', {}, 'Kayıtlar ne kadar dursun', h('small', {}, 'Sabitlediklerin silinmez.')), days)),
        part('Dönüştür', h('div', { class: 'field' }, h('span', {}, 'Kayıt klasörü', h('small', { class: 'path' }, app.convert.folder || '')), h('button', { class: 'btn', id: 'conv-folder', onclick: () => send('conv-folder') }, 'Değiştir')))]],
    };
    return { el: [...title('Ayarlar'), tabRow('Ayar bölümleri', Object.entries(tabs).map(([k, t]) => [k, t[0]]), app.setTab, goSettings), h('div', { class: 'settings' }, tabs[app.setTab][1]())],
      set() {
        const u = app.update;
        text(msg, `Yüklü sürüm: ${app.version || 'örnek'}. ${updateText(u)}`); go.hidden = !['available', 'downloading'].includes(u.state); go.disabled = u.state === 'downloading';
        check.disabled = ['checking', 'downloading', 'dev'].includes(u.state);
      } };
  } },
};

function clipTime(t) {
  const d = new Date(t), clock = d.toLocaleTimeString('tr-TR', { hour: '2-digit', minute: '2-digit' });
  return d.toDateString() === new Date().toDateString() ? clock : `${d.toLocaleDateString('tr-TR', { day: 'numeric', month: 'short' })} ${clock}`;
}
function convRow(r) {
  return h('div', { class: 'clip result' }, h('div', { class: 'body' }, h('strong', { class: r.error ? 'bad' : null }, r.error ? r.source : r.name), h('small', {}, r.error || [r.source, r.note].filter(Boolean).join('. '))),
    r.error ? null : h('div', { class: 'side' }, h('div', { class: 'mini' }, h('button', { class: 'btn', id: 'o-' + r.id, onclick: () => send('conv-open:' + r.id) }, 'Aç'), h('button', { class: 'btn', id: 's-' + r.id, onclick: () => send('conv-show:' + r.id) }, 'Klasörde göster'))));
}
// Dosya pencerenin neresine bırakılırsa bırakılsın Dönüştür sayfasına eklenir.
let dragging = 0;
const hasFiles = e => e.dataTransfer?.types.includes('Files');
addEventListener('dragenter', e => { if (hasFiles(e)) { dragging++; if (app.page !== 'convert') open('convert'); document.body.classList.add('dropping'); } });
addEventListener('dragleave', e => { if (hasFiles(e) && --dragging <= 0) { dragging = 0; document.body.classList.remove('dropping'); } });
addEventListener('dragover', e => { e.preventDefault(); e.dataTransfer.dropEffect = hasFiles(e) ? 'copy' : 'none'; });
addEventListener('drop', e => { e.preventDefault(); dragging = 0; document.body.classList.remove('dropping'); if (e.dataTransfer.files.length) host?.postMessageWithAdditionalObjects('conv-drop', e.dataTransfer.files); });
function clipRow(c) {
  return h('div', { class: 'clip' },
    h('button', { class: 'body', id: 'c-' + c.id, title: 'Kopyala', onclick: () => send('clip-copy:' + c.id) },
      c.thumb ? h('img', { src: 'data:image/jpeg;base64,' + c.thumb, alt: c.text }) : h('span', { class: 'ctext ' + c.kind }, c.text)),
    h('div', { class: 'side' }, h('span', { class: 'when' }, clipTime(c.time)),
      h('div', { class: 'mini' }, h('button', { class: 'btn', id: 'p-' + c.id, onclick: () => send(`clip-pin:${c.id}:${c.pinned ? 0 : 1}`) }, c.pinned ? 'Sabiti kaldır' : 'Sabitle'), h('button', { class: 'btn', id: 'd-' + c.id, onclick: () => send('clip-delete:' + c.id) }, 'Sil'))));
}
let findTimer;
function findClips(q) {
  app.clipQuery = q; clearTimeout(findTimer);
  if (!q.trim()) { app.clipFound = null; draw(); return; }
  findTimer = setTimeout(() => send('clip-find:' + q), 120);
}
function clipCopied(m) {
  const when = document.getElementById('c-' + m.id)?.parentElement.querySelector('.when');
  if (!when) return;
  const old = clipTime(app.clips.find(c => c.id === m.id)?.time);
  when.classList.toggle('ok', m.ok); text(when, m.ok ? 'Kopyalandı' : 'Kopyalanamadı, tekrar dene');
  setTimeout(() => { when.classList.remove('ok'); text(when, old); }, 1500);
}
function card(d) { return h('div', { class: 'card device' }, h('h2', {}, d.name), h('dl', {}, d.fields.map(f => [h('dt', {}, f.label), h('dd', {}, f.value)]).flat())); }
function toggle(key, name, info, more) {
  const on = !!app.settings[key], shown = app.help.has(key);
  return h('div', { class: 'toggle' }, h('div', {}, h('div', { class: 'name' }, h('span', { id: 't-' + key }, name),
      more ? h('button', { class: 'help', id: 'h-' + key, 'aria-label': `${name}: ayrıntı`, 'aria-expanded': String(shown), onclick: () => { if (!app.help.delete(key)) app.help.add(key); redraw(); } }, '?') : null),
      h('div', { class: 'info' }, info), more && shown ? h('div', { class: 'info more' }, more) : null),
    h('button', { class: 'switch', role: 'switch', id: 's-' + key, 'aria-checked': String(on), 'aria-labelledby': 't-' + key, onclick: () => send(`set:${key}:${on ? 0 : 1}`) }));
}
const redraw = () => { app.view = null; draw(); };
function goSettings(tab) { app.setTab = tab; if (app.page === 'settings') { redraw(); document.querySelector('main').scrollTop = 0; } else open('settings'); }
// Her parça bir satır: solda adı, sağında seçenekleri. Başlıkta yazan, seçenekte tekrar edilmez.
function itemPicker(list, chosen, max) {
  const names = { tool: 'Araçlar', fps: 'Oyun', cpu: 'İşlemci', gpu: 'Ekran kartı', mem: 'Bellek', board: 'Anakart', net: 'İnternet', disk: 'Disk sıcaklığı', fan: 'Fanlar', bat: 'Piller' };
  const spun = w => !w.key.startsWith('fan:') || chosen.includes(w.key) || app.stats.get('fr' + w.key.slice(4))?.max > 0; // boş kanallar görünmesin
  const all = app.widgets.filter(w => (w.group !== 'tool' || list !== 'small') && spun(w)), groups = new Map(), m = app.history.at(-1)?.mem;
  for (const w of all) groups.set(w.group, [...(groups.get(w.group) || []), w]);
  if (!groups.size) return h('p', { class: 'info' }, 'Değerler hazırlanıyor…');
  const locked = all.some(w => w.sensors) && app.extras.state !== 'on', noClip = all.some(w => w.key === 'clip') && !app.settings.clip;
  const example = w => !m ? '' : w.key === 'mem' ? ` (${pct(m.used / m.total * 100)})` : w.key === 'memGb' ? ` (${bytes(m.used)})` : '';
  return h('div', {}, h('div', { class: 'picker' }, [...groups].map(([g, items]) => {
    const head = names[g] || `${g.slice(4)} diski`;
    return h('div', { class: 'pick', role: 'group', 'aria-label': head }, h('div', { class: 'pickhead' }, head), h('div', { class: 'opts' }, items.map(w => {
      const on = chosen.includes(w.key);
      return h('label', { class: w.sensors && locked || w.key === 'clip' && noClip ? 'off' : null }, h('input', { type: 'checkbox', id: `i-${list}-${w.key}`, checked: on, disabled: !on && max && chosen.length >= max, onchange: e => send(`item:${list}:${e.target.checked ? 1 : 0}:${w.key}`) }), w.name + example(w));
    })));
  })),
    locked ? h('p', { class: 'info picknote' }, 'Soluk değerler için işlemci ve anakart sensörleri açık olmalı. ', h('button', { class: 'link', id: 'to-sensors-' + list, onclick: () => goSettings('devices') }, 'Sensör ayarına git')) : null,
    noClip ? h('p', { class: 'info picknote' }, 'Pano’nun görünmesi için geçmişi açık olmalı. ', h('button', { class: 'link', id: 'to-clip-' + list, onclick: () => goSettings('tools') }, 'Pano ayarına git')) : null,
    all.some(w => w.key === 'fps') && !chosen.includes('fps') ? h('p', { class: 'info picknote' }, 'FPS yönetici izni ister.') : null);
}
function fpsStatus(...lists) {
  if (!lists.some(l => l.includes('fps'))) return null;
  const { state, message } = app.fps;
  const line = state === 'on' ? 'FPS okunuyor. Oyun öndeyken görünür; Vulkan ve OpenGL oyunlarında çıkmayabilir.' : state === 'starting' ? 'FPS için yönetici izni bekleniyor…' : message || 'FPS başlatılıyor…';
  return h('div', { class: 'fpsline' }, h('p', { class: 'info', role: 'status' }, line), message ? h('button', { class: 'btn', onclick: () => send('fps-retry') }, 'Tekrar dene') : null);
}
function islandPanel(v) {
  const pick = h('select', { id: 'screen', onchange: e => send('island-screen:' + e.target.value) }, v.screens.map(q => h('option', { value: q.id, selected: q.id === v.islandScreen }, q.name)));
  return h('div', { class: 'panel' }, h('h3', {}, 'Ada seçenekleri'),
    v.screens.length > 1 ? h('label', { class: 'field' }, 'Hangi ekranda dursun', pick) : null,
    toggle('islandHide', 'Boştayken gizle', 'Fareyi ekranın üst ortasına değdirince açılır.'),
    toggle('islandHideFullscreen', 'Tam ekranda gizle', 'Oyun ya da video ekranı kaplarken görünmez. Oyunda FPS görmek istiyorsan kapat.'),
    h('h3', {}, 'Adada görünenler'), islandTabs(v));
}
// Küçük hâl ve her sayfa ayrı sekmedir; seçili sekmenin içeriği altında düzenlenir.
function islandTabs(v) {
  if (app.pageCount && v.pages.length > app.pageCount && app.pageWanted) app.islandTab = v.pages[v.pages.length - 1].id;
  if (v.pages.length !== app.pageCount) app.pageWanted = false;
  app.pageCount = v.pages.length;
  const i = v.pages.findIndex(p => p.id === app.islandTab), page = v.pages[i];
  if (!page) app.islandTab = 'small';
  const go = id => { app.islandTab = id; redraw(); };
  const tab = (id, name) => h('button', { class: 'tab', id: 'tab-' + id, 'aria-pressed': String(id === app.islandTab), onclick: () => go(id) }, name);
  const small = v.islandSmall, chosen = page ? page.items : small;
  return h('div', {}, h('div', { class: 'tabs' }, tab('small', 'Küçükken'), h('span', { class: 'sep' }), v.pages.map(p => tab(p.id, p.name)),
      h('button', { class: 'tab plus', id: 'page-add', disabled: v.pages.length >= v.maxPages, onclick: () => { app.pageWanted = true; send('page-add'); } }, '+ Sayfa ekle')),
    page ? [h('div', { class: 'pagebar' }, h('label', {}, 'Sayfa adı', h('input', { id: 'page-name', value: page.name, maxlength: 16, spellcheck: 'false', onchange: e => send(`page-name:${page.id}:${e.target.value}`) })),
        v.pages.length > 1 ? [h('button', { class: 'btn', id: 'page-left', disabled: i === 0, onclick: () => send(`page-move:${page.id}:-1`) }, 'Sola al'), h('button', { class: 'btn', id: 'page-right', disabled: i === v.pages.length - 1, onclick: () => send(`page-move:${page.id}:1`) }, 'Sağa al'),
          h('button', { class: 'btn', id: 'page-del', onclick: e => confirmClick(e.target, 'Silmek için tekrar bas', () => send('page-remove:' + page.id)) }, 'Sayfayı sil')] : null),
      h('p', { class: 'info gap' }, v.pages.length > 1 ? 'Ada açıkken fare tekerleğiyle ya da sayfa adına tıklayarak geçersin. Son baktığın sayfa hatırlanır.' : 'Birden fazla sayfan olunca fare tekerleğiyle aralarında geçersin.')]
      : h('p', { class: 'info gap' }, `Küçükken en çok 3 değer görünür (${small.length}/3 seçili).`),
    page ? itemPicker('page-' + page.id, page.items) : itemPicker('small', small, 3), fpsStatus(chosen));
}
function gamesBox() {
  const input = h('input', { id: 'game', placeholder: 'örnek: oyun.exe', maxlength: 80, 'aria-label': 'Oyunun program adı', spellcheck: 'false' });
  return h('form', { class: 'games', onsubmit: e => { e.preventDefault(); if (input.value.trim()) send('game-add:' + input.value.trim()); } },
    h('div', { class: 'info' }, 'CS2, LoL, World of Tanks, PUBG ve yaygın 20 kadar oyun hazır tanınır. Listede olmayan bir oyunun program adını ekleyebilirsin.'),
    h('div', { class: 'addrow' }, input, h('button', { class: 'btn' }, 'Oyun ekle')),
    app.settings.games.map(g => h('div', { class: 'addrow' }, h('span', { class: 'gname' }, g), h('button', { class: 'btn', type: 'button', onclick: () => send('game-remove:' + g) }, 'Çıkar'))));
}
function confirmClick(button, question, act) {
  if (button.dataset.sure) return act();
  const old = button.textContent; button.dataset.sure = '1'; button.textContent = question;
  setTimeout(() => { delete button.dataset.sure; button.textContent = old; }, 4000);
}
function duration(sec) { const m = Math.floor(sec / 60); return m >= 60 ? `${Math.floor(m / 60)} sa ${m % 60} dk` : `${m} dk`; }
function reportCard(r) {
  const cell = (k, v, extra) => h('div', { class: 'stat' }, h('div', { class: 'k' }, k), h('div', { class: 'v' }, v, extra ? h('small', {}, ' ' + extra) : null));
  const both = (name, st, f) => st ? cell(name, f(st.average), `en fazla ${f(st.max)}`) : null;
  return h('div', { class: 'card' }, h('div', { class: 'chart-head' }, h('h2', {}, r.game), h('span', { class: 'when' }, new Date(r.start).toLocaleString('tr-TR', { day: 'numeric', month: 'long', hour: '2-digit', minute: '2-digit' }))),
    [['Oyun', cell('Süre', duration(r.seconds)), both('FPS', r.fps, unit(null, '', 0))],
      ['Ekran kartı', both('Sıcaklık', r.gpuTemp, deg), both('Güç', r.gpuPower, watt), both('Kullanım', r.gpuLoad, pct), r.gpuWh ? cell('Harcadığı', r.gpuWh >= 1000 ? `${fmt(r.gpuWh / 1000, 2)} kWh` : `${fmt(r.gpuWh)} Wh`) : null],
      ['İşlemci', both('Sıcaklık', r.cpuTemp, deg), both('Kullanım', r.cpuLoad, pct)],
      ['Bellek', both('Kullanılan', r.memUsedGb, unit(null, 'GB', 1))]].filter(q => q.slice(1).some(Boolean)).map(([name, ...cells]) => h('div', { class: 'rep' }, h('b', {}, name), h('div', { class: 'stats' }, cells))));
}
function batteryCard() {
  return h('div', { class: 'card batteries' }, h('h2', {}, 'Kablosuz cihazlar'), h('div', { class: 'grid g2' }, app.battery.map(b => {
    const m = meter(b.name), known = b.percent !== null && b.percent !== undefined;
    m.set(known ? b.percent : 0, b.online && !known ? 'Bağlı, pilini bildirmiyor' : !b.online ? known ? `Uykuda, son %${b.percent}` : 'Uykuda ya da kapalı' : `${b.approximate ? 'Yaklaşık ' : ''}%${b.percent}${b.charging ? ', şarj oluyor' : ''}`, known && b.online && !b.charging && b.percent <= 20);
    return m.el;
  })));
}
function extrasCard(home) {
  const later = () => { localStorage.setItem('hideExtras', '1'); send('extras-off'); redraw(); };
  const { state, message } = app.extras, busy = state === 'starting' || state === 'installing', on = state === 'on';
  const status = { starting: 'Yönetici izni bekleniyor…', installing: 'PawnIO sürücüsü indirilip kuruluyor…', on: 'Açık. Sensörler okunuyor.' }[state] || message;
  return h('div', { class: 'card extras' }, h('h2', {}, 'İşlemci ve anakart sensörleri'),
    status ? h('p', { class: 'status', role: 'status' }, status) : null,
    h('p', { class: 'note' }, 'İşlemci sıcaklığı, voltajı ve gücü ile anakart sıcaklığını gösterir. İlk açılışta PawnIO sürücüsünü kurar ve uygulama her açıldığında yönetici izni ister.'),
    h('p', { class: 'note' }, 'FACEIT hile koruması bu sürücüyü engelliyor. FACEIT oynuyorsan açma. Sürücüyü sonradan Windows Ayarları, Uygulamalar bölümünden kaldırabilirsin.'),
    h('div', { class: 'actions' }, on ? h('button', { class: 'btn', onclick: () => send('extras-off') }, 'Kapat')
      : h('button', { class: 'btn main', disabled: busy, onclick: () => send('extras-on') }, message ? 'Tekrar dene' : 'Sensörleri aç'),
      home && !busy ? h('button', { class: 'btn', onclick: later }, 'Burada gösterme') : message && !on ? h('button', { class: 'btn', onclick: () => send('extras-off') }, 'Kapalı kalsın') : null));
}
function updateText(u) {
  return u.message || { checking: 'Güncelleme denetleniyor…', current: 'En güncel sürümü kullanıyorsun.', available: `Sürüm ${u.version} hazır.`, downloading: `Sürüm ${u.version} indiriliyor, %${u.progress}` }[u.state] || '';
}

// ---- Çatı ----
function banner() {
  const el = document.getElementById('banner'), u = app.update, show = ['available', 'downloading'].includes(u.state);
  el.hidden = !show;
  if (show) el.replaceChildren(h('span', {}, u.state === 'available' && !u.message ? `Yeni güncelleme var: sürüm ${u.version}` : updateText(u)),
    h('button', { class: 'btn main', disabled: u.state === 'downloading', onclick: () => send('install') }, 'İndir ve yeniden başlat'));
}
const icon = k => s('svg', { viewBox: '0 0 24 24', class: 'icon', 'aria-hidden': 'true' }, s('path', { d: { go: 'M9 6l6 6-6 6', convert: 'M6 3h8l4 4v5M14 3v4h4M6 3v18h5M14 17h7m-3-3 3 3-3 3' }[k] }));
function nav() {
  const links = list => list.map(([k, name]) => h('button', { 'aria-current': (k === app.page || k === 'hw' && hardware.includes(app.page)) && 'page', onclick: () => open(k) }, name));
  document.getElementById('links').replaceChildren(...links([['home', 'Genel bakış'], ['hw', 'Donanım'], ['convert', 'Dönüştür'], ['clip', 'Pano']]));
  document.getElementById('ends').replaceChildren(...links([['guide', 'Nasıl kullanılır'], ['settings', 'Ayarlar']]));
}
function open(k) {
  const page = document.getElementById('page');
  app.page = k; app.view = null; nav(); draw();
  document.querySelector('main').scrollTop = 0;
  if (document.activeElement === document.body) document.querySelector('nav [aria-current]')?.focus();
  page.classList.remove('enter'); void page.offsetWidth; page.classList.add('enter');
}
// Sayfa yalnızca donanım yapısı değişince baştan kurulur; aksi halde değerler yerinde güncellenir.
function shapeOf(x) {
  const base = [app.page, !!app.inventory, x.cpu.cores.length, x.gpus.map(g => g.id), x.disks.map(d => d.index), x.volumes.map(v => v.letter), x.net.map(n => n.id), !!x.fans, !!x.extra, app.extras];
  if (app.page === 'hw') base.push(app.battery);
  if (app.page === 'guide') base.push(app.settings.island, app.settings.mini, app.settings.clip, app.settings.report);
  if (app.page === 'settings') base.push(app.settings, app.convert.folder, app.battery.map(b => b.name), app.widgets, app.fps, x.fans?.rpm.filter(Boolean).length);
  if (app.page === 'clip') base.push(app.settings.clip, app.settings.clipPaused, app.settings.tray);
  if (app.page === 'convert') base.push({ ...app.convert, mb: 0 }); // sınır değişince sayfa kurulmaz, yoksa o sırada basılan düğme boşa gider
  if (app.page === 'reports') base.push(app.reports, app.settings.report);
  if (app.page === 'sensors') base.push(flatten(x).map(q => q.id));
  return JSON.stringify(base);
}
function draw() {
  const x = app.history[app.history.length - 1], page = document.getElementById('page');
  if (!x) { page.replaceChildren(h('p', { class: 'sub' }, 'Sensörler okunuyor…')); return; }
  const shape = shapeOf(x);
  if (!app.view || shape !== app.shape) {
    document.getElementById('tip').hidden = true;
    app.view = pages[app.page].build(x); app.shape = shape;
    // Bir anahtara basınca sayfa yeniden kurulur; odak aynı yerde kalsın.
    const focus = page.contains(document.activeElement) && document.activeElement.id;
    page.replaceChildren(...app.view.el.flat().filter(Boolean));
    if (focus) document.getElementById(focus)?.focus();
  }
  app.view.set(x, app.history);
}
function receive(m) {
  if (m.type === 'sample') {
    app.history.push(m.data); if (app.history.length > 180) app.history.shift();
    track(flatten(m.data));
    if (!document.hidden) draw();
  } else if (m.type === 'inventory') { app.inventory = m.devices; draw(); }
  else if (m.type === 'app') { app.version = m.version; app.seen = m.seen; app.first = m.first; text(document.getElementById('foot'), `Sürüm ${m.version}`); if (!app.settled) { app.settled = true; welcome(); } }
  else if (m.type === 'settings') { app.settings = m; moveFanNames(); draw(); }
  else if (m.type === 'widgets') { app.widgets = m.items; draw(); }
  else if (m.type === 'fps') { app.fps = m; draw(); }
  else if (m.type === 'battery') { app.battery = m.devices; draw(); }
  else if (m.type === 'reports') { app.reports = m; draw(); }
  else if (m.type === 'clips') { app.clips = m.items; if (app.clipFound) findClips(app.clipQuery); if (app.page === 'clip') draw(); }
  else if (m.type === 'clipFound') { if (m.query === app.clipQuery) { app.clipFound = new Set(m.ids); if (app.page === 'clip') draw(); } }
  else if (m.type === 'clipCopied') clipCopied(m);
  else if (m.type === 'convert') { app.convert = m; if (['convert', 'settings'].includes(app.page)) draw(); }
  else if (m.type === 'extras') { app.extras = m; draw(); }
  else if (m.type === 'update') { app.update = m; banner(); if (app.page === 'settings') draw(); }
}
// 1.2 ve öncesinde fan adları tarayıcı deposundaydı; bir kez ayarlara taşınır.
function moveFanNames() {
  for (let i = 0; i < 10; i++) {
    const old = localStorage.getItem('fan' + i);
    if (old) { localStorage.removeItem('fan' + i); if (!app.settings.fanNames?.[i]) send(`fan-name:${i}:${old}`); }
  }
}
nav(); draw();
if (host) { host.addEventListener('message', e => receive(e.data)); send('ready'); }
else { const d = document.createElement('script'); d.src = 'demo.js'; document.body.append(d); } // tarayıcıda örnek veriyle açılır
