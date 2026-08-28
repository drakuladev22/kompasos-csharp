using System;
using System.Collections.Generic;

namespace KompasOS.Core.Domain.FaceControl;

/// <summary>
/// <see cref="FaceDuplicatesUseCase"/>-in girişi — bir işçinin qeydiyyat vektoru.
/// <para>
/// Store istinadı iş yeri ilə hansı cütlərin qeydiyyata düşdüyünü göstərmək üçündür
/// (İki fərqli mağazadakı «eyni üz» daha çox şübhə doğurur).
/// </para>
/// </summary>
public sealed record FaceProfileSnapshot(
    Guid EmployeeId,
    Guid? StoreId,
    float[] Embedding);

/// <summary>
/// v2backlog Faza 6.2 — üz-embedding oxşarlığına əsaslanan ikinci qeydiyyat şübhəsi.
/// <para>
/// Kontekst konteyner: hədd (FACE_MATCH_TOLERANCE) və nəticə anı use case-ə ötürülür.
/// dedupe_key = cüt + gün (yalnız gün: hər gecə yeni sətir; yalnız cüt: HR bir dəfə bağlar
/// və üçüncü oxşar qeydiyyat susardı).
/// </para>
/// </summary>
public sealed record FaceDuplicateFinding(
    Guid LeftEmployeeId,
    Guid RightEmployeeId,
    Guid? StoreId,
    double Distance,
    double Tolerance,
    string DedupeKey,
    string DetailAz);
