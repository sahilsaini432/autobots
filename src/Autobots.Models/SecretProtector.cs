using Microsoft.AspNetCore.DataProtection;

namespace Autobots.Models;

/// <summary>Encrypts secrets before they reach the database. The key ring lives in the database.</summary>
public sealed class SecretProtector(IDataProtectionProvider provider)
{
    private readonly IDataProtector _protector = provider.CreateProtector("Autobots.ModelConnections.v1");

    public string Protect(string plain) => _protector.Protect(plain);

    public string Unprotect(string protectedText) => _protector.Unprotect(protectedText);
}
