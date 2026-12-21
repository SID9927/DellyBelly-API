# NuGet remediation on feature/backend-warning-remediation

Baseline 6752b2f plus uncommitted source warning fixes. The seven projects were scanned with transitive packages included. All 26 original IDs matched the GitHub Advisory Database and were active at review. Repeat diagnostics fell from 126 to 42. Source warnings and errors stayed at zero.

## Dependency paths and exposure

| Baseline | Local change | Application exposure |
|---|---|---|
| Application AutoMapper 15.1.0 and API DI extension 12.0.0 | Removed both direct references | Present in baseline runtime manifest. No registrations, profiles or calls. EmployeeMapper is handwritten. |
| Shared ASP.NET Identity 2.3.1 | Replaced with Microsoft.Extensions.Identity.Core 2.3.15, previously transitive 2.3.0 | PasswordHasher only. Drops legacy Http / WebUtilities 2.3.0 and DataProtection / XML 8.0.2 / Pkcs 8.0.1. API uses shared framework assemblies. No Identity lookup normalizer call found. |
| Infrastructure EF SQL Server to SqlClient 6.1.1 | Pin SqlClient 6.1.8 bringing Pkcs 9.0.4 to 9.0.21 | Runtime database driver. No direct application PKCS message parsing found. |
| EF tooling to MSBuild / Roslyn to Cryptography.Xml 9.0.0 | Private reference 9.0.21 | Tooling dependency. No application SignedXml calls found. |
| API Microsoft.AspNetCore.OpenApi 10.0.0 and Swashbuckle 10.0.1 to Microsoft.OpenApi 2.3.0 | Removed unused ASP.NET OpenAPI generator. Retained Swashbuckle and pinned Microsoft.OpenApi 2.7.5 | Runtime assembly. Swagger middleware in Development only. No untrusted schema ingestion found. |
| Shared ImageSharp 3.1.12 and ImageSharp.Web 3.2.0 | Removed unused Web middleware. Core remains 3.1.12 | Runtime upload decoding in product, category, gallery, hero and image handlers. TIFF and ICC parsing are relevant. TIFF encoding and histogram equalization are not called. |

The API runtime manifest delegates Identity.Core, XML and Pkcs to ASP.NET Core. Local 10.0.12 contains those assemblies. Package scan results exclude shared runtime servicing. Verify 10.0.16 or later serviced 10.0.x before release. Hosted versions unknown.

## Official records and first patched versions

Versions refer to the original package line. Status describes the NuGet graph only.

