'use strict';
// "Nasıl kullanılır" ve "Bu sürümde yeni" içerikleri.
// Yeni sürümde: kayda değer yenilik varsa news'in başına ekle, ilgili bölümü de guide'da güncelle. Yalnızca hata düzelten sürüm buraya yazılmaz, ekran da çıkmaz.
const news = [
  { version: '1.7.0', items: [['Sade görünüm', 'Menü kısaldı, sıcaklık ve kullanım değerleri Donanım başlığında toplandı.'], ['Nasıl kullanılır', 'Her özelliğin adım adım anlatımı artık menüde.'], ['Düzenli ayarlar', 'Tek uzun sayfa yerine dört bölüm. Adaya ya da mini pencereye değer eklemek de kolaylaştı.']] },
  { version: '1.6.0', items: [['Dosya dönüştürme', 'PDF, Word, UDF, metin ve resimleri birbirine çevirir, PDF birleştirir ve küçültür.']] },
  { version: '1.5.0', items: [['Kanko Pano', 'Kopyaladıklarını saklar, arar ve sabitler.'], ['Sayfalı ada', 'Adaya kendi sayfalarını ekleyebilirsin.']] },
];

const sceneIsland = (at, body) => h('div', { class: 'isl' }, h('div', { class: 'isl-tabs' }, ['Genel', 'Pano', 'Dönüştür'].map((n, i) => h('span', { class: i === at ? 'on' : null }, n))), body);
const sceneValues = list => h('div', { class: 'isl-values' }, list.map(([k, v]) => h('div', {}, h('small', {}, k), h('b', {}, v))));
const guide = {
  home: { name: 'Genel bakış', lead: 'Uygulamayı açınca gördüğün ekran. Tek cümleyle bilgisayarın durumunu söyler.',
    scene: () => h('div', { class: 'sc-home' }, h('strong', {}, 'Her şey yolunda.'), h('span', {}, 'Sıcaklıklar normal, disklerde yeterince yer var.')),
    steps: ['Bir parça çok ısınırsa, disk dolmak üzereyse ya da kablosuz bir cihazın pili azalırsa cümle değişir.', 'Altındaki düğmeye basınca ilgili ayrıntı açılır.', 'Donanım, Dönüştür ve Pano’ya buradan ya da soldaki menüden geçersin.'],
    go: () => ['Genel bakışı aç', () => open('home')] },
  hw: { name: 'Donanım', lead: 'Bilgisayarındaki parçaların sıcaklığı, kullanımı ve hızı.',
    scene: () => h('div', { class: 'sc-rows' }, [['İşlemci', '54°', 24], ['Ekran kartı', '47°', 12], ['Bellek', '', 48]].map(([n, t, p]) => { const i = h('i'); i.style.width = p + '%'; return h('div', {}, h('b', {}, n), h('span', {}, t), h('span', { class: 'bar' }, i)); })),
    steps: ['Özet sekmesinde bütün parçalar alt alta durur. Bir satıra tıklayınca o parçanın grafikleri açılır.', 'Tümü sekmesi bütün sensörlerin en düşük, en yüksek ve ortalama değerini gösterir.', 'Parçalar sekmesinde bilgisayarına takılı parçaların listesi var.', 'Fanlar sekmesinde fan adına tıklayıp “Alt sol” gibi bir ad verebilirsin.'],
    notes: ['İşlemci ve anakart sıcaklığı ayrıca açılır: Ayarlar, Donanım bölümü. Bunun için küçük bir sürücü kurulur ve uygulama her açılışta yönetici izni ister.', 'FACEIT hile koruması bu sürücüyü engelliyor. FACEIT oynuyorsan açma.'],
    go: () => ['Donanımı aç', () => open('hw')] },
  island: { name: 'Ada', lead: 'Ekranın üst ortasında duran küçük gösterge. Fareyi götürünce büyür.',
    scene: () => sceneIsland(0, sceneValues([['İşlemci', '54°'], ['Ekran kartı', '47°'], ['Bellek', '%48']])),
    steps: ['Fareyi ekranın üst ortasına götür, ada açılır.', 'Sayfa değiştirmek için fare tekerleğini çevir ya da sayfanın adına tıkla. En son baktığın sayfa hatırlanır.', 'Pano sayfasında bir satıra tıklayınca kopyalanır.', 'Dönüştür sayfasına dosya sürükleyip bırakabilirsin.', 'Neyin görüneceğini ve sayfaları Ayarlar, Ada ve mini pencere bölümünden seçersin.'],
    notes: ['Küçükken altındaki pencereye tıklamanı engellemez.', 'Tam ekran oyun ve videoda gizlenir. Oyunda FPS görmek istersen “Tam ekranda gizle” seçeneğini kapat.', 'Dosya sürüklerken Windows 11’in kendi paylaşım çubuğu adanın üstüne gelebilir. Windows ayarlarından kapatabilirsin.'],
    go: () => app.settings.island ? ['Ada ayarlarını aç', () => goSettings('windows')] : ['Adayı aç ve dene', () => send('set:island:1')], done: () => app.settings.island && 'Ada açık. Fareyi ekranın üst ortasına götür.' },
  mini: { name: 'Mini pencere', lead: 'Seçtiğin değerleri hep üstte gösteren küçük pencere.',
    scene: () => h('div', { class: 'sc-mini' }, [['İşlemci', '54°  %24'], ['Ekran kartı', '47°  %12'], ['Bellek', '%48']].map(([k, v]) => h('div', {}, h('span', {}, k), h('b', {}, v)))),
    steps: ['Fareyle sürükleyip istediğin yere, istersen ikinci monitöre koy. Yeri hatırlanır.', 'Çift tıklayınca bu pencere açılır.', 'Sağ tıklayıp kapatabilirsin.', 'Hangi değerlerin görüneceğini Ayarlar, Ada ve mini pencere bölümünden seçersin. Pano ve Dönüştür de eklenebilir.'],
    go: () => app.settings.mini ? ['Mini pencere ayarlarını aç', () => goSettings('windows')] : ['Mini pencereyi aç ve dene', () => send('set:mini:1')], done: () => app.settings.mini && 'Mini pencere açık. Sürükleyip istediğin yere koy.' },
  convert: { name: 'Dönüştür', lead: 'PDF, Word, UDF, metin ve resim dosyalarını birbirine çevirir.',
    scene: () => h('div', { class: 'sc-conv' }, h('b', {}, 'Dava dilekçesi.docx'), h('div', {}, ['PDF', 'UDF', 'Metin'].map(n => h('span', {}, n)))),
    steps: ['Dosyayı pencereye, adaya ya da mini pencereye sürükleyip bırak. İstersen tıklayıp seç.', 'Hangi türe çevirmek istediğine bas.', 'Sonucu “Aç” ya da “Klasörde göster” ile bul. Dosyalar Belgeler içindeki “Kanko Dönüştürülenler” klasörüne kaydedilir.', 'Birden fazla dosya ekleyip “Tek PDF yap” ile sırayla birleştirebilirsin.', 'PDF ya da resmi küçültmek için en fazla kaç MB olacağını yazıp “Küçült”e bas.'],
    notes: ['Asıl dosyan değişmez, hiçbir şey internete gönderilmez.', 'E-imza dönüştürülen kopyaya geçmez. İmzalı asıl dosyayı sakla.', 'Oluşan UDF dosyasını göndermeden önce UYAP Editör’de aç ve kontrol et.', 'PDF’ten Word ya da UDF’ye çevirince yazılar gelir ama düzen kayabilir. Taranmış belgelerin yazısı alınamaz.', 'Eski Word (.doc), .rtf ve .odt dosyaları için bilgisayarda Microsoft Word kurulu olmalı.'],
    go: () => ['Dönüştürmeyi dene', () => open('convert')] },
  clip: { name: 'Pano', lead: 'Kopyaladığın yazı, link ve resimleri saklar. Eskisini bulup yeniden kullanırsın.',
    scene: () => h('div', { class: 'sc-clip' }, [['Sayın müvekkil, duruşma günü 14 Ocak', '2 dk'], ['uyap.gov.tr', '9 dk'], ['Saygılarımla, Av. Örnek Örnekoğlu', 'Sabit']].map(([t, w]) => h('div', {}, h('span', {}, t), h('small', {}, w)))),
    steps: ['Önce Pano’yu aç. Sonra her zamanki gibi kopyala, kayıtlar kendiliğinden oluşur.', 'Bir kayda tıkla, sonra istediğin yere Ctrl+V ile yapıştır.', 'Sık kullandığın metinleri “Sabitle”. Sabitlenenler süresi dolunca silinmez.', 'Arama kutusuna birkaç harf yazarak eski bir kaydı bul.'],
    notes: ['Kayıtlar şifrelenir ve yalnızca bu bilgisayarda durur.', 'Parola yöneticilerinin gizli işaretlediği kopyalar kaydedilmez, ama elle kopyaladığın bir parola kaydedilir. Onu “Sil” ile kaldırabilirsin.', 'Hassas bir iş yaparken “Duraklat” düğmesini kullan.', 'Yazılar biçimsiz saklanır: kalın yazı ve renk geri gelmez.'],
    go: () => app.settings.clip ? ['Pano’yu göster', () => open('clip')] : ['Pano’yu aç ve dene', () => { send('set:clip:1'); open('clip'); }] },
  games: { name: 'Oyunlar', lead: 'Oyundan sonra süre, sıcaklık, güç ve FPS özeti çıkarır.',
    scene: () => sceneValues([['Süre', '1 sa 48 dk'], ['FPS', '231'], ['Ekran kartı', '66°']]),
    steps: ['Oyun raporunu aç. CS2, LoL, World of Tanks, PUBG gibi yaygın oyunlar kendiliğinden tanınır.', 'En az 2 dakika oyna. Oyunu kapatınca rapor Donanım başlığındaki Oyunlar sekmesine gelir.', 'Listede olmayan bir oyunu Ayarlar, Donanım bölümünden ekleyebilirsin.', 'FPS görmek için adaya ya da mini pencereye FPS değerini ekle.'],
    notes: ['Oyunlar yalnızca çalışan programların adından tanınır, oyuna dokunulmaz.', 'FPS ölçümü yönetici izni ister.'],
    go: () => app.settings.report ? ['Raporları göster', () => open('reports')] : ['Oyun raporunu aç', () => send('set:report:1')], done: () => app.settings.report && 'Oyun raporu açık.' },
  settings: { name: 'Ayarlar ve güncelleme', lead: 'Uygulamanın nasıl çalışacağını buradan seçersin.',
    scene: () => h('div', { class: 'sc-set' }, [['Tepside çalış', true], ['Windows ile birlikte aç', false]].map(([n, on]) => h('div', {}, h('span', {}, n), h('i', { class: on ? 'on' : null })))),
    steps: ['“Tepside çalış” açıkken pencereyi kapatsan da uygulama saatin yanındaki simgede sürer. Ada, mini pencere ve Pano için bunu açman iyi olur.', 'Tamamen kapatmak için simgeye sağ tıklayıp “Çıkış”ı seç.', 'Yeni sürüm çıkınca üstte bir şerit görünür. “İndir ve yeniden başlat”a basman yeterli, ayarların ve kayıtların korunur.', 'Bir seçeneğin yanındaki “?” işareti daha uzun açıklamasını gösterir.'],
    go: () => ['Ayarları aç', () => goSettings('general')] },
};

