# M9 proje sahibi doğrulama listesi

Bu liste, LedgerLens'in olağan uygulama işlemlerini sentetik verilerle doğrulamak içindir. Durumu başlangıçta **bekliyor** olarak kaydedin. Sonucu gözlemlemeden hiçbir maddeyi geçti olarak işaretlemeyin. [Güvenlik değerlendirmesi](SECURITY_ASSESSMENT.md)

## Yerel kurulum

Docker Compose, OpenSSL ve Python 3 ile, depo kökünden yalnızca bu çalışma için yeni bir proje başlatın. Çalışan başka bir LedgerLens projesi varsa 18080 ve 15433 yerine boş yerel portlar seçin. Bu Compose profili yerel HTTP'yi loopback ile sınırlar. HTTPS ve dağıtım başlıkları ayrı Kestrel profiliyle doğrulanır. [Dağıtım profili](../SECURITY.md#deployment-settings)

```sh
umask 077
export COMPOSE_PROJECT_NAME="ledgerlens-m9-owner-$(openssl rand -hex 5)"
export COMPOSE_DISABLE_ENV_FILE=1
export LEDGERLENS_HTTP_PORT=18080 LEDGERLENS_DB_PORT=15433
export POSTGRES_PASSWORD="$(openssl rand -hex 24)"
export LEDGERLENS_MIGRATOR_PASSWORD="$(openssl rand -hex 24)"
export LEDGERLENS_RUNTIME_PASSWORD="$(openssl rand -hex 24)"
docker compose up --build --wait
fixture_dir=$(mktemp -d)
python3 tools/generate_import_fixtures.py --suite investigation --seed 42 --output "$fixture_dir"
```