| Advisory | Package | Severity | First patch | Graph |
|---|---|---|---|---|
| [GHSA-23rf-6693-g89p](https://github.com/advisories/GHSA-23rf-6693-g89p) | System.Security.Cryptography.Xml | high | 8.0.4, 9.0.18 | Cleared |
| [GHSA-2fmv-rv2c-59x7](https://github.com/advisories/GHSA-2fmv-rv2c-59x7) | System.Security.Cryptography.Pkcs | medium | 8.0.2, 9.0.21 | Cleared |
| [GHSA-37gx-xxp4-5rgx](https://github.com/advisories/GHSA-37gx-xxp4-5rgx) | System.Security.Cryptography.Xml | high | 8.0.3, 9.0.15 | Cleared |
| [GHSA-6527-9fp8-r4x6](https://github.com/advisories/GHSA-6527-9fp8-r4x6) | Microsoft.AspNetCore.WebUtilities | medium | 2.3.14 | Cleared |
| [GHSA-6588-8gv4-xfgh](https://github.com/advisories/GHSA-6588-8gv4-xfgh) | System.Security.Cryptography.Xml | high | 8.0.3, 9.0.15 | Cleared |
| [GHSA-6vhm-j9h7-f9gh](https://github.com/advisories/GHSA-6vhm-j9h7-f9gh) | AutoMapper | high | 15.1.4 | Cleared |
| [GHSA-7hqp-7c5m-4vq6](https://github.com/advisories/GHSA-7hqp-7c5m-4vq6) | System.Security.Cryptography.Xml | high | 8.0.5, 9.0.21 | Cleared |
| [GHSA-846f-f764-76mx](https://github.com/advisories/GHSA-846f-f764-76mx) | System.Security.Cryptography.Pkcs | high | 8.0.2, 9.0.21 | Cleared |
| [GHSA-8q5v-6pqq-x66h](https://github.com/advisories/GHSA-8q5v-6pqq-x66h) | System.Security.Cryptography.Xml | high | 8.0.4, 9.0.18 | Cleared |
| [GHSA-c399-9853-6jmj](https://github.com/advisories/GHSA-c399-9853-6jmj) | System.Security.Cryptography.Xml | high | 8.0.5, 9.0.21 | Cleared |
| [GHSA-cvvh-rhrc-wg4q](https://github.com/advisories/GHSA-cvvh-rhrc-wg4q) | System.Security.Cryptography.Xml | high | 8.0.4, 9.0.18 | Cleared |
| [GHSA-fq9x-gv3c-8fxr](https://github.com/advisories/GHSA-fq9x-gv3c-8fxr) | Microsoft.Extensions.Identity.Core | high | 2.3.15 | Cleared |
| [GHSA-g8r8-53c2-pm3f](https://github.com/advisories/GHSA-g8r8-53c2-pm3f) | System.Security.Cryptography.Xml | high | 8.0.4, 9.0.18 | Cleared |
| [GHSA-gpwp-5797-mjff](https://github.com/advisories/GHSA-gpwp-5797-mjff) | AutoMapper | high | 15.1.4 | Cleared |
| [GHSA-gwg2-r3hj-4w44](https://github.com/advisories/GHSA-gwg2-r3hj-4w44) | SixLabors.ImageSharp | medium | 3.2.0 | Open |
| [GHSA-j3p4-wp97-rph4](https://github.com/advisories/GHSA-j3p4-wp97-rph4) | SixLabors.ImageSharp | high | 3.2.0 | Open |
| [GHSA-j9gm-c75j-xc9q](https://github.com/advisories/GHSA-j9gm-c75j-xc9q) | SixLabors.ImageSharp | high | 3.2.0 | Open |
| [GHSA-jjfr-hcj7-qf5w](https://github.com/advisories/GHSA-jjfr-hcj7-qf5w) | SixLabors.ImageSharp | high | 3.2.0 | Open |
| [GHSA-mmjf-rqrv-855v](https://github.com/advisories/GHSA-mmjf-rqrv-855v) | System.Security.Cryptography.Xml | high | 8.0.4, 9.0.18 | Cleared |
| [GHSA-r955-8q5j-3h83](https://github.com/advisories/GHSA-r955-8q5j-3h83) | System.Security.Cryptography.Xml | high | 8.0.5, 9.0.21 | Cleared |
| [GHSA-rvv3-g6hj-g44x](https://github.com/advisories/GHSA-rvv3-g6hj-g44x) | AutoMapper | high | 15.1.1 | Cleared |
| [GHSA-v5pm-xwqc-g5wc](https://github.com/advisories/GHSA-v5pm-xwqc-g5wc) | Microsoft.OpenApi | high | 2.7.5 | Cleared |
| [GHSA-v76p-62qx-wwq2](https://github.com/advisories/GHSA-v76p-62qx-wwq2) | SixLabors.ImageSharp | high | 3.2.0 | Open |
| [GHSA-vrv5-2jg9-4mmr](https://github.com/advisories/GHSA-vrv5-2jg9-4mmr) | System.Security.Cryptography.Xml | high | 8.0.5 | Cleared |
| [GHSA-w3x6-4m5h-cxqf](https://github.com/advisories/GHSA-w3x6-4m5h-cxqf) | System.Security.Cryptography.Xml | high | 8.0.3, 9.0.15 | Cleared |
| [GHSA-wmxv-xphr-5c9g](https://github.com/advisories/GHSA-wmxv-xphr-5c9g) | SixLabors.ImageSharp | medium | 3.2.0 | Open |

## Release gate

[ImageSharp licensing](https://docs.sixlabors.com/articles/imagesharp/) requires a build key starting at 3.2.0. A disposable 3.2.0 trial failed license validation. No key or CI changes were made. Google and mail tests used test doubles.

For rollback, reverse only the four project-file dependency edits above and the ImageRegression test and invocation. Preserve the previous warning fixes. Restore and rebuild Release. This reintroduces the baseline findings. No database rollback is involved.
