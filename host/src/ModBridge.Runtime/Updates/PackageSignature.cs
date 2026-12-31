using System.Security.Cryptography;

namespace ModBridge.Runtime.Updates;

/// <summary>
/// A assinatura do <c>SHA256SUMS.txt</c> (<c>SHA256SUMS.txt.sig</c>, ECDSA P-256 em base64). A soma sozinha protege de um download corrompido; a
/// assinatura protege também de alguém que entre na conta do GitHub e troque o pacote. DESLIGADA enquanto <see cref="PublicKey"/> estiver
/// vazia: como ligar está em docs/VERSOES.md. Com a chave, um pacote sem assinatura é recusado.
/// </summary>
public static class PackageSignature
{
    /// <summary>O arquivo da assinatura, na release.</summary>
    public const string FileName = GitHubFiles.Sums + Extension;

    /// <summary>A assinatura de um arquivo fica ao lado dele, com este final.</summary>
    public const string Extension = ".sig";

    /// <summary>A chave PÚBLICA, em PEM. A privada nunca entra no repositório.</summary>
    public const string PublicKey = "";

    /// <summary>A assinatura confere com estes bytes?</summary>
    public static bool IsValid(string publicKeyPem, byte[] content, string signatureBase64)
    {
        try
        {
            using var key = ECDsa.Create();
            key.ImportFromPem(publicKeyPem);
            return key.VerifyData(content, Convert.FromBase64String(signatureBase64.Trim()), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or ArgumentException)
        {
            return false;
        }
    }
}
