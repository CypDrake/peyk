<p align="center"><img src="logo/logo-256.png" width="96" alt="Peyk logosu"></p>
<h1 align="center">Peyk</h1>
<p align="center">Aynı ağdaki iki Windows bilgisayar arasında hızlı dosya ve klasör aktarımı.<br>Özellikle binlerce küçük dosyadan oluşan klasörler için yazıldı.</p>

<p align="center"><img src="docs/ekran.png" width="820" alt="Peyk penceresi: solda gönderilecekler ve alıcı seçimi, sağda alıcı kodu, üstte aktarım ağı seçimi"></p>

*English summary: [see below](#english).*

## Ne yapar

- **İnternet, hesap ve kurulum gerektirmez.** İki bilgisayarda da `Peyk.exe` açılır; biri gönderir, diğeri alır. Her pencere aynı anda hem gönderici hem alıcıdır.
- **Çok dosyalı klasörlerde hızlıdır.** Dosya bilgileri 512'lik gruplar halinde tek gidiş dönüşte anlaşılır, içerik 8 bağlantıdan birlikte akar. Dosya başına ayrı istek yapılmaz.
- **Yarıda kalırsa kaldığı yerden sürer.** Aynı gönderim yeniden başlatıldığında alıcıda boyutu ve tarihi aynı olan dosyalar atlanır. Bağlantı koparsa uygulama kendiliğinden iki kez daha dener.
- **Aktarım ağını uygulamadan seçersin.** Bilgisayarın internete bir Wi-Fi ağından bağlıyken dosyaları başka bir ağdan (örneğin internetsiz, hızlı bir modemden) göndermek istersen o ağı listeden seçmen yeterli: Peyk gönderirken Wi-Fi'ı o ağa geçirir, iş bitince önceki ağa döner.
- **Alıcıyı kendisi bulur.** Aynı ağdaki açık Peyk pencereleri listelenir; adres yazmak gerekmez.
- **Hız testi.** Diske yazmadan, iki bilgisayar arasındaki hattın gerçekte ne kadar taşıdığını ölçer.

## Kullanmadan önce bilmen gerekenler

- **Veri şifrelenmez.** Dosyalar ağda açık olarak gider. Alıcının ekranındaki 6 haneli kod yalnızca yanlış bilgisayara göndermeyi ve tanımadığın birinden dosya almayı önler; aynı ağı dinleyen birine karşı koruma değildir. Peyk'i yalnızca güvendiğin ağda (evin, kendi modemin) kullan.
- **Aynı adlı dosyanın üzerine yazılır.** Alıcıda aynı yolda bir dosya varsa ve boyutu ya da tarihi farklıysa gelen dosya onun yerini alır.
- **Yalnızca Windows 10/11 (64 bit).** Arayüz yalnızca Türkçe.
- **Exe imzalı değil.** İlk çalıştırmada Windows SmartScreen "bilinmeyen yayıncı" uyarısı gösterir.
- **Büyük dosyada kopma:** bağlantı koparsa yarım kalan dosya baştan gönderilir; tamamlanan dosyalar yeniden gönderilmez.
- **Alıcı durduramaz.** Süren bir aktarımı yalnızca gönderen taraf durdurabilir.
- **Erken sürüm.** Şimdiye kadar tek bir kurulumda (bir masaüstü, bir dizüstü) denendi.

## İndir ve çalıştır

1. [Sürümler sayfasından](../../releases/latest) zip dosyasını indir ve iki bilgisayarda da bir klasöre aç. `Peyk.exe` ile yanındaki `hizli` klasörü birlikte durmalı.
2. İki bilgisayarda da `Peyk.exe` dosyasını aç. Windows Güvenlik Duvarı ilk açılışta izin sorar; özel ağlar için izin ver. Peyk, TCP ve UDP 47600 numaralı portu kullanır.
3. Gönderen bilgisayarda dosya ve klasörleri pencereye sürükle, **Gönder**'e bas. Alıcı kendiliğinden bulunur.
4. İlk gönderimde Peyk, alıcının penceresinde yazan kodu sorar. Kod bir kez girilir, sonra hatırlanır.

Gelen dosyalar varsayılan olarak `İndirilenler\Peyk` klasörüne yazılır; klasör pencereden değiştirilebilir.

## İki modemli düzen

Peyk'in çıkış noktası şu düzendi: internet veren bir modem ve yalnızca dosya taşımak için kullanılan, internete bağlı olmayan daha hızlı ikinci bir modem.

- Masaüstü ikinci modeme kabloyla, internete Wi-Fi ile bağlı kalır. Aktarım ağı olarak **Kablo** ya da **Otomatik** seçilir.
- Dizüstünde aktarım ağı olarak ikinci modemin Wi-Fi ağı seçilir. Gönder'e basınca Peyk Wi-Fi'ı o ağa geçirir, aktarım bitince internetli ağa döner.

Wi-Fi geçişi için o ağın Windows'ta kayıtlı olması (bir kez elle bağlanılıp şifresinin girilmiş olması) gerekir.

## Hızlı kip

`Peyk.exe`, yanında `hizli` klasörü ve bilgisayarda [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) varsa kendini `dotnet.exe` üzerinden yeniden başlatır; pencerenin günlüğünde "Hızlı kip" yazar.

Nedeni bir ölçüm sonucu: aynı kod, kullanıcı klasörlerine (örneğin İndirilenler) çok sayıda küçük dosya yazarken `dotnet.exe` içinde çalıştığında birkaç kat hızlıydı. Bunun büyük olasılıkla Windows Defender'ın tanımadığı programlara uyguladığı ek denetimden kaynaklandığını düşünüyoruz, ama Defender kapatılarak doğrulanmadı. Hızlı kip yalnızca dosya **alan** tarafı etkiler ve isteğe bağlıdır; .NET kurulu değilse Peyk olduğu gibi çalışır.

## Ölçümler

Aşağıdakiler geliştirme sırasında yapılan tek tek ölçümlerdir; karşılaştırmalı bir başarım testi değildir.

| Durum | Sonuç |
|---|---|
| 13,7 GB'lık tek dosya; Wi-Fi'lı dizüstünden (bağlantı hızı 2402 Mbps) modem üzerinden 1 Gbps kabloyla bağlı masaüstüne | yaklaşık 100 MB/sn (1 Gbps kablonun sınırına yakın) |
| Tek bilgisayarda, binlerce küçük dosya, İndirilenler klasörüne yazarken, hızlı kip açık | saniyede yaklaşık 5.000-7.700 dosya |
| Aynı deneme, hızlı kip kapalı | saniyede yaklaşık 1.700 dosya |

İki bilgisayar arasında çok dosyalı bir klasörle ölçüm henüz yapılmadı.

## Nasıl çalışır

- Alıcı TCP 47600 portunu dinler ve aynı porttaki UDP yayın sorgularına adıyla yanıt verir.
- Gönderen 8 bağlantı açar. Her bağlantı önce koda dayalı bir doğrulamadan geçer (HMAC-SHA256; kodun kendisi ağdan gönderilmez).
- Dosyalar en çok 512 dosyalık ya da 32 MB'lık gruplara bölünür. Gönderen grubun yol, boyut ve tarih bilgilerini yollar; alıcı her dosya için "gönder", "zaten var" ya da "reddedildi" yanıtı verir; ardından istenen dosyaların içeriği art arda akar.
- Alıcı her yolu denetler: kayıt klasörünün dışına çıkan, sürücü harfi ya da ayrılmış aygıt adı içeren yollar reddedilir.
- Dosyanın tarihi en son yazılır. Yarıda kalan dosyanın tarihi tutmadığı için sonraki gönderimde eksik sayılır.

## Kaynaktan derleme

[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) gerekir.

```powershell
dotnet build uygulama\Peyk.csproj -c Release          # pencereli uygulama
dotnet build konsol\peyk-konsol.csproj -c Release     # konsol sürümü
powershell -ExecutionPolicy Bypass -File yayinla.ps1  # dagitim\Peyk klasörünü üretir
```

| Klasör | İçerik |
|---|---|
| `motor/` | Aktarım çekirdeği: protokol, gönderen, alıcı, alıcı bulma, Wi-Fi geçişi. İki proje de bu kaynağı derler. |
| `uygulama/` | Pencereli uygulama (Windows Forms). |
| `konsol/` | Konsol sürümü ve iç sınamalar. |
| `sinama/` | Pencereden pencereye otomatik sınama betiği. |
| `logo/` | Logo dosyaları ve onları tek tanımdan üreten betik. |

Sınamalar:

```powershell
peyk-konsol oztest                                                                 # çekirdeğin iç sınamaları
powershell -ExecutionPolicy Bypass -File sinama\pencere-sina.ps1 -Exe <Peyk.exe>   # iki pencere arasında aktarım
```

`Peyk.exe`'nin `--oto-` ile başlayan seçenekleri ve `--goruntu` yalnızca bu sınamalar içindir.

## Lisans

[MIT](LICENSE).

## English

Peyk is a small Windows app for sending files and folders between two computers on the same local network. It was written for folders with thousands of small files: file metadata is negotiated in batches of 512 instead of one request per file, and data flows over 8 connections at once. Interrupted transfers resume by skipping files the receiver already has. You can pick which network to send over, and Peyk will switch Wi-Fi to that network for the transfer and switch back afterwards.

Before you use it:

- **Data is not encrypted.** The 6-digit code only prevents sending to the wrong computer or receiving from a stranger. Use it only on a network you trust.
- Windows 10/11 (64-bit) only, and the interface is Turkish only.
- The executable is not code-signed, so Windows SmartScreen warns on first run.
- An existing file with the same name is overwritten if its size or date differs.
- Early release, tried on a single two-computer setup so far.

Download the zip from the [releases page](../../releases/latest), unpack it on both computers and run `Peyk.exe`. To build from source you need the .NET 10 SDK; see the commands above. Licensed under [MIT](LICENSE).
