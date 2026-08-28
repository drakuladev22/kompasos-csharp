using System;
using System.Text.RegularExpressions;

namespace KompasOS.Core.Domain.Branding;

/// <summary>
/// SPEC TENANT-1 Faza 2 (`tenant_branding.py` köçürməsi) — Şirkət kimliyi aqreqatı.
/// <para>
/// <b>Rəng RƏDD EDİLMİR — İŞARƏLƏNİR:</b> müştərinin rəsmi brend rəngi həqiqətən açıq ola bilər;
/// onu qadağan etmək qərarını müştəriyə vermək düzgündür. Use case dəyəri yazır, xəbərdarlıq isə
/// UI-a qaytarılır və audit yazısında qalır.
/// </para>
/// </summary>
public sealed class TenantBranding : AggregateRoot
{
    public const int MinCompanyNameLength = 2;
    public const int MaxLogoBytes = 512 * 1024;   // 512 KB — audit_logs JSONB-ni şişirdir.
    private static readonly Regex AccentColorPattern = new("^#[0-9A-Fa-f]{6}$", RegexOptions.Compiled);

    private TenantBranding(
        Guid tenantId, string companyName, byte[]? logoPng, string? accentColor,
        Guid? updatedBy, DateTimeOffset? updatedAtUtc)
    {
        TenantId = tenantId;
        CompanyName = companyName;
        LogoPng = logoPng;
        AccentColor = accentColor;
        UpdatedBy = updatedBy;
        UpdatedAtUtc = updatedAtUtc;
    }

    public Guid TenantId { get; }
    public string CompanyName { get; private set; }
    public byte[]? LogoPng { get; private set; }
    public string? AccentColor { get; private set; }
    public Guid? UpdatedBy { get; private set; }
    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public static TenantBranding Default(Guid tenantId, string defaultName = "KompasOS")
        => new(tenantId, defaultName, null, null, null, null);

    public static TenantBranding Hydrate(
        Guid tenantId, string companyName, byte[]? logoPng, string? accentColor,
        Guid? updatedBy, DateTimeOffset? updatedAtUtc)
        => new(tenantId, companyName, logoPng, accentColor, updatedBy, updatedAtUtc);

    /// <summary>
    /// Bütün sahələri yeniləyir. `null` = «dəyişmə»; silmək üçün <paramref name="clearLogo"/> /
    /// <paramref name="clearAccent"/> istifadə olunur — `null`-u «sil» saysaydıq, yalnız adı
    /// dəyişən ekran loqonu da sükutla silərdi.
    /// </summary>
    public string Update(
        string? companyName, byte[]? logoPng, string? accentColor,
        bool clearLogo, bool clearAccent, Guid actorId, DateTimeOffset atUtc)
    {
        RequireUtc(atUtc, nameof(atUtc));
        if (companyName is not null)
        {
            var trimmed = companyName.Trim();
            if (trimmed.Length < MinCompanyNameLength)
                throw new InvalidOperationException(
                    $"Şirkət adı minimum {MinCompanyNameLength} simvol olmalıdır.");
            CompanyName = trimmed;
        }
        if (clearLogo) LogoPng = null;
        else if (logoPng is not null)
        {
            if (logoPng.Length > MaxLogoBytes)
                throw new InvalidOperationException(
                    $"Loqo çox böyükdür — maksimum {MaxLogoBytes / 1024} KB.");
            if (!IsPng(logoPng))
                throw new InvalidOperationException("Loqo PNG formatında olmalıdır.");
            LogoPng = logoPng;
        }
        if (clearAccent) AccentColor = null;
        else if (accentColor is not null)
        {
            if (!AccentColorPattern.IsMatch(accentColor))
                throw new InvalidOperationException("Vurğu rəngi #RRGGBB formatında olmalıdır.");
            AccentColor = accentColor.ToUpperInvariant();
        }

        UpdatedBy = actorId;
        UpdatedAtUtc = atUtc;
        var warning = AccessibilityWarning();
        RecordEvent(new TenantBrandingUpdatedEvent(TenantId, actorId, warning, atUtc));
        return warning;
    }

    /// <summary>Kontrast xəbərdarlığı — boş sətir «problem yoxdur».</summary>
    public string AccessibilityWarning()
    {
        if (AccentColor is null || AccentColor.Length != 7) return string.Empty;
        // WCAG relative luminance — tam formula deyil; sadə heurisitika kifayətdir:
        // açıq rənglərdə (luminance > 0.72) ağ mətn oxunmayacaq.
        var r = Convert.ToInt32(AccentColor.Substring(1, 2), 16) / 255.0;
        var g = Convert.ToInt32(AccentColor.Substring(3, 2), 16) / 255.0;
        var b = Convert.ToInt32(AccentColor.Substring(5, 2), 16) / 255.0;
        var luminance = 0.2126 * r + 0.7152 * g + 0.0722 * b;
        return luminance > 0.72
            ? "Seçilmiş vurğu rəngi açıqdır — üzərində ağ mətn oxunmayacaq."
            : string.Empty;
    }

    private static bool IsPng(byte[] bytes)
    {
        // PNG signature: 89 50 4E 47 0D 0A 1A 0A
        if (bytes.Length < 8) return false;
        return bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47
            && bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A;
    }

    private static void RequireUtc(DateTimeOffset moment, string field)
    {
        if (moment.Offset != TimeSpan.Zero)
            throw new ArgumentException($"«{field}» UTC olmalıdır.", field);
    }
}

public sealed record TenantBrandingUpdatedEvent(
    Guid TenantId, Guid ActorId, string Warning, DateTimeOffset OccurredAt) : IDomainEvent;
