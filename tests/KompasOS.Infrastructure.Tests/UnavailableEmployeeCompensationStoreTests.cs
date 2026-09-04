using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Employees;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Infrastructure.Database;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Canlı sxemdə maaş/kompensasiya cədvəli olmadığı üçün
/// <see cref="UnavailableEmployeeCompensationStore"/> AÇIQ imtina edir.
/// <para>
/// Bu testlərin məqsədi bir refaktorinqin imtinanı «sükutla uğurlu» qoluna çevirməsinin
/// qarşısını almaqdır — belə olsa HR toplu maaş dəyişikliyini «tətbiq olundu» görər,
/// halbuki heç yerə yazılmayıb.
/// </para>
/// </summary>
public class UnavailableEmployeeCompensationStoreTests
{
    private static UnavailableEmployeeCompensationStore Create() =>
        new(NullLogger<UnavailableEmployeeCompensationStore>.Instance);

    [Fact]
    public async Task Cagirilanda_Sukutla_Ugurlu_Qayitmir_Istisna_Atir()
    {
        var sut = Create();

        await Assert.ThrowsAsync<NotSupportedException>(
            () => sut.UpdateMonthlyAsync(Guid.NewGuid(), new Money(1500m), CancellationToken.None));
    }

    [Fact]
    public async Task Istisna_Mesaji_Sebebi_Ve_Isleyen_Emeliyyatlari_Izah_Edir()
    {
        var sut = Create();

        var ex = await Assert.ThrowsAsync<NotSupportedException>(
            () => sut.UpdateMonthlyAsync(Guid.NewGuid(), new Money(1500m), CancellationToken.None));

        Assert.Equal(UnavailableEmployeeCompensationStore.Reason, ex.Message);
        Assert.Contains("cədvəli yoxdur", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Istisna_BulkOperationsUseCase_Sətir_catch_i_Terefinden_UDULMUR()
    {
        // `BulkOperationsUseCase.ExecuteAsync` sətir səviyyəsində YALNIZ bu üç tipi tutur.
        // `NotSupportedException` onların heç birindən törəmir — deməli yuxarıya çıxır və
        // «uğurlu sətir» kimi sayılmır.
        var sut = Create();
        var thrown = await Record.ExceptionAsync(
            () => sut.UpdateMonthlyAsync(Guid.NewGuid(), new Money(1m), CancellationToken.None));

        Assert.NotNull(thrown);
        Assert.IsNotType<InvalidOperationException>(thrown);
        Assert.IsNotType<UnauthorizedAccessException>(thrown);
        Assert.IsNotType<ArgumentException>(thrown);
    }

    [Fact]
    public void Port_Ile_Uyusur_Ve_Yalniz_Yazi_Metodu_Var()
    {
        Assert.True(typeof(IEmployeeCompensationStore).IsAssignableFrom(typeof(UnavailableEmployeeCompensationStore)));

        var methods = typeof(IEmployeeCompensationStore).GetMethods();
        Assert.Single(methods);
        Assert.Equal(nameof(IEmployeeCompensationStore.UpdateMonthlyAsync), methods[0].Name);
    }
}
