using System.Security.Cryptography;
using System.Text;
using DdnsWindows.Core.Storage;

namespace DdnsWindows.Service;

/// <summary>
/// Ties secrets to this computer, so a copied or backed-up configuration file does not reveal them. On the computer
/// itself, the permissions of the data folder are what keep other users from reading the file.
/// </summary>
internal sealed class DpapiSecretProtector : ISecretProtector
{
    private static readonly byte[] Purpose = "DdnsWindows account secret"u8.ToArray();

    public string Protect(string plaintext) => Convert.ToBase64String(
        ProtectedData.Protect(Encoding.UTF8.GetBytes(plaintext), Purpose, DataProtectionScope.LocalMachine));

    public string Unprotect(string protectedText) => Encoding.UTF8.GetString(
        ProtectedData.Unprotect(Convert.FromBase64String(protectedText), Purpose, DataProtectionScope.LocalMachine));
}
