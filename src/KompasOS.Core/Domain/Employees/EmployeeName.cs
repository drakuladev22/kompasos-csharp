using System;

namespace KompasOS.Core.Domain.Employees;

/// <summary>
/// İşçinin ad-soyad cütü — dəyişməz value object.
/// <para>
/// Ad-soyad yalnız normallaşmış (kənar boşluqları silinmiş) formada saxlanılır.
/// Anonimləşdirmə (SPEC §3.2 retensiya siyasəti) üçün <see cref="Anonymized"/>
/// bir dəyər verir — ad "Anonimləşdirilib", soyad boşdur.
/// </para>
/// </summary>
public readonly record struct EmployeeName
{
    /// <summary>Anonimləşdirmə üçün defolt dəyər (SPEC §3.2).</summary>
    public const string AnonymizedFirstName = "Anonimləşdirilib";

    public string FirstName { get; }
    public string LastName { get; }

    public EmployeeName(string firstName, string lastName)
    {
        if (firstName is null) throw new ArgumentNullException(nameof(firstName));
        if (lastName is null) throw new ArgumentNullException(nameof(lastName));

        var f = firstName.Trim();
        var l = lastName.Trim();
        if (f.Length == 0)
            throw new ArgumentException("Ad boş ola bilməz.", nameof(firstName));

        FirstName = f;
        LastName = l;
    }

    /// <summary>Retensiya dövrü keçmiş, deaktiv işçi üçün adsız marker.</summary>
    public static EmployeeName Anonymized => new(AnonymizedFirstName, string.Empty);

    public string Full => LastName.Length == 0 ? FirstName : $"{FirstName} {LastName}";

    public override string ToString() => Full;
}
