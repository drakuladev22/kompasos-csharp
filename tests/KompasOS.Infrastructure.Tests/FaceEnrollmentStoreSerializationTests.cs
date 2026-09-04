using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using KompasOS.Infrastructure.Database;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// FAZA 6 / Y-10 — etalon üz vektorunun seriallaşdırılması.
///
/// <para>
/// <b>Niyə ayrıca test:</b> vektor <c>text</c> sütununda saxlanılır və oxşarlıq hesabı
/// birbaşa onun dəqiqliyindən asılıdır. Dəqiqlik itkisi kompilyasiya xətası vermir —
/// sadəcə üz doğrulaması bir gün «yaxın, amma keçmir» deməyə başlayır və səbəb tapılmır.
/// </para>
/// </summary>
public class FaceEnrollmentStoreSerializationTests
{
    /// <summary>
    /// «R» formatı round-trip zəmanətidir. <c>float.ToString()</c> defoltu aşağı
    /// dəqiqliklidir və vektoru SÜKUTLA sürüşdürərdi.
    /// </summary>
    [Fact]
    public void Embedding_round_trips_without_precision_loss()
    {
        var rng = new Random(2810);
        var original = Enumerable.Range(0, 512)
            .Select(_ => (float)(rng.NextDouble() * 2 - 1))
            .ToArray();

        var restored = SupabaseFaceEnrollmentStore.Deserialize(
            SupabaseFaceEnrollmentStore.Serialize(original));

        Assert.Equal(original.Length, restored.Length);
        for (var i = 0; i < original.Length; i++)
            Assert.Equal(original[i], restored[i]);   // bit-bərabər, tolerans YOX
    }

    /// <summary>
    /// Mədəniyyət İNVARİANTDIR: operatorun regional parametri onluq ayırıcısını vergülə
    /// çevirsəydi, vektor öz elementlərinə parçalanardı.
    /// </summary>
    [Fact]
    public void Serialization_is_culture_invariant()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            // Azərbaycan/alman mədəniyyətlərində onluq ayırıcısı vergüldür.
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");

            var original = new[] { 0.5f, -0.25f, 1.75f };
            var text = SupabaseFaceEnrollmentStore.Serialize(original);

            Assert.Equal(2, text.Count(c => c == ','));   // yalnız 3 element = 2 ayırıcı
            Assert.Equal(original, SupabaseFaceEnrollmentStore.Deserialize(text));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
}