function guidePage() {
  const keys = Object.keys(guide), at = keys.indexOf(app.guide), g = guide[app.guide], next = keys[at + 1], [label, act] = g.go(), done = g.done?.();
  const go = k => { app.guide = k; open('guide'); };
  return [h('div', { class: 'guide' },
    h('div', { class: 'toc' }, h('p', {}, 'Nasıl kullanılır'), keys.map(k => h('button', { id: 'g-' + k, 'aria-current': k === app.guide && 'true', onclick: () => go(k) }, guide[k].name))),
    h('article', {}, h('h1', {}, g.name), h('p', { class: 'lead' }, g.lead), h('div', { class: 'scene', 'aria-hidden': 'true' }, g.scene()),
      h('ol', {}, g.steps.map(t => h('li', {}, t))),
      g.notes ? [h('h3', {}, 'Bilmen iyi olur'), h('ul', {}, g.notes.map(t => h('li', {}, t)))] : null,
      done ? h('p', { class: 'done', role: 'status' }, done) : null,
      h('div', { class: 'actions' }, h('button', { class: 'btn main', id: 'g-try', onclick: act }, label), next ? h('button', { class: 'btn', id: 'g-next', onclick: () => go(next) }, `Sonraki: ${guide[next].name}`) : null)))];
}

