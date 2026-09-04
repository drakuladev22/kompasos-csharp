#nullable enable
using System;

namespace KompasOS.Core.Domain.Policies;

/// <summary>
/// İcazə güzəştinin MƏNBƏYİ (<c>LEAVE_ALLOWANCE_SOURCE</c> Root parametri).
/// </summary>
public enum LeaveAllowanceSource
{
    /// <summary>Seçilmiş İcazə Növünün standart müddəti (defolt).</summary>
    LeaveType = 0,

    /// <summary>Bütün icazələr üçün Root-un təyin etdiyi SABİT müddət.</summary>
    Fixed = 1,

    /// <summary>Güzəşt yoxdur — spesifikasiyanın ən sərt oxunuşu.</summary>
    None = 2,
}

/// <summary>
/// K-19 — bir icazə sorğusu üçün güzəşt müddətini hesablayır (Python
/// <c>LeaveAllowancePolicy</c> portu).
///
/// <para>
/// <b>NİYƏ İNDİ YAZILDI:</b> <c>LEAVE_ALLOWANCE_SOURCE</c> və
/// <c>LEAVE_ALLOWANCE_FIXED_MINUTES</c> açarları C#-da yalnız AD kimi mövcud idi
/// (<see cref="SystemLimitKey"/> siyahısında və <see cref="DefaultLimits"/> cədvəlində) —
/// heç bir kod onları OXUMURDU. Güzəşt tamamilə çağıran qatdan gəlirdi.
/// </para>
///
/// <para>
/// <b>Bu, birbaşa PUL məsələsidir.</b> Cərimə düsturu
/// <c>max(0, gecikmə) × 2 + istənilən</c> şəklindədir və «istənilən» məhz güzəştdir.
/// Root <c>NONE</c> seçsə də sistem İcazə Növünün müddətini tətbiq etməyə davam edirdi —
/// yəni sahibkarın qərarı heç bir təsir göstərmirdi və heç bir xəta da verilmirdi.
/// </para>
/// </summary>
public readonly record struct LeaveAllowancePolicy
{
    public LeaveAllowanceSource Source { get; }

    /// <summary><see cref="LeaveAllowanceSource.Fixed"/> halında tətbiq olunan müddət.</summary>
    public int FixedMinutes { get; }

    private LeaveAllowancePolicy(LeaveAllowanceSource source, int fixedMinutes)
    {
        Source = source;
        FixedMinutes = fixedMinutes;
    }

    /// <summary>Python <c>DEFAULT_LIMITS</c> ilə eyni defolt: İcazə Növünün müddəti.</summary>
    public static LeaveAllowancePolicy Default => new(LeaveAllowanceSource.LeaveType, 0);

    public static LeaveAllowancePolicy Create(LeaveAllowanceSource source, int fixedMinutes) =>
        // Mənfi güzəşt cəriməni ARTIRARDI — sükutla 0-a sıxılır (Python `__post_init__`
        // istisna atır, lakin orada dəyər koddan gəlir; burada mənbə Root panelidir və
        // istifadəçinin yazdığı «-5» bütün icazə axınını dayandırmamalıdır).
        new(source, fixedMinutes < 0 ? 0 : fixedMinutes);

    /// <summary>
    /// Güzəşt müddəti (dəqiqə).
    /// </summary>
    /// <param name="leaveTypeMinutes">
    /// Seçilmiş İcazə Növünün standart müddəti. Növ seçilməyibsə <c>null</c> → güzəşt 0.
    /// </param>
    public int Resolve(int? leaveTypeMinutes) => Source switch
    {
        LeaveAllowanceSource.None => 0,
        LeaveAllowanceSource.Fixed => FixedMinutes,
        // `max(0, …)` Python ilə eyni: korlanmış kataloq sətri mənfi müddət saxlasa belə
        // güzəşt mənfi olmur.
        _ => leaveTypeMinutes is int m && m > 0 ? m : 0,
    };

    /// <summary>
    /// Root parametrlərindən qurur. Naməlum və ya korlanmış dəyər → defolt
    /// (<see cref="LeaveAllowanceSource.LeaveType"/>) — Python <c>from_limits</c> ilə eyni.
    /// <para>
    /// <b>Niyə naməlum dəyərdə <c>NONE</c> deyil, defolt:</b> <c>NONE</c> güzəşti sıfırlayıb
    /// hər işçiyə dərhal cərimə yazardı. Yazı səhvi işçiyə pul cəriməsi ilə nəticələnməməlidir.
    /// </para>
    /// </summary>
    public static LeaveAllowancePolicy FromRaw(string? rawSource, string? rawFixedMinutes)
    {
        var source = ParseSource(rawSource);

        var fixedMinutes = 0;
        if (int.TryParse(rawFixedMinutes, out var parsed) && parsed > 0)
            fixedMinutes = parsed;

        return Create(source, fixedMinutes);
    }

    private static LeaveAllowanceSource ParseSource(string? raw) =>
        (raw ?? string.Empty).Trim().ToUpperInvariant() switch
        {
            "NONE" => LeaveAllowanceSource.None,
            "FIXED" => LeaveAllowanceSource.Fixed,
            "LEAVE_TYPE" => LeaveAllowanceSource.LeaveType,
            _ => LeaveAllowanceSource.LeaveType,
        };
}
