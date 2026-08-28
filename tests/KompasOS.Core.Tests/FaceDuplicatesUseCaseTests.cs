using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.FaceControl;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>v2backlog Faza 6.2 — dublik-üz aşkarlaması qaydaları.</summary>
public class FaceDuplicatesUseCaseTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Store = Guid.NewGuid();
    private static readonly Guid EmpA = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid EmpB = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid EmpC = new("33333333-3333-3333-3333-333333333333");
    private static readonly DateTimeOffset T0 = new(2026, 5, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Identical_Vectors_Are_Flagged_As_Duplicates()
    {
        var reader = new StubReader(
            new FaceProfileSnapshot(EmpA, Store, new float[] { 0.1f, 0.2f, 0.3f }),
            new FaceProfileSnapshot(EmpB, Store, new float[] { 0.1f, 0.2f, 0.3f }));
        var uc = new FaceDuplicatesUseCase(reader);
        var findings = await uc.FindAsync(Tenant, tolerance: 0.6, asOf: T0);
        Assert.Single(findings);
        Assert.Equal(EmpA, findings[0].LeftEmployeeId);
        Assert.Equal(EmpB, findings[0].RightEmployeeId);
    }

    [Fact]
    public async Task Distant_Vectors_Are_Ignored()
    {
        var reader = new StubReader(
            new FaceProfileSnapshot(EmpA, Store, new float[] { 0.0f, 0.0f, 0.0f }),
            new FaceProfileSnapshot(EmpB, Store, new float[] { 1.0f, 1.0f, 1.0f }));
        var uc = new FaceDuplicatesUseCase(reader);
        var findings = await uc.FindAsync(Tenant, tolerance: 0.6, asOf: T0);
        Assert.Empty(findings);
    }

    [Fact]
    public async Task Different_Dimensions_Are_Skipped()
    {
        // Kitabxana versiyası dəyişikliyi — yalan pozitiv olmasın.
        var reader = new StubReader(
            new FaceProfileSnapshot(EmpA, Store, new float[] { 0.1f, 0.2f, 0.3f }),
            new FaceProfileSnapshot(EmpB, Store, new float[] { 0.1f, 0.2f }));
        var uc = new FaceDuplicatesUseCase(reader);
        var findings = await uc.FindAsync(Tenant, tolerance: 0.6, asOf: T0);
        Assert.Empty(findings);
    }

    [Fact]
    public async Task Empty_Or_Missing_Embeddings_Are_Ignored()
    {
        var reader = new StubReader(
            new FaceProfileSnapshot(EmpA, Store, Array.Empty<float>()),
            new FaceProfileSnapshot(EmpB, Store, new float[] { 0.1f, 0.2f }));
        var uc = new FaceDuplicatesUseCase(reader);
        Assert.Empty(await uc.FindAsync(Tenant, tolerance: 0.6, asOf: T0));
    }

    [Fact]
    public async Task Each_Pair_Reported_Once_And_Ordered_By_Employee_Id()
    {
        // Üç eyni vektor → C(3,2) = 3 cüt
        var vec = new float[] { 0.1f, 0.2f, 0.3f };
        var reader = new StubReader(
            new FaceProfileSnapshot(EmpC, Store, vec),
            new FaceProfileSnapshot(EmpA, Store, vec),
            new FaceProfileSnapshot(EmpB, Store, vec));
        var uc = new FaceDuplicatesUseCase(reader);
        var findings = await uc.FindAsync(Tenant, tolerance: 0.6, asOf: T0);
        Assert.Equal(3, findings.Count);
        // Kiçik-ID əvvəl.
        Assert.All(findings, f => Assert.True(f.LeftEmployeeId.CompareTo(f.RightEmployeeId) < 0));
    }

    [Fact]
    public async Task Dedupe_Key_Uses_Pair_Plus_Day()
    {
        var vec = new float[] { 0.1f, 0.2f, 0.3f };
        var reader = new StubReader(
            new FaceProfileSnapshot(EmpA, Store, vec),
            new FaceProfileSnapshot(EmpB, Store, vec));
        var uc = new FaceDuplicatesUseCase(reader);
        var findings = await uc.FindAsync(Tenant, tolerance: 0.6, asOf: T0);
        Assert.Equal($"{EmpA}:{EmpB}:2026-05-01", findings[0].DedupeKey);
    }

    [Fact]
    public async Task Store_Id_From_Either_Side_Is_Preserved()
    {
        var vec = new float[] { 0.1f, 0.2f, 0.3f };
        var reader = new StubReader(
            new FaceProfileSnapshot(EmpA, null, vec),
            new FaceProfileSnapshot(EmpB, Store, vec));
        var uc = new FaceDuplicatesUseCase(reader);
        var findings = await uc.FindAsync(Tenant, tolerance: 0.6, asOf: T0);
        Assert.Equal(Store, findings[0].StoreId);
    }

    private sealed class StubReader : IFaceProfileReader
    {
        private readonly IReadOnlyList<FaceProfileSnapshot> _profiles;
        public StubReader(params FaceProfileSnapshot[] profiles) => _profiles = profiles;
        public Task<IReadOnlyList<FaceProfileSnapshot>> ListAllProfilesAsync(Guid t, CancellationToken ct = default) =>
            Task.FromResult(_profiles);
    }
}
