using System;
using KompasOS.Core.Domain.Security;

namespace KompasOS.Core.Domain.Erp;

/// <summary>SPEC bölmə 7 — 1C bağlantı tipi (Strategy Pattern seçicisi).</summary>
public enum ErpConnectorType
{
    /// <summary>1C HTTP servisi (`http.svc`).</summary>
    Http = 0,
    /// <summary>Windows COM (Excel/1C COM avtomatlaşdırması). YALNIZ Windows-da.</summary>
    Com = 1,
    /// <summary>Fayl mübadiləsi (qovluq-əsaslı, batch).</summary>
    FileExchange = 2,
}

public enum ErpServerStatus
{
    Draft = 0,
    Active = 1,
    Disabled = 2,
}

/// <summary>
/// SPEC bölmə 7 (`erp_connection.py` köçürməsi) — 1C server aqreqatı.
/// <para>
/// <b>DOMAIN AQREQATI YALNIZ KONFIQURASİYADIR:</b> endpoint (host/port), credentials handle,
/// connector tipi. Real bağlantı testi və sinxronizasiya <see cref="ErpConnectorType"/>-a
/// görə seçilən Infrastructure Strategy-si tərəfindən icra olunur (`IOneCConnector`).
/// </para>
/// <para>
/// <b>Aktivləşdirmə qapısı tipə görə fərqlidir (`_assert_activatable` güzgüsü):</b>
/// HTTP/COM üçün <c>infobase</c> məcburi, FILE_EXCHANGE üçün mübadilə qovluğu (<c>host</c>).
/// </para>
/// </summary>
public sealed class ErpServer : AggregateRoot
{
    private ErpServer(
        Guid id, Guid tenantId, string serverName, ErpConnectorType connectorType,
        string host, int port, string infobase, string username, SecretHandle password,
        int syncIntervalSeconds, ErpServerStatus status,
        DateTimeOffset createdAtUtc, Guid createdBy)
    {
        Id = id;
        TenantId = tenantId;
        ServerName = serverName;
        ConnectorType = connectorType;
        Host = host;
        Port = port;
        Infobase = infobase;
        Username = username;
        Password = password;
        SyncIntervalSeconds = syncIntervalSeconds;
        Status = status;
        CreatedAtUtc = createdAtUtc;
        CreatedBy = createdBy;
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public string ServerName { get; private set; }
    public ErpConnectorType ConnectorType { get; private set; }
    public string Host { get; private set; }
    public int Port { get; private set; }
    public string Infobase { get; private set; }
    public string Username { get; private set; }
    /// <summary>Şifrə plain-text saxlanmır — <see cref="SecretHandle"/> maskadır.</summary>
    public SecretHandle Password { get; private set; }
    public int SyncIntervalSeconds { get; private set; }
    public ErpServerStatus Status { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; }
    public Guid CreatedBy { get; }

    public bool HasVerifiedConfig => Status != ErpServerStatus.Draft;

    public static ErpServer Create(
        Guid id, Guid tenantId, string serverName, ErpConnectorType type,
        string host, int port, string infobase, string username, SecretHandle password,
        int syncIntervalSeconds, Guid createdBy, DateTimeOffset createdAtUtc)
    {
        RequireUtc(createdAtUtc, nameof(createdAtUtc));
        if (string.IsNullOrWhiteSpace(serverName))
            throw new InvalidOperationException("Server adı boş ola bilməz.");
        if (syncIntervalSeconds <= 0)
            throw new ArgumentOutOfRangeException(nameof(syncIntervalSeconds),
                "Sinxronizasiya dövrü müsbət saniyə olmalıdır.");

        var server = new ErpServer(id, tenantId, serverName.Trim(), type,
            host?.Trim() ?? string.Empty, port, infobase?.Trim() ?? string.Empty,
            username?.Trim() ?? string.Empty, password ?? SecretHandle.None,
            syncIntervalSeconds, ErpServerStatus.Draft, createdAtUtc, createdBy);
        server.RecordEvent(new ErpServerAddedEvent(id, tenantId, type, host ?? string.Empty, createdBy, createdAtUtc));
        return server;
    }

    /// <summary>Konfiqurasiyanı əvəz edir. Aktivləşdirmə üçün ayrıca <see cref="Activate"/>.</summary>
    public void ReplaceConfig(
        string serverName, ErpConnectorType type, string host, int port,
        string infobase, string username, SecretHandle password,
        int syncIntervalSeconds, Guid actorId, DateTimeOffset atUtc)
    {
        RequireUtc(atUtc, nameof(atUtc));
        if (string.IsNullOrWhiteSpace(serverName))
            throw new InvalidOperationException("Server adı boş ola bilməz.");
        if (syncIntervalSeconds <= 0)
            throw new ArgumentOutOfRangeException(nameof(syncIntervalSeconds));

        ServerName = serverName.Trim();
        ConnectorType = type;
        Host = host?.Trim() ?? string.Empty;
        Port = port;
        Infobase = infobase?.Trim() ?? string.Empty;
        Username = username?.Trim() ?? string.Empty;
        Password = password ?? Password;
        SyncIntervalSeconds = syncIntervalSeconds;
        // Konfiqurasiya dəyişdi → Draft-a qayıdır (yenidən test tələb olunur).
        if (Status == ErpServerStatus.Active) Status = ErpServerStatus.Draft;

        RecordEvent(new ErpServerConfigChangedEvent(Id, TenantId, actorId, atUtc));
    }

    /// <summary>Tipə görə minimum konfiqurasiyanı yoxlayır və aktivləşdirir.</summary>
    public void Activate(Guid actorId, DateTimeOffset atUtc)
    {
        RequireUtc(atUtc, nameof(atUtc));
        AssertActivatable();
        if (Status == ErpServerStatus.Active) return;
        Status = ErpServerStatus.Active;
        RecordEvent(new ErpServerStatusChangedEvent(Id, TenantId, ErpServerStatus.Active, actorId, atUtc));
    }

    public void Disable(Guid actorId, DateTimeOffset atUtc)
    {
        RequireUtc(atUtc, nameof(atUtc));
        if (Status == ErpServerStatus.Disabled) return;
        Status = ErpServerStatus.Disabled;
        RecordEvent(new ErpServerStatusChangedEvent(Id, TenantId, ErpServerStatus.Disabled, actorId, atUtc));
    }

    private void AssertActivatable()
    {
        // TİPƏ GÖRƏ QAPI (1c.md, `_assert_activatable` güzgüsü):
        //   HTTP/COM → `infobase` MƏCBURİ
        //   FILE_EXCHANGE → `host` (mübadilə qovluğu) MƏCBURİ
        // Fayl mübadiləsində `infobase` mənasızdır — 1C bazası ilə birbaşa əlaqə yoxdur.
        if (ConnectorType == ErpConnectorType.FileExchange)
        {
            if (string.IsNullOrWhiteSpace(Host))
                throw new InvalidOperationException(
                    "FILE_EXCHANGE serveri aktivləşdirilmək üçün mübadilə qovluğu (host) boş ola bilməz.");
        }
        else
        {
            if (string.IsNullOrWhiteSpace(Infobase))
                throw new InvalidOperationException(
                    "HTTP/COM serveri aktivləşdirilmək üçün baza adı (infobase) boş ola bilməz.");
        }
    }

    public static ErpServer Hydrate(
        Guid id, Guid tenantId, string serverName, ErpConnectorType type,
        string host, int port, string infobase, string username, SecretHandle password,
        int syncIntervalSeconds, ErpServerStatus status,
        DateTimeOffset createdAtUtc, Guid createdBy)
        => new(id, tenantId, serverName, type, host, port, infobase, username, password,
               syncIntervalSeconds, status, createdAtUtc, createdBy);

    private static void RequireUtc(DateTimeOffset moment, string field)
    {
        if (moment.Offset != TimeSpan.Zero)
            throw new ArgumentException($"«{field}» UTC olmalıdır.", field);
    }
}

public sealed record ErpServerAddedEvent(
    Guid ServerId, Guid TenantId, ErpConnectorType ConnectorType, string Host,
    Guid CreatedBy, DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record ErpServerConfigChangedEvent(
    Guid ServerId, Guid TenantId, Guid ActorId, DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record ErpServerStatusChangedEvent(
    Guid ServerId, Guid TenantId, ErpServerStatus NewStatus, Guid ActorId, DateTimeOffset OccurredAt) : IDomainEvent;
