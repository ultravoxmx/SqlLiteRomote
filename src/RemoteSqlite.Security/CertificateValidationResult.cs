namespace RemoteSqlite.Security;

/// <summary>Structured diagnostic returned by certificate inspection.</summary>
public sealed record CertificateValidationResult(
    bool IsValid,
    IReadOnlyList<string> Errors,
    string? Thumbprint,
    string? Subject,
    DateTimeOffset? NotAfter,
    bool HasPrivateKey,
    IReadOnlyList<string> SanNames)
{
    public static CertificateValidationResult Failure(IEnumerable<string> errors) =>
        new(false, errors.ToArray(), null, null, null, false, Array.Empty<string>());
}
