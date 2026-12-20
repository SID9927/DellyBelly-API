using System.Security.Claims;

namespace DellyBelly.API.Authorization;

public static class Permissions
{
    public const string Claim = "db:permission";
    public const string Audit = "PermissionHistory.View";
    // Only these capabilities can be added to another account. Identity administration,
    // customer data, mailing, site settings and permanent deletion stay role-only.
    public static readonly string[] Catalogue =
    [
        "Products.View", "Products.Create", "Products.Edit",
        "Categories.View", "Categories.Create", "Categories.Edit",
        "Ingredients.View", "Ingredients.Create", "Ingredients.Edit"
    ];
    public static readonly string[] Operations =
    [
        "Gallery.View", "Gallery.Create", "Gallery.Publish", "FeedbackCategories.Create", "FeedbackCategories.Edit"
    ];
    public static readonly string[] All = [.. Catalogue, .. Operations, "Feedback.View", "Feedback.Approve", Audit];

    public static string[] Defaults(string role) => role switch
    {
        Access.Super => All,
        Access.Admin => [.. Catalogue, .. Operations, "Feedback.View", "Feedback.Approve"],
        Access.Manager => [.. Catalogue, "Feedback.View", "Feedback.Approve"],
        Access.Staff => ["Feedback.View"],
        _ => []
    };

    public static bool MayManage(string? actor, string target) =>
        ((actor is Access.Super or Access.Admin) && (target is Access.Staff or Access.Manager)) ||
        (actor == Access.Super && target == Access.Admin);

    public static string[] AllowedExtras(string target) => target switch
    {
        Access.Admin => [Audit],
        Access.Manager or Access.Staff => Defaults(Access.Admin).Except(Defaults(target)).ToArray(),
        _ => []
    };

    public static bool Valid(string role, string[] extras)
    {
        var effective = Defaults(role).Concat(extras).ToHashSet();
        return !extras.Except(AllowedExtras(role)).Any() &&
            effective.All(key => key.EndsWith(".View", StringComparison.Ordinal) ||
                !All.Contains(key.Split('.')[0] + ".View") || effective.Contains(key.Split('.')[0] + ".View"));
    }

    public static string[] Effective(this ClaimsPrincipal principal) =>
        principal.FindAll(Claim).Select(c => c.Value).Order().ToArray();
}
