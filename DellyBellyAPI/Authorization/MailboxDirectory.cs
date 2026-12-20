namespace DellyBelly.API.Authorization;

public static class MailboxDirectory
{
    public static string Validate(string? setting, string contentRoot, string? webRoot)
    {
        if (string.IsNullOrWhiteSpace(setting) ||
            (!Path.IsPathFullyQualified(setting) && setting != Path.Combine("..", "Mailbox") && setting != "../Mailbox"))
            throw new InvalidOperationException("Use ../Mailbox or an absolute private mailbox directory.");

        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(setting, contentRoot));
        var keys = Path.Combine(root, "keys");
        foreach (var path in new[] { root, keys })
        {
            if (Inside(path, contentRoot) || (webRoot != null && Inside(path, webRoot)))
                throw new InvalidOperationException("Mailbox storage must be outside the deployed site.");
        }
        if (!Directory.Exists(root))
            throw new InvalidOperationException("The configured mailbox directory must already exist.");

        // Reject links and junctions that could redirect private files into the site.
        for (DirectoryInfo? dir = new(root); dir != null; dir = dir.Parent)
            RejectLink(dir);
        RejectLink(Directory.CreateDirectory(keys));
        Probe(root);
        Probe(keys);
        return root;
    }

    private static bool Inside(string path, string parent)
    {
        var relative = Path.GetRelativePath(parent, path);
        return !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static void RejectLink(DirectoryInfo directory)
    {
        if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("Mailbox storage cannot use symbolic links or junctions.");
    }

    private static void Probe(string directory)
    {
        var path = Path.Combine(directory, Path.GetRandomFileName());
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite,
            FileShare.None, 4096, FileOptions.DeleteOnClose);
        file.WriteByte(1);
        file.Flush(true);
        file.Position = 0;
        if (file.ReadByte() != 1) throw new IOException("Mailbox storage verification failed.");
    }
}
