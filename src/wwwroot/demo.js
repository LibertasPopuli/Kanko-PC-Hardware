'use strict';
// Uygulama dışında, tarayıcıda arayüzü denemek için uydurma veriler.
{ const seen = new URLSearchParams(location.search).get('seen'); receive({ type: 'app', version: '1.7.0', first: seen === 'ilk', seen: seen === 'ilk' ? null : seen || '1.7.0' }); }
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
if (!demoExtras) receive({ type: 'settings', battery: true, games: [] });
else {
  receive({ type: 'settings', tray: true, autostart: false, mini: true, report: true, battery: true, games: ['ornekoyun'], fanNames: { 0: 'Alt sol', 6: 'Arka' },
    miniItems: ['cpuTemp', 'cpuLoad', 'gpuTemp', 'gpuLoad', 'fps'], island: true, islandSmall: ['cpuLoad', 'gpuTemp', 'fps'], maxPages: 6, clip: true, clipPaused: false, clipDays: 7, pages: [{ id: 'genel', name: 'Genel', items: ['cpuLoad', 'gpuTemp', 'mem', 'vol:C:'] }, { id: 'pano', name: 'Pano', items: ['clip'] }, { id: 'oyun', name: 'Oyun', items: ['fps', 'gpuTemp'] }],
    islandHide: false, islandHideFullscreen: true, islandScreen: 'a', screens: [{ id: 'a', name: 'Monitör 1, 1920×1080, ana' }, { id: 'b', name: 'Monitör 2, 1920×1080' }] });
  const w = (group, note, ...list) => list.map(([key, name]) => ({ key, name, group, note }));
  const need = 'İşlemci ve anakart sensörleri açık olmalı';
  receive({ type: 'widgets', items: [...w('tool', 'Pano geçmişi açık olmalı', ['clip', 'Pano']), ...w('tool', null, ['convert', 'Dosya dönüştürme']), ...w('fps', 'Yönetici izni ister', ['fps', 'FPS']), ...w('cpu', need, ['cpuTemp', 'İşlemci sıcaklığı'], ['cpuPower', 'İşlemci gücü']), ...w('cpu', null, ['cpuLoad', 'İşlemci kullanımı'], ['cpuClock', 'İşlemci saat hızı']),
    ...w('gpu', null, ['gpuTemp', 'Ekran kartı sıcaklığı'], ['gpuLoad', 'Ekran kartı kullanımı'], ['gpuPower', 'Ekran kartı gücü'], ['vram', 'Ekran belleği'], ['gpuFan', 'Ekran kartı fanı']), ...w('mem', null, ['mem', 'Bellek kullanımı'], ['memGb', 'Kullanılan bellek']),
    ...w('board', need, ['boardTemp', 'Anakart sıcaklığı']), ...w('net', null, ['netDown', 'İndirme hızı'], ['netUp', 'Yükleme hızı']), ...w('vol', null, ['vol:C:', 'C: doluluk'], ['free:C:', 'C: boş alan'], ['vol:D:', 'D: doluluk'], ['free:D:', 'D: boş alan']),
    ...w('disk', null, ['diskTemp:0', 'Örnek NVMe 1TB sıcaklığı']), ...w('fan', null, ['fan:0', 'Alt sol'], ['fan:1', 'Fan 2'], ['fan:6', 'Arka']), ...w('bat', null, ['bat:a', 'DeathAdder V3 Pro pili'], ['bat:b', 'Cloud III Wireless pili'])] });
  const ago = m => Date.now() - m * 6e4;
  receive({ type: 'clips', items: [{ id: '1', kind: 'text', time: ago(2), text: 'Sayın müvekkil,\nduruşma günü 14 Ocak saat 10.30 olarak belirlenmiştir. Belgelerinizi en geç bir hafta önce iletmenizi rica ederim.' }, { id: '2', kind: 'link', time: ago(9), text: 'https://github.com/LibertasPopuli/Kanko-PC-Hardware' },
    { id: '3', kind: 'image', time: ago(30), text: 'Resim 1×1', thumb: 'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==' }, { id: '4', kind: 'text', time: ago(2000), text: 'Saygılarımla,\nAv. Örnek Örnekoğlu', pinned: true }, { id: '5', kind: 'text', time: ago(1600), text: 'uzun'.repeat(120) }] });
  const t = (...list) => list.map(([id, name]) => ({ id, name }));
  receive({ type: 'convert', mb: 5, folder: 'C:\\Users\\Örnek\\Documents\\Kanko Dönüştürülenler', busy: location.search.includes('mesgul'), done: 1, total: 3, notice: null,
    files: location.search.includes('bos') ? [] : ['Dava dilekçesi.pdf', 'Ek 1 sözleşme.pdf', 'Ek 2 çok uzun isimli bir banka dekontu taraması 14 Ocak 2026 tarihli.pdf'],
    targets: t(['docx', 'Word'], ['udf', 'UDF'], ['txt', 'Metin'], ['jpg', 'JPG'], ['png', 'PNG'], ['merge', 'Tek PDF yap'], ['shrink', 'Küçült']),
    results: [{ id: '1', source: 'Vekaletname.docx', name: 'Vekaletname.udf', note: "Göndermeden önce UYAP Editör'de kontrol et." }, { id: '2', source: 'tarama.pdf', error: 'Bu PDF taranmış görünüyor, içinde seçilebilir yazı yok.' }] });
  receive({ type: 'fps', state: 'on' });
  receive({ type: 'battery', devices: [{ name: 'Galaxy Buds3 Pro', kind: 'headset', percent: 70, charging: false, online: true }, { name: 'DualSense', kind: 'gamepad', percent: 60, charging: true, online: true, approximate: true }, { name: 'Salon hoparlörü', kind: 'speaker', percent: null, charging: false, online: true }, { name: 'Razer DeathAdder V3 Pro', kind: 'mouse', percent: 64, charging: false, online: true }, { name: 'HyperX Cloud III Wireless', kind: 'headset', percent: 18, charging: false, online: true }] });
  receive({ type: 'reports', active: null, items: [
    { game: 'Counter-Strike 2', start: Date.now() - 9e6, seconds: 6480, gpuTemp: { average: 66, max: 74 }, gpuPower: { average: 162, max: 208 }, gpuLoad: { average: 81, max: 99 }, cpuTemp: { average: 68, max: 83 }, cpuLoad: { average: 44, max: 78 }, memUsedGb: { average: 14.2, max: 15.1 }, gpuWh: 291, fps: { average: 231, max: 298 } },
    { game: 'PUBG', start: Date.now() - 9e7, seconds: 2520, gpuTemp: { average: 70, max: 77 }, gpuPower: { average: 188, max: 211 }, gpuLoad: { average: 94, max: 99 }, cpuTemp: null, cpuLoad: { average: 38, max: 66 }, memUsedGb: { average: 17.8, max: 18.9 }, gpuWh: 132 }] });
}
receive({ type: 'update', state: 'available', version: '1.1.0' });
for (let i = 0; i < 120; i++) receive({ type: 'sample', data: fake(i, Date.now() - (120 - i) * 1000) });
let step = 120;
setInterval(() => receive({ type: 'sample', data: fake(step++, Date.now()) }), 1000);
