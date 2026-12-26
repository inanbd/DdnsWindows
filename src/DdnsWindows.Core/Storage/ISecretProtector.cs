namespace DdnsWindows.Core.Storage;

public interface ISecretProtector
{
    string Protect(string plaintext);

    /// <summary>Throws <see cref="System.Security.Cryptography.CryptographicException"/> if the value came from another computer.</summary>
    string Unprotect(string protectedText);
}
