using Xunit;

// ─────────────────────────────────────────────────────────────────────────────
// Bu paket TƏK-AXINDA qaçır. Qərar 2026-09-05-də CI məlumatına əsasən verildi.
//
// NƏ BAŞ VERİRDİ: iki nüvəli GitHub agentində xUnit kolleksiyaları paralel qaçırdı və
// Argon2 testləri (qəsdən yavaş və yaddaş-tutumlu KDF) CPU-nu doydururdu. Nəticədə
// taymaut ölçən testlər MƏHSUL KODU DÜZGÜN İŞLƏDİYİ HALDA sınırdı:
//
//   • TelegramSupportBotSourceTests.The_request_timeout_comes_from_system_limits
//     — 50 ms-lik `CancelAfter` taymeri işə düşdü (sorğu ləğv olundu), amma nəticə
//       cəmi 18.5 saniyəyə müşahidə edildi;
//   • IntegrationLimitWiringTests.The_erp_connection_test_timeout_comes_from_system_limits;
//   • HttpTimeoutRegressionTests.A_download_that_exceeds_the_configured_limit…;
//   • AuthCryptoRegressionTests.PinHasher_ConcurrentPreload… — 3 oxucudan biri 10 saniyəlik
//     son müddətə çatmadı (gözlənilən 3, alınan 2).
//
// NİYƏ HƏLL «HƏDDİ BÖYÜTMƏK» DEYİL: hədləri artırmaq problemi gizlədir — növbəti dəfə
// başqa test sınacaq. Taymaut ölçən test, tərifinə görə, CPU-su doymuş maşında etibarlı
// ola bilməz. Seriyalı icra səbəbi ARADAN QALDIRIR.
//
// NƏ İTİRİLMİR: konkurentlik ƏHATƏSİ. Konkurentliyi yoxlayan testlər öz axınlarını ÖZLƏRİ
// yaradır (`Task.Run`, `Parallel.For`) — xUnit-in testlər-arası paralelliyinə söykənmirlər.
// Ölçüldü: paket 12 s → 27 s. Determinizm üçün münasib qiymətdir.
// ─────────────────────────────────────────────────────────────────────────────
[assembly: CollectionBehavior(DisableTestParallelization = true)]
