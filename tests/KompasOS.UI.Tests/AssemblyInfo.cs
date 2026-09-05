using Xunit;

// ─────────────────────────────────────────────────────────────────────────────
// Bu paket də TƏK-AXINDA qaçır — səbəb `KompasOS.Infrastructure.Tests`-dəki ilə eynidir,
// üstəlik UI tərəfində daha kəskindir: `DispatcherLikeSynchronizationContext.PumpUntil`
// və `Sta.Run` REAL axın tutur və `Thread.Sleep(5)` ilə fırlanır. Paralel kolleksiyalar
// iki nüvəli agentdə bir-birinin növbəsini bloklayırdı; nəticədə 2026-09-05 CI icrasında
// `ViewLoadHookTests.Reloads_are_serialised_never_two_at_once` və
// `KioskShellCrashGuardTests.The_break_end_lock_screen_retries_a_bounded_number_of_times`
// məhsul kodu düzgün işlədiyi halda sındı.
//
// Konkurentlik əhatəsi itmir: müvafiq testlər öz axınlarını özləri yaradır.
// Ölçüldü: paket 10 s → 20 s.
// ─────────────────────────────────────────────────────────────────────────────
[assembly: CollectionBehavior(DisableTestParallelization = true)]
