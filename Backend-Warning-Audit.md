# Backend warning audit

Release builds of the integration project and its API dependencies from clean directories. The separate unit project contains no tests. Locations refer to QA before remediation.

| Revision | Compiler and analyzers | NuGet diagnostics including repeats | Build total |
|---|---:|---:|---:|
| Production 1ec8958 |70|126|196|
| Previous Phase 3 ad1077e |69|126|195|
| QA 6752b2f |69|126|195|
| Working branch |0|126|126|

Production also reported CS8625 at DellyBellyAPI/Controllers/ProductsController.cs line 148. Phase 3 removed that null assignment warning. Wishlist changes introduced no new diagnostics.

## QA source inventory

| File and line | Code | Cause | Potential impact | Correction |
|---|---|---|---|---|
| DellyBelly.Application/Services/CategoryService.cs:26 | CS8600 | Cache permits null on lookup | Null enumeration | Reload on null cache hit |
| DellyBelly.Application/Services/CategoryService.cs:49 | CS8714 | Nullable image FK used as key | Null key throws if filter changes | Project integer key after HasValue filter |
| DellyBelly.Application/Services/CategoryService.cs:71 | CS8603 | Cache permits null on return | Null enumeration | Reload on null cache hit |
| DellyBelly.Domain/Entities/ApiLog.cs:11 | CS8618 | Method - Required scalar not initialized | Null dereference or rejected database write | Require initializer |
| DellyBelly.Domain/Entities/ApiLog.cs:12 | CS8618 | Path - Required scalar not initialized | Null dereference or rejected database write | Require initializer |
| DellyBelly.Domain/Entities/Category.cs:10 | CS8618 | Name - Required scalar not initialized | Null dereference or rejected database write | Require initializer |
| DellyBelly.Domain/Entities/Category.cs:11 | CS8618 | Description - Required scalar not initialized | Null dereference or rejected database write | Require initializer |
| DellyBelly.Domain/Entities/Customer.cs:10 | CS8618 | FullName - Required scalar not initialized | Null dereference or rejected database write | Require initializer |
| DellyBelly.Domain/Entities/Customer.cs:11 | CS8618 | Email - Required scalar not initialized | Null dereference or rejected database write | Require initializer |
| DellyBelly.Domain/Entities/Customer.cs:12 | CS8618 | PhoneNumber - Required scalar not initialized | Null dereference or rejected database write | Require initializer |
| DellyBelly.Domain/Entities/Customer.cs:13 | CS8618 | Address - Required scalar not initialized | Null dereference or rejected database write | Require initializer |
| DellyBelly.Domain/Entities/Employee.cs:10 | CS8618 | FullName - Required scalar not initialized | Null dereference or rejected database write | Require initializer |
| DellyBelly.Domain/Entities/Employee.cs:11 | CS8618 | Email - Required scalar not initialized | Null dereference or rejected database write | Require initializer |
| DellyBelly.Domain/Entities/Employee.cs:13 | CS8618 | Role - Required scalar not initialized | Null dereference or rejected database write | Require initializer |
| DellyBelly.Domain/Entities/Feedback.cs:10 | CS8618 | Subject - Required scalar not initialized | Null dereference or rejected database write | Require initializer |
| DellyBelly.Domain/Entities/Feedback.cs:11 | CS8618 | Comment - Required scalar not initialized | Null dereference or rejected database write | Require initializer |
| DellyBelly.Domain/Entities/FeedbackCategory.cs:10 | CS8618 | Description - Required scalar not initialized | Null dereference or rejected database write | Require initializer |
| DellyBelly.Domain/Entities/FeedbackCategory.cs:9 | CS8618 | Name - Required scalar not initialized | Null dereference or rejected database write | Require initializer |
| DellyBelly.Domain/Entities/Gallery.cs:12 | CS8618 | FileName - Required scalar not initialized | Null dereference or rejected database write | Require initializer |
| DellyBelly.Domain/Entities/Gallery.cs:14 | CS8618 | Data - Partial metadata projection | Missing binary or metadata may be consumed as loaded | Allow partial read and retain required database column |
| DellyBelly.Domain/Entities/ImageEntity.cs:10 | CS8618 | FileName - Partial metadata projection | Missing binary or metadata may be consumed as loaded | Allow partial read and retain required database column |
| DellyBelly.Domain/Entities/ImageEntity.cs:12 | CS8618 | Data - Partial metadata projection | Missing binary or metadata may be consumed as loaded | Allow partial read and retain required database column |
| DellyBelly.Domain/Entities/ImageEntity.cs:16 | CS8618 | Source - Partial metadata projection | Missing binary or metadata may be consumed as loaded | Allow partial read and retain required database column |
| DellyBelly.Domain/Entities/Ingredient.cs:16 | CS8618 | Name - Required scalar not initialized | Null dereference or rejected database write | Require initializer |
| DellyBelly.Domain/Entities/Ingredient.cs:33 | CS8618 | Category - Unloaded navigation | Dereference without loading can throw | Nullable navigation and guarded reads |
| DellyBelly.Domain/Entities/Product.cs:10 | CS8618 | Name - Required scalar not initialized | Null dereference or rejected database write | Require initializer |
| DellyBelly.Domain/Entities/Product.cs:11 | CS8618 | Description - Required scalar not initialized | Null dereference or rejected database write | Require initializer |
| DellyBelly.Domain/Entities/Product.cs:19 | CS8618 | Category - Unloaded navigation | Dereference without loading can throw | Nullable navigation and guarded reads |
| DellyBelly.Domain/Entities/ProductIngredient.cs:11 | CS8618 | Product - Unloaded navigation | Dereference without loading can throw | Nullable navigation and guarded reads |
| DellyBelly.Domain/Entities/ProductIngredient.cs:14 | CS8618 | Ingredient - Unloaded navigation | Dereference without loading can throw | Nullable navigation and guarded reads |
| DellyBelly.Domain/Entities/Wishlist.cs:13 | CS8618 | User - Unloaded navigation | Dereference without loading can throw | Nullable navigation and guarded reads |
| DellyBelly.Domain/Entities/Wishlist.cs:18 | CS8618 | Product - Unloaded navigation | Dereference without loading can throw | Nullable navigation and guarded reads |
| DellyBelly.IntegrationTests/Program.cs:236 | ASP0000 | Manual second service provider | Duplicate singletons and lifetime ambiguity in tests | Independent disposable test host |
| DellyBelly.IntegrationTests/Program.cs:49 | CS0436 | Two generated Program types | Ambiguous OTP subprocess assembly | Use test assembly marker |
| DellyBelly.Shared/Helpers/PasswordHelper.cs:15 | CS8625 | Null hasher context | Hasher implementation could reject null | Stable object context with unchanged hash format |
| DellyBelly.Shared/Helpers/PasswordHelper.cs:21 | CS8625 | Null hasher context | Hasher implementation could reject null | Stable object context with unchanged hash format |
| DellyBellyAPI/Controllers/ContactController.cs:54 | CS8604 | Optional phone | Already formatted with fallback | Accept nullable phone |
| DellyBellyAPI/Controllers/ContactController.cs:56 | CS8604 | Missing configured recipient | Notification failure | Skip absent admin recipient and continue receipt |
| DellyBellyAPI/Controllers/IngredientsController.cs:114 | CS8625 | FK update clears navigation | Consumers can dereference unloaded relation | Nullable navigation |
| DellyBellyAPI/DTOs/ContactReplyDto.cs:5 | CS8618 | RecipientName - Uninitialized request field | Missing input can reach non-MVC callers as null | Retain MVC required and empty-string validation explicitly |
| DellyBellyAPI/DTOs/ContactReplyDto.cs:6 | CS8618 | Email - Uninitialized request field | Missing input can reach non-MVC callers as null | Retain MVC required and empty-string validation explicitly |
| DellyBellyAPI/DTOs/ContactReplyDto.cs:7 | CS8618 | Subject - Uninitialized request field | Missing input can reach non-MVC callers as null | Retain MVC required and empty-string validation explicitly |
| DellyBellyAPI/DTOs/ContactReplyDto.cs:8 | CS8618 | Message - Uninitialized request field | Missing input can reach non-MVC callers as null | Retain MVC required and empty-string validation explicitly |
| DellyBellyAPI/DTOs/CreateCategoryDto.cs:12 | CS8618 | Description - Uninitialized request field | Missing input can reach non-MVC callers as null | Retain MVC required and empty-string validation explicitly |
| DellyBellyAPI/DTOs/CreateCategoryDto.cs:9 | CS8618 | Name - Uninitialized request field | Missing input can reach non-MVC callers as null | Retain MVC required and empty-string validation explicitly |
| DellyBellyAPI/DTOs/CreateGalleryDto.cs:12 | CS8618 | Description - Uninitialized request field | Missing input can reach non-MVC callers as null | Retain MVC required and empty-string validation explicitly |
| DellyBellyAPI/DTOs/CreateGalleryDto.cs:9 | CS8618 | Name - Uninitialized request field | Missing input can reach non-MVC callers as null | Retain MVC required and empty-string validation explicitly |
| DellyBellyAPI/DTOs/CreateIngredientDto.cs:9 | CS8618 | Name - Uninitialized request field | Missing input can reach non-MVC callers as null | Retain MVC required and empty-string validation explicitly |
| DellyBellyAPI/DTOs/CreateProductDto.cs:10 | CS8618 | Name - Uninitialized request field | Missing input can reach non-MVC callers as null | Retain MVC required and empty-string validation explicitly |
| DellyBellyAPI/DTOs/CreateProductDto.cs:13 | CS8618 | Description - Uninitialized request field | Missing input can reach non-MVC callers as null | Retain MVC required and empty-string validation explicitly |
| DellyBellyAPI/DTOs/EmployeeDto.cs:6 | CS8618 | FullName - Uninitialized response field | Incomplete response | Require initializer |
| DellyBellyAPI/DTOs/EmployeeDto.cs:7 | CS8618 | Email - Uninitialized response field | Incomplete response | Require initializer |
| DellyBellyAPI/DTOs/EmployeeDto.cs:8 | CS8618 | Role - Uninitialized response field | Incomplete response | Require initializer |
| DellyBellyAPI/DTOs/FeedbackDtos.cs:12 | CS8618 | Subject - Uninitialized request field | Missing input can reach non-MVC callers as null | Retain MVC required and empty-string validation explicitly |
| DellyBellyAPI/DTOs/FeedbackDtos.cs:15 | CS8618 | Comment - Uninitialized request field | Missing input can reach non-MVC callers as null | Retain MVC required and empty-string validation explicitly |
| DellyBellyAPI/DTOs/FeedbackDtos.cs:25 | CS8618 | Name - Uninitialized request field | Missing input can reach non-MVC callers as null | Retain MVC required and empty-string validation explicitly |
| DellyBellyAPI/DTOs/FeedbackDtos.cs:28 | CS8618 | Description - Uninitialized request field | Missing input can reach non-MVC callers as null | Retain MVC required and empty-string validation explicitly |
| DellyBellyAPI/DTOs/SiteSettingsDto.cs:10 | CS8618 | Address - Uninitialized request field | Missing input can reach non-MVC callers as null | Retain MVC required and empty-string validation explicitly |
| DellyBellyAPI/DTOs/SiteSettingsDto.cs:13 | CS8618 | SwiggyUrl - Uninitialized request field | Missing input can reach non-MVC callers as null | Retain MVC required and empty-string validation explicitly |
| DellyBellyAPI/DTOs/SiteSettingsDto.cs:14 | CS8618 | ZomatoUrl - Uninitialized request field | Missing input can reach non-MVC callers as null | Retain MVC required and empty-string validation explicitly |
| DellyBellyAPI/DTOs/SiteSettingsDto.cs:15 | CS8618 | MagicPinUrl - Uninitialized request field | Missing input can reach non-MVC callers as null | Retain MVC required and empty-string validation explicitly |
| DellyBellyAPI/DTOs/SiteSettingsDto.cs:17 | CS8618 | BusinessHoursJson - Uninitialized request field | Missing input can reach non-MVC callers as null | Retain MVC required and empty-string validation explicitly |
| DellyBellyAPI/DTOs/SiteSettingsDto.cs:20 | CS8618 | AnnouncementText - Uninitialized request field | Missing input can reach non-MVC callers as null | Retain MVC required and empty-string validation explicitly |
| DellyBellyAPI/DTOs/SiteSettingsDto.cs:21 | CS8618 | AnnouncementVisibility - Uninitialized request field | Missing input can reach non-MVC callers as null | Retain MVC required and empty-string validation explicitly |
| DellyBellyAPI/DTOs/SiteSettingsDto.cs:5 | CS8618 | StoreName - Uninitialized request field | Missing input can reach non-MVC callers as null | Retain MVC required and empty-string validation explicitly |
| DellyBellyAPI/DTOs/SiteSettingsDto.cs:6 | CS8618 | Tagline - Uninitialized request field | Missing input can reach non-MVC callers as null | Retain MVC required and empty-string validation explicitly |
| DellyBellyAPI/DTOs/SiteSettingsDto.cs:7 | CS8618 | Email - Uninitialized request field | Missing input can reach non-MVC callers as null | Retain MVC required and empty-string validation explicitly |
| DellyBellyAPI/DTOs/SiteSettingsDto.cs:8 | CS8618 | Phone - Uninitialized request field | Missing input can reach non-MVC callers as null | Retain MVC required and empty-string validation explicitly |
| DellyBellyAPI/DTOs/SiteSettingsDto.cs:9 | CS8618 | WhatsApp - Uninitialized request field | Missing input can reach non-MVC callers as null | Retain MVC required and empty-string validation explicitly |

