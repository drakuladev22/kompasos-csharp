using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Compliance;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;
using static KompasOS.Core.Tests.HrTestSupport;

namespace KompasOS.Core.Tests;

/// <summary>SPEC Faza 7 — DocumentComplianceUseCase + DocumentRuleEvaluator invariantları.</summary>
public class DocumentComplianceTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Emp = new("22222222-2222-2222-2222-222222222222");
    private static readonly DateOnly Today = new(2026, 3, 1);

    [Fact]
    public void Evaluator_Flags_Expired()
    {
        var docs = new List<BlockingDocumentSnapshot>
        {
            new("SANITAR", "S1", new DateOnly(2026, 2, 15)),
        };
        var findings = DocumentRuleEvaluator.Evaluate(Today, docs);
        Assert.Single(findings);
        Assert.Equal(DocumentFindingSeverity.Expired, findings[0].Severity);
        Assert.True(findings[0].IsBlockingNow);
    }

    [Fact]
    public void Evaluator_Flags_Expiring_Within_Warning_Window()
    {
        var docs = new List<BlockingDocumentSnapshot>
        {
            new("MUQAVILE", "M9", new DateOnly(2026, 3, 10)),
        };
        var findings = DocumentRuleEvaluator.Evaluate(Today, docs, expiryWarningDays: 14);
        Assert.Single(findings);
        Assert.Equal(DocumentFindingSeverity.Expiring, findings[0].Severity);
        Assert.False(findings[0].IsBlockingNow);
    }

    [Fact]
    public void Evaluator_Ignores_Documents_With_No_Expiry()
    {
        // Müddətsiz sənəd heç vaxt «bitmiş» ola bilməz.
        var docs = new List<BlockingDocumentSnapshot>
        {
            new("SERTIFIKAT", null, null),
        };
        Assert.Empty(DocumentRuleEvaluator.Evaluate(Today, docs));
    }

    [Fact]
    public async Task UseCase_Returns_Empty_On_Untrusted_Clock()
    {
        var repo = new StubRepo();
        var uc = new DocumentComplianceUseCase(repo, new FixedClock(T0, TimeTrustLevel.Untrusted));
        var findings = await uc.ReviewAsync(Tenant, Emp);
        Assert.Empty(findings);
    }

    [Fact]
    public async Task UseCase_Skips_Documents_Without_Expiry()
    {
        var doc = new EmployeeDocument(
            documentId: Guid.NewGuid(), tenantId: Tenant, employeeId: Emp,
            docType: "SERTIFIKAT", docNumber: null, fileRef: null,
            expiryDate: null, isBlocking: true,
            uploadedBy: null, createdAt: T0, updatedAt: T0);
        var repo = new StubRepo();
        repo.Blocking.Add(doc);
        var uc = new DocumentComplianceUseCase(repo, new FixedClock(T0));
        var findings = await uc.ReviewAsync(Tenant, Emp);
        Assert.Empty(findings);
    }

    private sealed class StubRepo : IEmployeeDocumentRepository
    {
        public List<EmployeeDocument> Blocking { get; } = new();
        public Task<EmployeeDocument?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default) =>
            Task.FromResult<EmployeeDocument?>(null);
        public Task<IReadOnlyList<EmployeeDocument>> ListForEmployeeAsync(Guid t, Guid emp, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<EmployeeDocument>>(Array.Empty<EmployeeDocument>());
        public Task<IReadOnlyList<EmployeeDocument>> ListBlockingForEmployeeAsync(Guid t, Guid emp, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<EmployeeDocument>>(Blocking);
        public Task<IReadOnlyList<EmployeeDocument>> ListExpiringAsync(Guid t, DateOnly asOf, int wd, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<EmployeeDocument>>(Array.Empty<EmployeeDocument>());
        public Task SaveAsync(EmployeeDocument doc, CancellationToken ct = default) => Task.CompletedTask;
    }
}
