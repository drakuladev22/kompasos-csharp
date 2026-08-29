using System;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Tests;

// Batch A tenant regression testləri üçün paylaşılan helper-lər.
// ForTests factory Obsolete-dir — istehsalata gedən heç bir kod bu warning-i basıb
// keçirməməlidir; test faylı isə açıq susdurur (bu naxış SPEC Batch A çıxış §3.5-də).
#pragma warning disable CS0618

internal static class TenantTestSupport
{
    public static readonly Guid TenantA = new("aaaaaaaa-0000-0000-0000-000000000001");
    public static readonly Guid TenantB = new("bbbbbbbb-0000-0000-0000-000000000002");

    // Well-known "burnt-in" IDs — regression üçün mask-ın son 4 hex-i seçdiyi
    // deterministik olsun. Real Guid.NewGuid() istifadə etsək, "hex səhvən üst-üstə düşür"
    // false-positive-i alarıq — SEC-008 regresiyada bu təhlükəlidir.
    public static readonly Guid TenantWithHexEndAAAA = new("11111111-2222-3333-4444-55555555aaaa");
    public static readonly Guid TenantWithHexEndBBBB = new("99999999-8888-7777-6666-77777777bbbb");

    public static TenantScope ScopeA() => TenantScope.ForTests(TenantA);
    public static TenantScope ScopeB() => TenantScope.ForTests(TenantB);
}

#pragma warning restore CS0618
