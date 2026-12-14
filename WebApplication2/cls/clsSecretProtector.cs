using Microsoft.AspNetCore.DataProtection;

namespace WebApplication2.cls
{
    /// <summary>Encrypts secrets at rest (e.g. tbl_PaymentTerminal.MerchantSecureKeyEncrypted). Plain values must never reach clients or logs.</summary>
    public interface ISecretProtector
    {
        string Protect(string plainText);
        string Unprotect(string protectedText);
    }

    public class DataProtectionSecretProtector : ISecretProtector
    {
        public const string Purpose = "PaymentTerminal.SecureKey";

        readonly IDataProtector _protector;

        public DataProtectionSecretProtector(IDataProtectionProvider provider)
        {
            _protector = provider.CreateProtector(Purpose);
        }

        public string Protect(string plainText)
        {
            if (string.IsNullOrEmpty(plainText)) return null;
            return _protector.Protect(plainText);
        }

        public string Unprotect(string protectedText)
        {
            if (string.IsNullOrEmpty(protectedText)) return null;
            return _protector.Unprotect(protectedText);
        }
    }
}
