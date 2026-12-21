using System.Text;
using LiveBackdrop.Core.Config;
using LiveBackdrop.Mac.Native;

namespace LiveBackdrop.Mac.Platform;

/// <summary>
/// Seals camera passwords and keys with AES-GCM under a key kept in the login
/// Keychain (see native/mac/Bridge/Secrets.swift). Settings copied to another
/// Mac can't be opened there; the passwords have to be entered again.
/// </summary>
public sealed unsafe class KeychainSecretProtector : ISecretProtector
{
    private const string Prefix = "kc1:";

    public string Protect(string plain)
    {
        var input = Encoding.UTF8.GetBytes(plain);
        var output = new byte[input.Length + 64];
        int n;
        fixed (byte* i = input) fixed (byte* o = output) n = MacNative.lb_secret_seal(i, input.Length, o, output.Length);
        if (n < 0) throw new InvalidOperationException("Couldn't protect the password: " + MacNative.LastError);
        return Prefix + Convert.ToBase64String(output, 0, n);
    }

    public string Unprotect(string protectedValue)
    {
        if (!protectedValue.StartsWith(Prefix, StringComparison.Ordinal)) return protectedValue; // a hand-edited plain value
        byte[] input;
        try { input = Convert.FromBase64String(protectedValue[Prefix.Length..]); }
        catch (FormatException) { return ""; }
        var output = new byte[input.Length];
        int n;
        fixed (byte* i = input) fixed (byte* o = output) n = MacNative.lb_secret_open(i, input.Length, o, output.Length);
        return n < 0 ? "" : Encoding.UTF8.GetString(output, 0, n);
    }
}
