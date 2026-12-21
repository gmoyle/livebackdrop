using System.Security.Cryptography;
using System.Text;
using LiveBackdrop.Core.Config;

namespace LiveBackdrop.App.Platform;

/// <summary>Encrypts camera passwords with Windows DPAPI, bound to the current Windows user.</summary>
public sealed class DpapiSecretProtector : ISecretProtector
{
    private const string Prefix = "dpapi:";
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("LiveBackdrop camera credential");

    public string Protect(string plain) =>
        Prefix + Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, DataProtectionScope.CurrentUser));

    public string Unprotect(string protectedValue)
    {
        if (!protectedValue.StartsWith(Prefix, StringComparison.Ordinal)) return protectedValue; // hand-edited plain value
        try
        {
            var bytes = ProtectedData.Unprotect(Convert.FromBase64String(protectedValue[Prefix.Length..]), Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(bytes);
        }
        catch (CryptographicException)
        {
            // Settings copied from another Windows account/PC: the password has to be re-entered.
            return "";
        }
    }
}
