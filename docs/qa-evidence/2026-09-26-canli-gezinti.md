# Canlı QA gəzintisi — 2026-09-26 (real tenant, CEO m.dev)

## Test hesabları (parol hamısında QaTest2026!, filial Enza)
- qa.satici  — Satıcı            — PIN 4826
- qa.menecer — Mağaza Meneceri   — PIN 5937
- qa.kamera  — Kamera Nəzarətçisi — PIN 6048
- qa.hr      — HR Admini         — PIN 7159

## Tapıntılar
F1. İstifadəçi İdarəetməsi → «Yeni işçi» (NewEmployeeWindow): filial siyahısı AD yox,
    GUID parçası göstərir və yalnız artıq işçisi olan filialları təklif edir
    (NewEmployeeWindow.PromptAsync → StoreChoice($"{id:N}"[..8])).
F2. İşçilər → «Yeni işçi» (EmployeeEditWindow): vəzifə siyahısı xam «HR_Admin» (DB name_az).
F3. EmployeeEditWindow: PIN etiketi sabit «4–8 rəqəm», Root siyasəti isə 4–4
    (xəta mətni düzgün «4–4» deyir) — etiket siyasətdən oxunmalıdır.

## Yoxlanıldı — işləyir
- Login (CEO), Şəxsi kabinet (xal kartı CEO-da yoxdur), İşçi paneli login adı,
  vəzifə dəyişikliyi (FK yoxdur), Açıq sessiyalar (başqasını/özünü dayandırmaq),
  pəncərə bağlananda sessiya bitir, 4 test hesabı yaradıldı.
F4. İstisna Qutusu boş halda: «Açıq istisna yoxdur (və ya `can_view_exceptions` icazəniz yoxdur)»
    — boş siyahı ilə icazəsizlik qarışdırılır, istifadəçiyə texniki bayraq adı göstərilir.
F5. Tapşırıq Təsdiqi / Cərimə İcmalı / Tapşırıqlar: eyni boş-hal mətni 2-4 dəfə təkrarlanır.

## Tur (CEO): 52 bölmənin hamısı açıldı, jurnalda WRN/ERR yoxdur.
F6. [KONFİQURASİYA, kod deyil] Kamera nəzarətçisi Əziz Ramazanlı heç bir filiala təyin
    olunmayıb → heç bir işçinin qayıdışını görmür/təsdiqləyə bilmir. «Kamera Nəzarəti —
    Filiallar»dan Enza təyin edilməlidir. (QA Kamera-ya Enza təyin edildi — işləyir.)
F7. Filiallar → Yeni filial: «Saat qurşağı» boş gəlir (defolt yoxdur; mövcud filial Asia/Baku)
    və xəta .NET mətni ilə çıxır: «Saat qurşağı boş ola bilməz. (Parameter 'timezone')».
    Saxladıqdan sonra cədvəl dərhal yenilənmir, forma açıq qalır.

## Ssenari irəliləyişi
- [x] QA Kamera → Enza filialı təyin edildi («1 filiala baxır»)
- [x] Yeni filial: 0112 · QA Gənclik · Asia/Baku yaradıldı
- [ ] CEO: elan yayımla → satıcı kabinetdə görsün
- [ ] Menecer: satıcıya tapşırıq → satıcı sübut göndərsin → menecer təsdiqləsin
- [ ] Satıcı (qa.satici): ilk giriş (müvəqqəti parol dəyişmə), xal kartı, Fasiləyə çıx
      (PIN 4826 → üz → növ → kilid + geri sayım → qayıdış PIN), köçürmə (QA Gənclik), məzuniyyət
