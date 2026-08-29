using System;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Tests;

public class TenantMismatchExceptionTests
{
    [Fact]
    public void Message_tenant_ID_ləri_maskalanmış_saxlayır()
    {
        var expected = new Guid("11111111-2222-3333-4444-abcdef123456");
        var actual = new Guid("99999999-8888-7777-6666-abcdef987654");

        var ex = new TenantMismatchException(expected, actual, "fine.get");

        // Tam GUID mesajda görünməməli — yalnız son 4 hex
        Assert.DoesNotContain("11111111", ex.Message);
        Assert.DoesNotContain("99999999", ex.Message);
        Assert.DoesNotContain(expected.ToString(), ex.Message);
        Assert.DoesNotContain(actual.ToString(), ex.Message);

        // Son 4 hex mövcud olmalı (existence disclosure yox, debug siqnalı)
        Assert.Contains("3456", ex.Message);
        Assert.Contains("7654", ex.Message);
        Assert.Contains("fine.get", ex.Message);
    }

    [Fact]
    public void IsSecurityCritical_həmişə_true()
    {
        var ex = new TenantMismatchException(Guid.NewGuid(), Guid.NewGuid(), "op");
        Assert.True(ex.IsSecurityCritical);
    }

    [Fact]
    public void Properties_konstruktor_arqumentlərini_qaytarır()
    {
        var expected = Guid.NewGuid();
        var actual = Guid.NewGuid();
        var ex = new TenantMismatchException(expected, actual, "audit.write");

        Assert.Equal(expected, ex.ExpectedTenantId);
        Assert.Equal(actual, ex.ActualTenantId);
        Assert.Equal("audit.write", ex.Operation);
    }

    [Fact]
    public void Operation_null_ArgumentNullException_atır()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new TenantMismatchException(Guid.NewGuid(), Guid.NewGuid(), null!));
    }
}
