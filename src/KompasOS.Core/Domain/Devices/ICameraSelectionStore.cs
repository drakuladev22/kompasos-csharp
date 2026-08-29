using System.Threading;
using System.Threading.Tasks;

namespace KompasOS.Core.Domain.Devices;

/// <summary>
/// Port — istifadəçinin seçdiyi <c>VideoCapture</c> indeksinin dayanıqlı yaddaşı.
/// Cihaz siyahısı dəyişəndə (USB kamera qoşulub-çıxarılanda) index sabit qalır;
/// enumeration siyahısında həmin index tapılmasa çağıran default 0-a düşməlidir.
/// </summary>
public interface ICameraSelectionStore
{
    /// <summary>Saxlanan indeks. Fayl yoxdursa və ya korlanıbsa <c>0</c> qaytarır.</summary>
    Task<int> GetSelectedIndexAsync(CancellationToken cancellationToken = default);

    /// <summary>İndeks yazır. Konkurent yazılar bir-birini korlaya bilməz.</summary>
    Task SetSelectedIndexAsync(int index, CancellationToken cancellationToken = default);
}