- [ ] Kamera (qa.kamera): satıcının qayıdışını təsdiqlə / gecikmə → cərimə
- [ ] Satıcı: cəriməyə etiraz → HR/CEO qərarı
- [ ] HR (qa.hr): köçürmə və məzuniyyət təsdiqi → satıcının filialı dəyişsin
- [ ] Kiosk: CEO paneldən «Kiosk-ı başlat» → satıcı PIN → fasilə → geri sayım
- [ ] Menecer rolu ilə bölmə turu; satıcı rolu ilə bölmə turu
F8. [VACİB] Domen hadisələrinin heç birinin emalçısı yoxdur → «Bildirişlər»ə heç nə düşmür.
    Jurnal: DOMAIN_EVENT_NO_HANDLER — AnnouncementBroadcastEvent, LeaveRequestedEvent,
    LeaveReturnClaimedEvent, LeaveVerifiedEvent (2 dəfə!), TransferRequestedEvent,
    AnnualLeaveRequestedEvent, FineIssuedEvent. Sahib təsdiqlədi: elan bildirişlərə düşmədi.
F9. [VACİB] Şəxsi kabinet «Fasiləyə çıx» PIN pəncərəsi «Yeni PIN» + «Təkrar daxil edin»
    soruşur (SecretInputWindow PIN-təyin rejimi) — yoxlama üçün tək sahə olmalıdır.
F10. İstifadəçi İdarəetməsi: hər sətirdə həm «Bərpa», həm «Deaktiv»; CEO-nun öz sətrində də
    «Deaktiv/Şifrə/Rol» — görmək=səlahiyyət qaydasına zidd.
F11. [CİDDİ] Manual cərimə: kamera nəzarətçisi ÖZÜNƏ cərimə yaza bildi (№ c13652b6…);
    siyahıda HR adminləri və digər kamera nəzarətçiləri də var (Strict Hierarchy + Self guard yoxdur).
F12. Manual cərimə: bir cərimədən sonra forma məbləği boşaldır, növ seçili qalır → düymə
    səbəbsiz deaktiv; ekrandan çıxıb qayıtmaq lazım. Nəticə mətni xam GUID göstərir.

## Ssenari (davam)
- [x] CEO elan yayımladı → satıcı kabinetdə gördü (bildiriş YOX — F8)
- [x] Satıcı: ilk giriş + parol dəyişmə; xal kartı; fasilə (PIN→üz→növ→kilid 09:21 geri sayım→qayıdış PIN);
      başqasının (HR) PIN-i rədd olundu; köçürmə (QA Gənclik); məzuniyyət 5-7 okt (3 gün); təhvil qeydi; öz login
- [x] Kamera: qayıdışı təsdiqlədi — «vaxtında, cərimə yoxdur»; CEO cərimə növü əlavə etdi; manual cərimə yazıldı
- [x] CEO: QA Menecer şifrəsini sıfırladı (işləyir)
F13. [KRİTİK] Aylıq İcmal (FineManagementViewModel.cs:72) `ScopeStoreId = Guid.Empty` sabit —
     ListPendingReviewAsync(scope, Guid.Empty) həmişə boş → cərimələr NƏŞR OLUNA BİLMİR →
     satıcı cəriməni görmür, etiraz edə bilmir. Canlı: kamera 2 cərimə yazdı (QA Satıcı №dcf0211b,
     QA Kamera özünə №c13652b6), CEO-da «Cərimə İcmalı» və «Aylıq İcmal» ikisi də boş.
     «Cərimə İcmalı» (FinesReview) da yoxlanmalıdır — eyni mətn «mağaza siyahısı qurulmayıbsa».

## Növbəti addımlar (qalan)
- F13 səbəbini FinesReviewViewModel-də də yoxla; cərimə zəncirini (nəşr → satıcı görür →
  etiraz → HR/CEO qərarı) düzəlişdən sonra canlı təkrarla
