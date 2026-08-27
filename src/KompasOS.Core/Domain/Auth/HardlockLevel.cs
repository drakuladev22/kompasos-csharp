namespace KompasOS.Core.Domain.Auth;

/// <summary>
/// SPEC Faza 2.4 — flag-ə tətbiq olunan struktur zəmanət səviyyəsi.
/// Root belə <see cref="RootOnly"/>-ni delegasiya edə bilməz (yəni CEO-ya belə vermək qadağandır).
/// </summary>
public enum HardlockLevel
{
    /// <summary>Adi flag — istənilən aktor öz pilləsindən aşağı verə bilər.</summary>
    None = 0,

    /// <summary>Root override ilə başqasına verilə bilər, defolt isə məhduddur.</summary>
    Delegable = 1,

    /// <summary>Yalnız Root və CEO — Admin və aşağı verilə bilməz.</summary>
    RootCeo = 2,

    /// <summary>Yalnız Root — CEO və heç kimə verilə bilməz. 8 flag.</summary>
    RootOnly = 3
}
