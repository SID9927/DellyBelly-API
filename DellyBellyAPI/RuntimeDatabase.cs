using Microsoft.Data.SqlClient;

public static class RuntimeDatabase
{
    public static string Validate(string environment, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException("Set ConnectionStrings__DefaultConnection.");
        SqlConnectionStringBuilder sql;
        try { sql = new(value); }
        catch (Exception e) when (e is ArgumentException or FormatException or OverflowException)
        { throw new InvalidOperationException("Invalid database configuration."); }

        if (environment.Equals("Development", StringComparison.OrdinalIgnoreCase) &&
            sql.DataSource.StartsWith(@"(localdb)\", StringComparison.OrdinalIgnoreCase)) return value;

        var (host, database) = environment.ToLowerInvariant() switch
        {
            "staging" => ("db42454.public.databaseasp.net", "db42454"),
            "production" => ("db52430.databaseasp.net", "db52430"),
            _ => throw new InvalidOperationException("Unknown hosted environment or non-local development database.")
        };
        if (!string.Equals(sql.DataSource, host, StringComparison.OrdinalIgnoreCase) ||
            sql.InitialCatalog != database || sql.UserID != database + "_siddharth" ||
            sql.IntegratedSecurity || string.IsNullOrWhiteSpace(sql.Password) ||
            sql.Authentication != SqlAuthenticationMethod.NotSpecified ||
            !string.IsNullOrEmpty(sql.FailoverPartner) || !string.IsNullOrEmpty(sql.AttachDBFilename) ||
            !string.IsNullOrEmpty(sql.HostNameInCertificate) || sql.TrustServerCertificate ||
            sql.Encrypt == SqlConnectionEncryptOption.Optional || sql.PersistSecurityInfo)
            throw new InvalidOperationException("Database identity or TLS settings do not match the environment.");
        sql.MultipleActiveResultSets = true;
        return sql.ConnectionString;
    }
}
