'use strict';
// Uygulama dışında, tarayıcıda arayüzü denemek için uydurma veriler.
document.getElementById('foot').textContent = 'Örnek veri';
const demoExtras = !location.search.includes('kapali');
const G = 2 ** 30, wave = (t, p, a, b) => a + (b - a) * (.5 + .35 * Math.sin(t / p) + .15 * Math.sin(t / p * 3.7));
const q = (type, name, value) => ({ id: `/gpu/${type}/${name}`, type, name, value });
function fake(i, time) {
  const cores = Array.from({ length: 16 }, (_, c) => ({ id: `0,${c}`, load: wave(i + c * 7, 6 + c % 5, 2, 70), clock: wave(i + c * 3, 9, 3600, 5300) }));
  return { time, uptimeMs: 19e6 + i * 1000, cpu: { load: wave(i, 11, 8, 62), clock: Math.max(...cores.map(c => c.clock)), cores },
    mem: { used: wave(i, 40, 13, 16) * G, total: 31.2 * G, commitUsed: 21 * G, commitTotal: 36 * G },
    gpus: [{ id: '/gpu', name: 'Örnek GeForce RTX', sensors: [q('Temperature', 'GPU Core', wave(i, 30, 48, 74)), q('Temperature', 'GPU Hot Spot', wave(i, 30, 59, 87)), q('Clock', 'GPU Core', wave(i, 14, 900, 1950)), q('Clock', 'GPU Memory', 2375),
      q('Load', 'GPU Core', wave(i, 12, 10, 97)), q('Power', 'GPU Package', wave(i, 13, 40, 205)), q('Voltage', 'GPU Core', wave(i, 14, .75, 1.05)), q('Fan', 'GPU Fan 1', 1420), q('SmallData', 'GPU Memory Used', 4300), q('SmallData', 'GPU Memory Total', 8192)] }],
    disks: [{ index: 0, read: wave(i, 5, 0, 9e7), write: wave(i, 8, 0, 4e7), active: 12, temp: 46 }, { index: 1, read: 2e5, write: 0, active: 0, temp: null }],
    volumes: [{ letter: 'C:', label: 'Windows', used: 610 * G, total: 931 * G }, { letter: 'D:', label: 'Oyunlar', used: 850 * G, total: 894 * G }],
    net: [{ id: 'e', name: 'Ethernet', device: 'Örnek 2.5G Ethernet', down: wave(i, 6, 0, 8e6), up: wave(i, 9, 0, 9e5), linkSpeed: 1e9 }],
    fans: { rpm: [980, 1010, 995, 1240, 1235, 1250, 870, 0, 0, 0], pct: [40, 40, 40, 50, 50, 50, 35, 40, 40, 40] },
    extra: demoExtras ? [
      { id: '/cpu', kind: 'cpu', name: 'Örnek Ryzen', sensors: [q('Temperature', 'Core (Tctl/Tdie)', wave(i, 20, 52, 84)), q('Power', 'Package', wave(i, 12, 35, 120)),
        ...cores.slice(0, 8).flatMap((c, n) => [q('Voltage', `Core #${n + 1} VID`, wave(i + n, 9, 1.05, 1.32)), q('Power', `Core #${n + 1} (SMU)`, wave(i + n, 9, 1, 12))])] },
      { id: '/lpc', kind: 'board', name: 'Nuvoton NCT6799D', sensors: [q('Temperature', 'Temperature #3', 37)] }] : null };
}
receive({ type: 'inventory', devices: [
  { kind: 'cpu', name: 'Örnek Ryzen 8 çekirdek', fields: [{ label: 'Çekirdek', value: '8' }, { label: 'Temel hız', value: '4,5 GHz' }] },
  { kind: 'ram', name: 'Örnek DDR5-6000', fields: [{ label: 'Boyut', value: '16 GB' }, { label: 'Yuva', value: 'DIMM_A2' }] }, { kind: 'ram', name: 'Örnek DDR5-6000', fields: [{ label: 'Boyut', value: '16 GB' }, { label: 'Yuva', value: 'DIMM_B2' }] },
  { kind: 'disk', index: 0, name: 'Örnek NVMe 1TB', fields: [{ label: 'Windows sağlık durumu', value: 'Sağlıklı' }] }, { kind: 'disk', index: 1, name: 'Örnek SATA SSD', fields: [{ label: 'Windows sağlık durumu', value: 'Sağlıklı' }] }] });
if (demoExtras) receive({ type: 'extras', state: 'on' });
receive({ type: 'update', state: 'available', version: '1.1.0' });
for (let i = 0; i < 120; i++) receive({ type: 'sample', data: fake(i, Date.now() - (120 - i) * 1000) });
let step = 120;
setInterval(() => receive({ type: 'sample', data: fake(step++, Date.now()) }), 1000);