const newer = (a, b) => { const x = a.split('.').map(Number), y = b.split('.').map(Number); for (let i = 0; i < 3; i++) if ((x[i] || 0) !== (y[i] || 0)) return (x[i] || 0) > (y[i] || 0); return false; };
/** İlk kurulumda karşılama, güncellemeden sonra yenilikler. again: Ayarlar'dan yeniden açıldı. */
function welcome(again) {
  const el = document.getElementById('welcome'), missed = again ? news.slice(0, 1) : app.first ? [] : news.filter(n => newer(n.version, app.seen));
  if (!app.first && !missed.length) { if (app.seen !== app.version) send('seen'); return; }
  const rest = [document.querySelector('nav'), document.querySelector('main')];
  const close = page => { send('seen'); app.first = false; app.seen = app.version; el.hidden = true; rest.forEach(x => { x.inert = false; }); if (page) { app.guide = 'home'; open(page); } };
  const buttons = (first, second) => h('div', { class: 'actions' }, h('button', { class: 'btn main big', id: 'w-first', onclick: first[1] }, first[0]), h('button', { class: 'btn big', id: 'w-second', onclick: second[1] }, second[0]));
  if (app.first && !again) el.replaceChildren(h('div', {}, h('div', { class: 'brand' }, 'Kanko'), h('h1', { id: 'welcome-title' }, 'Bilgisayarın ve dosyaların tek yerde.'), h('p', { class: 'lead' }, 'Neyin nerede olduğunu kısaca göstereyim. Geçersen sonra menüden de bakabilirsin.'),
    buttons(['Nasıl kullanılır?', () => close('guide')], ['Geç', () => close()])));
  else el.replaceChildren(h('div', { class: 'wide' }, h('div', { class: 'brand' }, `Sürüm ${app.version.split('.').slice(0, 2).join('.')}`), h('h1', { id: 'welcome-title' }, 'Bu sürümde yeni'),
    h('dl', { class: 'news' }, missed.flatMap(n => n.items).map(([k, t]) => [h('dt', {}, k), h('dd', {}, t)]).flat()),
    buttons(['Devam et', () => close()], ['Nasıl kullanılır?', () => close('guide')])));
  el.hidden = false; rest.forEach(x => { x.inert = true; });
  el.focus();
}