## Restore findings

NuGet reported the following package-version and advisory combinations across multiple projects and build stages. Severity is from the local restore. Applicability has not been assessed. Plan targeted dependency updates with compatibility tests before release.

| Code | Dependency | Severity | Advisory |
|---|---|---|---|
| NU1902 | Microsoft.AspNetCore.WebUtilities 2.3.0 | moderate | [GHSA-6527-9fp8-r4x6](https://github.com/advisories/GHSA-6527-9fp8-r4x6) |
| NU1902 | SixLabors.ImageSharp 3.1.12 | moderate | [GHSA-gwg2-r3hj-4w44](https://github.com/advisories/GHSA-gwg2-r3hj-4w44) |
| NU1902 | SixLabors.ImageSharp 3.1.12 | moderate | [GHSA-wmxv-xphr-5c9g](https://github.com/advisories/GHSA-wmxv-xphr-5c9g) |
| NU1902 | System.Security.Cryptography.Pkcs 8.0.1 | moderate | [GHSA-2fmv-rv2c-59x7](https://github.com/advisories/GHSA-2fmv-rv2c-59x7) |
| NU1902 | System.Security.Cryptography.Pkcs 9.0.4 | moderate | [GHSA-2fmv-rv2c-59x7](https://github.com/advisories/GHSA-2fmv-rv2c-59x7) |
| NU1903 | AutoMapper 15.1.0 | high | [GHSA-6vhm-j9h7-f9gh](https://github.com/advisories/GHSA-6vhm-j9h7-f9gh) |
| NU1903 | AutoMapper 15.1.0 | high | [GHSA-gpwp-5797-mjff](https://github.com/advisories/GHSA-gpwp-5797-mjff) |
| NU1903 | AutoMapper 15.1.0 | high | [GHSA-rvv3-g6hj-g44x](https://github.com/advisories/GHSA-rvv3-g6hj-g44x) |
| NU1903 | Microsoft.Extensions.Identity.Core 2.3.0 | high | [GHSA-fq9x-gv3c-8fxr](https://github.com/advisories/GHSA-fq9x-gv3c-8fxr) |
| NU1903 | Microsoft.OpenApi 2.3.0 | high | [GHSA-v5pm-xwqc-g5wc](https://github.com/advisories/GHSA-v5pm-xwqc-g5wc) |
| NU1903 | SixLabors.ImageSharp 3.1.12 | high | [GHSA-j3p4-wp97-rph4](https://github.com/advisories/GHSA-j3p4-wp97-rph4) |
| NU1903 | SixLabors.ImageSharp 3.1.12 | high | [GHSA-j9gm-c75j-xc9q](https://github.com/advisories/GHSA-j9gm-c75j-xc9q) |
| NU1903 | SixLabors.ImageSharp 3.1.12 | high | [GHSA-jjfr-hcj7-qf5w](https://github.com/advisories/GHSA-jjfr-hcj7-qf5w) |
| NU1903 | SixLabors.ImageSharp 3.1.12 | high | [GHSA-v76p-62qx-wwq2](https://github.com/advisories/GHSA-v76p-62qx-wwq2) |
| NU1903 | System.Security.Cryptography.Pkcs 8.0.1 | high | [GHSA-846f-f764-76mx](https://github.com/advisories/GHSA-846f-f764-76mx) |
| NU1903 | System.Security.Cryptography.Pkcs 9.0.4 | high | [GHSA-846f-f764-76mx](https://github.com/advisories/GHSA-846f-f764-76mx) |
| NU1903 | System.Security.Cryptography.Xml 8.0.2 | high | [GHSA-23rf-6693-g89p](https://github.com/advisories/GHSA-23rf-6693-g89p) |
| NU1903 | System.Security.Cryptography.Xml 8.0.2 | high | [GHSA-37gx-xxp4-5rgx](https://github.com/advisories/GHSA-37gx-xxp4-5rgx) |
| NU1903 | System.Security.Cryptography.Xml 8.0.2 | high | [GHSA-6588-8gv4-xfgh](https://github.com/advisories/GHSA-6588-8gv4-xfgh) |
| NU1903 | System.Security.Cryptography.Xml 8.0.2 | high | [GHSA-7hqp-7c5m-4vq6](https://github.com/advisories/GHSA-7hqp-7c5m-4vq6) |
| NU1903 | System.Security.Cryptography.Xml 8.0.2 | high | [GHSA-8q5v-6pqq-x66h](https://github.com/advisories/GHSA-8q5v-6pqq-x66h) |
| NU1903 | System.Security.Cryptography.Xml 8.0.2 | high | [GHSA-c399-9853-6jmj](https://github.com/advisories/GHSA-c399-9853-6jmj) |
| NU1903 | System.Security.Cryptography.Xml 8.0.2 | high | [GHSA-cvvh-rhrc-wg4q](https://github.com/advisories/GHSA-cvvh-rhrc-wg4q) |
| NU1903 | System.Security.Cryptography.Xml 8.0.2 | high | [GHSA-g8r8-53c2-pm3f](https://github.com/advisories/GHSA-g8r8-53c2-pm3f) |
| NU1903 | System.Security.Cryptography.Xml 8.0.2 | high | [GHSA-mmjf-rqrv-855v](https://github.com/advisories/GHSA-mmjf-rqrv-855v) |
| NU1903 | System.Security.Cryptography.Xml 8.0.2 | high | [GHSA-r955-8q5j-3h83](https://github.com/advisories/GHSA-r955-8q5j-3h83) |
| NU1903 | System.Security.Cryptography.Xml 8.0.2 | high | [GHSA-vrv5-2jg9-4mmr](https://github.com/advisories/GHSA-vrv5-2jg9-4mmr) |
| NU1903 | System.Security.Cryptography.Xml 8.0.2 | high | [GHSA-w3x6-4m5h-cxqf](https://github.com/advisories/GHSA-w3x6-4m5h-cxqf) |
| NU1903 | System.Security.Cryptography.Xml 9.0.0 | high | [GHSA-23rf-6693-g89p](https://github.com/advisories/GHSA-23rf-6693-g89p) |
| NU1903 | System.Security.Cryptography.Xml 9.0.0 | high | [GHSA-37gx-xxp4-5rgx](https://github.com/advisories/GHSA-37gx-xxp4-5rgx) |
| NU1903 | System.Security.Cryptography.Xml 9.0.0 | high | [GHSA-6588-8gv4-xfgh](https://github.com/advisories/GHSA-6588-8gv4-xfgh) |
| NU1903 | System.Security.Cryptography.Xml 9.0.0 | high | [GHSA-7hqp-7c5m-4vq6](https://github.com/advisories/GHSA-7hqp-7c5m-4vq6) |
| NU1903 | System.Security.Cryptography.Xml 9.0.0 | high | [GHSA-8q5v-6pqq-x66h](https://github.com/advisories/GHSA-8q5v-6pqq-x66h) |
| NU1903 | System.Security.Cryptography.Xml 9.0.0 | high | [GHSA-c399-9853-6jmj](https://github.com/advisories/GHSA-c399-9853-6jmj) |
| NU1903 | System.Security.Cryptography.Xml 9.0.0 | high | [GHSA-cvvh-rhrc-wg4q](https://github.com/advisories/GHSA-cvvh-rhrc-wg4q) |
| NU1903 | System.Security.Cryptography.Xml 9.0.0 | high | [GHSA-g8r8-53c2-pm3f](https://github.com/advisories/GHSA-g8r8-53c2-pm3f) |
| NU1903 | System.Security.Cryptography.Xml 9.0.0 | high | [GHSA-mmjf-rqrv-855v](https://github.com/advisories/GHSA-mmjf-rqrv-855v) |
| NU1903 | System.Security.Cryptography.Xml 9.0.0 | high | [GHSA-r955-8q5j-3h83](https://github.com/advisories/GHSA-r955-8q5j-3h83) |
| NU1903 | System.Security.Cryptography.Xml 9.0.0 | high | [GHSA-w3x6-4m5h-cxqf](https://github.com/advisories/GHSA-w3x6-4m5h-cxqf) |
