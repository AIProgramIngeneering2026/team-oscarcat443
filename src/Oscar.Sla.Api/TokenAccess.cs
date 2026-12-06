using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace Oscar.Sla.Api;

public sealed class TokenAccess
{
    private readonly byte[] _reporter;
    private readonly byte[] _operator;

    public TokenAccess(string? reporterToken, string? operatorToken)
    {
        if (string.IsNullOrWhiteSpace(reporterToken) || reporterToken.Length < 24 ||
            string.IsNullOrWhiteSpace(operatorToken) || operatorToken.Length < 24 ||
            reporterToken == operatorToken)
            throw new InvalidOperationException("Configure distinct Access__ReporterToken and Access__OperatorToken (at least 24 characters)");
        _reporter = Hash(reporterToken);
        _operator = Hash(operatorToken);
    }

    public AccessRole Authenticate(string authorization)
    {
        if (!AuthenticationHeaderValue.TryParse(authorization, out var header) ||
            !header.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(header.Parameter))
            return AccessRole.None;
        var supplied = Hash(header.Parameter);
        if (CryptographicOperations.FixedTimeEquals(supplied, _operator))
            return AccessRole.Operator;
        return CryptographicOperations.FixedTimeEquals(supplied, _reporter) ? AccessRole.Reporter : AccessRole.None;
    }

    private static byte[] Hash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));
}
