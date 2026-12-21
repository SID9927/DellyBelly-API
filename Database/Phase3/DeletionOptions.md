# Deletion policy for separate review

| Option | Business and history | CMS impact | Database impact |
|---|---|---|---|
| Existing cascade | Removing a category can remove products, their images, wishlists and ingredient links. Removing a customer can remove reviews, addresses and favorites. Historical context is lost. | Current screens remain. A linked ingredient used elsewhere can block deletion. | Retain existing actions including NO ACTION for category images and ingredient references. The category service explicitly removes the loaded image. |
| Restrict | Preserves dependent records. Retirement may be blocked until dependencies are resolved. | Show dependency counts, return a conflict and offer reassignment. | Review each cascading FK for NO ACTION and dependent access indexes. Avoid automatic migration of existing data. |
| Soft deletion | Retains historical records but needs retention and privacy rules. | Archive, restore and visibility controls across public and CMS views. | Requires status or timestamps, consistent filters and a review of uniqueness and active sessions. |
| Reassign then delete | Keeps product and feedback history under a valid category. Changes reporting attribution. Never transfer customer ownership to another account. | Select target, preview impact and resolve conflicting ingredient names. | Lock source and target in fixed order and update related rows in one audited transaction. |

Recommendation for approval: restrict populated category deletion and permit explicit reassignment. Decide customer retention and anonymization independently. No deletion policy change is part of this release.
