---
name: Bug hesabatı
about: KompasOS-də görünən xəta / crash / gözlənilməz davranış üçün
title: "[BUG] "
labels: bug, triage
assignees: ''
---

## Xülasə
<!-- 1-2 cümlə: nə baş verdi, nə gözlənilirdi. Ekran görüntüsü yoxdursa "yoxdur" yaz. -->

## Ətraf mühit
| Sahə | Dəyər |
|---|---|
| KompasOS versiyası | (məsələn `v1.2.3` — Ayarlar → About-dan götür) |
| Windows build | (məsələn Windows 11 Pro 10.0.26200) |
| .NET runtime | (self-contained-dirsə "self-contained" yaz; əks halda `dotnet --info` çıxışı) |
| Tenant / mağaza | (tenant id + mağaza kodu; PII deyilsə tam ad) |
| Rol | (Satıcı / Kassir / Store Manager / HR / Root / Vendor) |
| İnternet | (online / offline / aralıq) |

## Reprodüksiya addımları
1.
2.
3.

**Gözlənilən nəticə:**

**Faktiki nəticə:**

## Loqlar
<!--
Loq yolu: %PROGRAMDATA%\KompasOS\Logs\kompasos-.log
Fayldan son 50 sətri yapışdır. Şəxsi məlumat varsa (ad, TIN, sifariş nömrəsi) kimlik gizlət.
-->

```
<!-- log parçası -->
```

## Tezlik
- [ ] Hər dəfə təkrarlanır
- [ ] Bəzən (%)
- [ ] Yalnız bir dəfə baş verib

## Blast radius
- [ ] Yalnız bir istifadəçi görür
- [ ] Bir mağaza / cihaz
- [ ] Bütün tenant
- [ ] Bir neçə tenant (vendor səviyyəli)

## Data itkisi riski?
- [ ] Yox
- [ ] Bəli — ətraflı təsvir et (leave_request, fine, audit_log toxunub?)

## Əlavə qeyd
<!-- Workaround-un varsa, related PR / issue linkləri, screenshot -->