- HR (qa.hr, parol QaTest2026! → ilk girişdə QaYeni2026!): köçürmə + məzuniyyət təsdiqi
- Menecer (qa.menecer, parol sıfırlandı QaTest2026!): tapşırıq ver, təhvil qeydini gör, bölmə turu
- Kiosk: CEO paneldən «Kiosk-ı başlat» → satıcı PIN 4826 → fasilə geri sayımı
- Sonda F1–F13 düzəlişləri + testlər
- Qeyd: Əziz Ramazanlının 15:42 fasiləsi «Vaxt aşımı — eskalasiya» növbədədir (sahibin sınağı)
- [x] F13 «Cərimə İcmalı»da da təsdiqləndi: FinesReviewViewModel.cs:99 ScopeStoreId = Guid.Empty.
- [x] HR (qa.hr) ilk giriş + parol dəyişmə OK (yeni parol QaYeni2026!); köçürmə sorğusunu gördü
      (QA Satıcı Enza → QA Gənclik) və «Təsdiqlə» basdı → TransferDecidedEvent (16:08:09).
      TƏSDİQLƏNDİ: «QA Satıcı: Enza → QA Gənclik təsdiqləndi», İşçilər siyahısında filial = QA Gənclik.
- [x] HR: İllik Məzuniyyət (QA Satıcı 5-7 okt) təsdiqləndi → «Təsdiqləndi.» (AnnualLeaveDecidedEvent)
      Növbədə keçmiş tarixli 2 köhnə sorğu qalıb (Rizvan 21.09, Əziz 22-23.09).

## Menecer (qa.menecer) — 16:05–16:16
- [x] Sıfırlanmış parolla giriş + məcburi dəyişmə OK; xal kartı görünür; satıcının təhvil qeydini gördü,
      qəbul etdi, yeniləmədən sonra siyahıdan düşdü (düzgün).
- [x] «Filialın meneceri (avtomatik)» → Enza → tapşırıq QA Menecer-in ÖZÜNƏ yazıldı; kabinetdə «Sübut göndər» işləyir.
- [x] Öz sübutunu təsdiqləmə domendə BLOKLANIR («icraçı öz sübutunu özü təsdiqləyə bilməz») — düzgün.
F14. Yeni tapşırıq: menecerin filial siyahısında BAŞQA filial (QA Gənclik) və onun işçiləri (QA Satıcı)
     görünür; saxlayanda «Bu filiala tapşırıq yazmaq səlahiyyətiniz yoxdur (task.assign)» — texniki kod
     sızır. Siyahı `_stores.ListAsync(tenant)` ilə qurulur, aktorun StoreScope-u ilə deyil. Kimə siyahısında
     eyni pillədən HR və Kamera nəzarətçisi də var.
F15. Tapşırıq Təsdiqi: menecerin ÖZ tapşırığında «Təsdiqlə» düyməsi görünür (domen rədd edir) —
     görmək=səlahiyyət. Sübut göndərəndən sonra mesaj «menecerin təsdiqini gözləyir» deyir, göndərən
     menecerin özüdür. Menecer «avtomatik» seçəndə tapşırıq özünə düşür və filialda onu təsdiqləyə
     biləcək adam qalmır.
F16. [VACİB] Tapşırıq sübutu HEÇ YERƏ YAZILMIR: SupabaseTaskRepository `task_evidence`-ə INSERT etmir
     (şərhdə «köçürüləndə öz portunu alacaq»). Nəticə: status «Təsdiq gözləyir»ə keçir, amma yoxlayan
     «Sübut əlavə edilməyib» görür — kor-koranə təsdiq. Sübut dialoqu isə «Səbəb» etiketi ilə mətn istəyir,
     fayl seçimi yoxdur.
F17. İşçilər (Mağaza Meneceri): siyahı bütün şirkəti göstərir — başqa filialın işçisi (QA Satıcı / QA Gənclik)
     və «Bütün mağazalar» süzgəci; EmployeesListViewModel `_actor.CurrentScope` (tenant) ilə oxuyur, StoreScope ilə yox.
UI-1 [DÜZƏLDİLDİ, commit gözləyir] Dialoqların ətrafında qara çərçivə / küncdə kvadrat: 18 pəncərə
     RoundedDialogWindow (DWM 8px künc) + kart pəncərəni tam doldurur; qapı testi əlavə edildi.