1. Tarayıcıda `http://127.0.0.1:18080` adresini açın. A ve B için ayrı sentetik yönetici, A için Finance Analyst, Reviewer ve Auditor oluşturun. Her komut özel bir parola ister. [İlk kurulum](DEVELOPMENT.md#bootstrap-and-sign-in)

   ```sh
   docker compose exec app dotnet LedgerLens.Api.dll bootstrap-admin m9-owner-a "Synthetic A" admin-a@example.test
   docker compose exec app dotnet LedgerLens.Api.dll bootstrap-admin m9-owner-b "Synthetic B" admin-b@example.test
   docker compose exec app dotnet LedgerLens.Api.dll create-user analyst-a@example.test
   docker compose exec app dotnet LedgerLens.Api.dll create-user reviewer-a@example.test
   docker compose exec app dotnet LedgerLens.Api.dll create-user auditor-a@example.test
   ```

2. A yöneticisiyle oturum açın ve MFA kurulumunu tamamlayın. Üç kullanıcının rolünü [README'deki üyelik işlemini](DEVELOPMENT.md#bootstrap-and-sign-in) kullanarak yalnızca A'ya atayın. Her hesap için ayrı tarayıcı profili kullanın. B'ye A'nın işletim rollerini atamayın.
3. Finansal kontroller için A yöneticisiyle `demo-bank` kaynağını ve `synthetic-try` hesap anahtarını kaydedin. Finance Analyst olarak **Data imports** üzerinden fixture dizinindeki XML dosyalarını ve ardından **Bank CSV** olarak `investigation-bank.csv` dosyasını onaylayın. **Reconciliation** bölümünde hesabı ve `2026-11-30` iş kesim tarihini kullanarak **Start run** düğmesine basın. [Hesap kaydı](DEVELOPMENT.md#try-financial-ingestion) · [İnceleme senaryosu](DEVELOPMENT.md#run-the-investigation-mvp) · [Beklenen fixture değerleri](../tests/fixtures/investigation/expected.json)

## Kontroller ve kabul ölçütleri

| Kontrol | Uygulanacak adımlar | Geçme koşulu | Kaydedilecek kanıt |
|---|---|---|---|
| MFA kaydı ve giriş | Auditor ile ilk girişte parolayı gönderin. **Set up your authenticator** ekranındaki QR'ı kendi sentetik hesabınızla kaydedin. Kodu girmeden kapsamın açılmadığını gözlemleyin. Güncel kodu girip **Verify code** düğmesine basın. Oturumu kapatın ve bir sonraki güncel kodla tekrar giriş yapın. | Parola aşaması finansal çalışma alanını açmaz. Geçerli kod doğru rolün ekranını açar. Sonraki girişte **Verify your sign-in** görünür. | Kurulum ve ikinci giriş ekranlarının adları, gözlenen izinli ve reddedilen aşamalar. |
| Kurtarma kodları | Auditor ile oturumu kapatın. Parola sonrası **Use a recovery code** ile bir kod kullanın. Tekrar oturumu kapatın ve aynı kodu girin. Ardından kullanılmamış bir kodla giriş yapın. **Account security** bölümünde parola ve güncel kodu girip **Regenerate recovery codes** seçin. Yeni oturumda önceki takımın bir kullanılmamış kodunu deneyin, ardından yeni takımdan bir kodla giriş yapın. | Her kullanılmamış kod bir kez geçer. Kullanılmış kod yeniden oturum açmaz. Yenileme sonrasında önceki takımın kullanılmamış kodu da reddedilir. | İlk kullanım, tekrar ve yenileme durumları. Kod değerlerini yazmayın. |
| Oturum iptali | Aynı sentetik hesapla iki ayrı tarayıcı profilinde MFA’yı tamamlayın. İkinci profil için doğrulayıcının bir sonraki kodunu bekleyin. İlk profilde **Sign out** seçin. İkinci profilde finansal sayfayı yenileyin. | İkinci profil korunan veriyi yükleyemez ve oturum açmaya döner. | İki işlemin sırası ve gözlenen ekran ya da HTTP durumları. |
| Rol ve kuruluş sınırı | A yöneticisinde **Members**, Analyst ve Reviewer'da **Dashboard**, Auditor'da **Audit activity** açın. A'nın Auditor hesabında **Organization** seçicisini inceleyin. Ardından aynı profilde B'nin sentetik audit adresini, `/api/v1/organizations/{B kimliği}/audit`, açın. | İzinli ekranlar yüklenir. Auditor’ın listesinde B görünmez ve B için sonuç 404'tür. Analyst üye yönetimi, Reviewer ise audit verisi göremez. | Hangi rolün hangi ekranı açtığı ve B isteğinin durum kodu. |
| Canlı üyelik değişikliği | Auditor'ın **Audit activity** ekranı açıkken A yöneticisiyle README'deki üyelik işlemini `Reviewer` rolüyle uygulayın. Auditor profilindeki audit isteğini yenileyin. Aynı onaylı üyelik işlemiyle rolü tekrar `Auditor` yapın ve yeniden yenileyin. | Aynı oturum Reviewer rolündeyken audit için 403, Auditor rolü geri verildiğinde 200 alır. | Rol değişikliğinin sırası, iki HTTP durumu ve varsa `membership.assigned` olayları. |
| Görev ayrımı ve kapasite | Analyst ile **Matching review** altında **Classification → Ambiguous Match** seçin ve vakayı açın. Reviewer ile aynı vakayı açın ve **Add allocation row** ile iki satır ekleyin. Önce toplamı 100,00 TRY'nin üzerine çıkarın. Ardından fixture'daki iki fatura için 60,00 ve 40,00 TRY girin. **Review allocation** ve **Record decision** ile bağımsız sentetik gerekçeyi kaydedin. | Analyst karar kaydedemez. Sınırı aşan değer kaydedilmez ve bakiye değişmez. 60,00 ve 40,00 TRY kararları bir kez kaydedilir ve ödeme kalan bakiyesi sıfırlanır. | Karardan önce ve sonra ödeme ve fatura bakiyeleri, iki tutar, gerekçe ve işlem sonucu. |
| Ters kayıt, audit ve replay | Analyst ile **Reconciliation → Inspect run → Request review of an automatic allocation** yolundan `automatic` ödemesini seçip gerekçe yazın ve **Open allocation review** seçin. Reviewer ile **Discrepancies → Allocation Review** seçin. **Reversal amount (kuruş)** alanına `2000` girip **Review reversal** ve **Record decision** ile gerekçe kaydedin. Auditor ile **Audit activity** ve karar geçmişini açın. Kaydedilmiş mutabakatı **Verify saved result** ile doğrulayın. | Orijinal kayıt görünür kalır. 20,00 TRY telafi kaydı eklenir ve uygun bakiyeler 20,00 TRY artar. Önceki karar ile ters kayıt geçmişte yer alır ve kaydedilen sonuç yeniden üretilir. | Önce ve sonra bakiyeler, iki audit olayının adları, maskelenmiş karar kimliği ve replay sonucu. |

Bir adımın geçme koşullarının tamamı karşılanıyorsa **Geçti**, beklenen davranıştan sapma varsa **Kaldı** yazın. Kurulum veya kanıt eksikse **Değerlendirilemedi** yazın ve nedeni ekleyin.

## Kanıtı kaydedin

Her satırda tarih ve saat dilimi, değerlendiren kişi, sürüm veya commit, çalışma ağacı değişiklik durumu, yerel profil, vaka, rol, beklenen sonuç, gözlenen sonuç ve karar bulunsun. Kayıtlı sonuç veya denetim olayı varsa maskelenmiş referansı ekleyin. Ağ araçlarında yalnızca durum kodlarını ve gerekli başlık özelliklerini kaydedin. Parola, QR, kurulum anahtarı, kurtarma kodu, token, çerez değeri, tam HTTP kaydı ve orijinal belgeyi rapora koymayın. Test verisi ve geçici kanıtlar yalnızca özel yerelde kalsın.

Bu listenin sonuçları proje sahibinin manuel kanıtıdır. M9'un kontrollü aktif DAST ve kontrollü manuel güvenlik değerlendirmesi için ayrı sonuç kaydı tutulur. Bağımsız üçüncü taraf güvencesi ve üretim ortamı doğrulaması ayrıca belirtilir. [M9 kabul planı](PLAN.md) · [OWASP WSTG 4.2](https://wstg.owasp.org/v4.2/4-Web_Application_Security_Testing/)
