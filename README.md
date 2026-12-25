# Kanko PC Hardware

Bilgisayarın donanımını, sıcaklıklarını ve anlık performansını gösteren Windows uygulaması.

## Kurulum

[Son sürüm](https://github.com/LibertasPopuli/Kanko-PC-Hardware/releases/latest) sayfasından `KankoPCHardware-win-Setup.exe` dosyasını indirip çalıştır. Yeni sürüm çıkınca uygulama haber verir.

Uygulama imzalı olmadığı için Windows "bilinmeyen yayıncı" uyarısı gösterebilir.

## Neler gösterir

- Ekran kartı: sıcaklık, güç, voltaj, saat hızı, kullanım, fan
- İşlemci: toplam ve iş parçacığı başına kullanım ve saat hızı
- Bellek, disk (doluluk, hız, destekleniyorsa sıcaklık) ve ağ
- ARCTIC 10 kanallı USB fan kontrolcüsü: her fanın devri ve hız ayarı
- Tüm sensörlerin en düşük, en yüksek ve ortalama değerleri
- Takılı donanımın listesi

Uygulama yalnızca okur, donanım ayarı değiştirmez.

İşlemci sıcaklığı, voltajı ve gücü ile anakart sıcaklığı isteğe bağlıdır. Açarsan [PawnIO](https://github.com/namazso/PawnIO.Setup) sürücüsü kurulur ve uygulama her açılışta yönetici izni ister. FACEIT hile koruması bu sürücüyü engelliyor.

## Geliştirme

- Derleme: `dotnet build src` (.NET 10 SDK)
- Arayüzü örnek veriyle denemek: `src/wwwroot` klasörünü yerel bir web sunucusunda aç
- Yeni sürüm: `src/KankoPCHardware.csproj` içindeki `<Version>` değerini artırıp `main` dalına gönder; GitHub Actions gerisini yapar

## Kullanılan açık kaynak projeler

[LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (MPL-2.0), [HidSharp](https://www.zer7.com/software/hidsharp) (Apache-2.0), [Velopack](https://github.com/velopack/velopack) (MIT), Microsoft WebView2