F18. [VACİB] Xüsusi kiosk terminalı AÇILMIR: `KompasOS.UI.exe --kiosk` adi login ekranı göstərir.
     `--kiosk` yalnız KioskLauncher-də oxunur, `IKioskLauncher.StartKiosk()`-u isə 13b8a67-dən bəri
     HEÇ KİM çağırmır (admin paneldəki düymə qəsdən silinib, əvəzində heç nə qoşulmayıb).
     Nəticə: KioskWindow/KioskShellViewModel (b751502-dəki geri sayım daxil) əlçatmaz kod; CLAUDE.md §7
     mövcud olmayan davranışı təsvir edir. «kiosk» marşrutu (KioskMainView) da menyuda yoxdur.
F19. HR «Kamera Nəzarəti — Filiallar» ekranını GÖRÜR, amma açanda «Siyahı oxunmadı — ... «can_manage_positions»
     səlahiyyəti tələb olunur» (CAMERA_STORES_LOAD_FAILED): ekran bir icazə ilə açılır, filial siyahısı
     StoreManagementUseCase.ListAsync ilə başqa icazə tələb edir. Görmək=səlahiyyət pozulur + texniki flag adı sızır.
F20. [KONFİQURASİYA] Drive bağlantısı yoxdur → manual cərimənin 2 foto sübutu yerli növbədə qalır
     (EVIDENCE_UPLOAD_NO_CONNECTION hər dəqiqə). İstifadəçiyə heç yerdə «sübutlar göndərilmir» deyilmir.

## Rol turları (16:36–16:42)
- [x] Kamera: 5 bölmə, xəta yoxdur. - [x] HR: 32 bölmə, 1 xəta (F19). - [x] Satıcı: 3 bölmə, xəta yoxdur.
- [x] Tapşırıq zənciri: menecer özünə (avtomatik) → sübut → özü təsdiqləyə bilmir (düzgün) → HR təsdiqlədi.
      Sübut mətni itib (F16), bildiriş yoxdur (F8).

## Düzəlişlər (2026-09-26/27, budaq fix/qa-gezinti-tapintilari) — 4041 test yaşıl, build 0 xəbərdarlıq
DÜZƏLDİ: F1 F2 F3 F4 F5 F7 F8 F9 F10 F11 F12 F13 F14 F15 F16 F17 F19 + dialoq kənarları (UI-1)
QALIR (qərar lazımdır): F18 (kiosk terminalı), qrup tapşırığı. KONFİQURASİYA: F6, F20.

## Canlı yoxlama (2026-09-27 03:00–03:06)
- [x] F13: CEO «Cərimə İcmalı»nda 2 gözləyən cərimə görünür (Filial sütunu ilə).
- [x] QA Kamera-nın özünə yazdığı cərimə rədd edildi — bildiriş getmədi (nəşr olunmamışdı, düzgün).
- [!] QA Satıcı cəriməsinin nəşri BLOKLANDI: «Sübut şəkli hələ Google Drive-a yüklənməyib» (Y-30 qapısı).
      Drive bağlantısı olmadan HEÇ BİR manual cərimə nəşr oluna bilməz → F20 artıq vacibdir.
- [x] F8: CEO elanı → 6 alıcı; satıcının zəngində sayğac «2», açanda elan + tapşırıq, sayğac sıfırlandı.
- [x] F16: satıcı sübut göndərdi → CEO «Sübut təsdiqinizi gözləyir» bildirişi, təsdiq növbəsində sübut mətni
      və təsdiq dialoqunda sübutun özü görünür; təsdiqdən sonra satıcıya «Tapşırığınız təsdiqləndi».

## Bildirişlər, səs, söhbət düyməsi (2026-09-27 13:00–13:15) — 4052 test yaşıl

Sahibin sualları: «elan, bayram, ad günü bildirişləri düşür?», «bütün bildirişlər işləməlidir, səs
əlavə et», «filiallar arası söhbət sağ-aşağıda düymə olsun, texniki dəstəklə birlikdə, seçim edərək».

Kod:
- Bayram: əlavə edilən bayram hamıya (`HolidayAddedEvent`); bir gün əvvəl «Sabah bayramdır» (gündəlik işçi).
- Ad günü: sahibinə təbrik, filial həmkarlarına xatırlatma (gündəlik işçi, kompüterlər arası təkrarsız).
- Təsdiq gözləyən sorğular səlahiyyət sahiblərinə (canlı `v_effective_permissions`, filial sərhədi ilə):
  illik məzuniyyət, növbə dəyişmə, köçürmə, cərimə etirazı, qayıdış eskalasiyası, ikili nəzarət,
  yüksək ciddiyyətli istisna, fövqəladə giriş, açıq növbə götürülməsi, icazəsiz qayıb.
- Qərarlar işçiyə: etiraz qəbul/RƏDD (əvvəl rədd heç bir iz buraxmırdı), səhər girişinin rəddi
  (əvvəl hadisə heç yaranmırdı), məzuniyyət ləğvi, performans; hamıya: yeniliklər, açıq növbə.
- Səs: zəngə YENİ bildiriş → Windows «Bildiriş» səsi; söhbət mesajı → «Ani mesaj» səsi.
  Root açarları: `NOTIFICATION_SOUND_ENABLED` (yeni, 025), `CHAT_NOTIFICATION_SOUND_ENABLED`.
- Söhbət düyməsi: hər ekranda sağ-aşağı; «Filiallar Arası» menyu bölməsi silindi.

Canlı:
- [x] Satıcı (QA Gənclik): düymə görünür; panel birbaşa filial söhbətinə açıldı (texniki dəstək icazəsi
      bazada yoxdur — 024 tətbiq olunmayıb). Enza-ya yeni söhbət + 2 mesaj göndərildi.
- [x] Menecer (Enza): düymədə «2» nişanı; söhbət siyahıda 2 oxunmamışla; cavab yazıldı.
- [x] CEO: satıcının məzuniyyət sorğusu zəngə düşdü — «İllik məzuniyyət sorğusu: QA Satıcı».
- [x] CEO: seçim ekranı hər iki variantla; texniki dəstəyə mesaj getdi və pəncərədə göründü.
- [!] Tapılıb və düzəldilib: (1) düymə səhifənin sağ-aşağı düyməsini («Tabeli təsdiqlə») örtürdü →
      status sətrinin üstünə endirildi; (2) öz mesajı SOLDA, filial rəngi YOX idi (yerli atribut
      Style trigger-ini söndürürdü — tam ekran söhbətdə də) → qapı testi əlavə olundu;
      (3) göndərişdən sonra mesaj ~6 s görünmürdü → dərhal göstərilir, «Göndərilir…» statusu.

## İnteqrasiyalar — «işləyirmi?» (2026-09-27)
- [!] Telegram: kod yolu işləyir, lakin bu şirkət üçün bot token/chat ID YOXDUR
      (`TELEGRAM_SEND_SKIPPED reason=not_configured`). Qurmaq: Root → «Telegram Bot».
- [!] Drive: aktiv bağlantı YOXDUR — 2 sübut növbədə qalır, manual cərimə nəşri bloklanır (F20).
- [✗] Ehtiyat nüsxə: İŞLƏMİR. Ekran yalnız metadata sətri yazır (`pending://…`, 0 MB); fiziki dump
      yaradan xidmət kodda YOXDUR. Yeganə «bərpa nöqtəsi» (21.09) boşdur.
- [✗] Baza/bulud keçidi: məlumat köçürmə addımı `NotSupportedException` atır («boru xətti hələ
      qurulmayıb») — keçid sükutla yox, açıq xəta ilə dayanır. Canlı bazada sınanmadı (paylaşılan baza).
