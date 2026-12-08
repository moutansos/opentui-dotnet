using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.DevTunnels.Ssh;
using Microsoft.DevTunnels.Ssh.Algorithms;
using Microsoft.DevTunnels.Ssh.Events;
using Microsoft.DevTunnels.Ssh.Messages;
using SshBuffer = Microsoft.DevTunnels.Ssh.Buffer;
using SshEcdsa = Microsoft.DevTunnels.Ssh.Algorithms.ECDsa;

namespace Bbt.OpenTui.Ssh;

internal sealed class SshAuthentication
{
    private readonly SshServerOptions options;
    private readonly HashSet<string> authorizedKeys = new(StringComparer.Ordinal);

    internal SshAuthentication(SshServerOptions options)
    {
        this.options = options;
        if (options.AuthorizedKeys is { } keys)
        {
            int lineNumber = 0;
            foreach (string line in keys)
            {
                lineNumber++;
                string trimmed = line.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;
                string[] fields = trimmed.Split([' ', '\t'], 3, StringSplitOptions.RemoveEmptyEntries);
                try
                {
                    using IKeyPair key = fields[0] switch
                    {
                        "ssh-rsa" => new Rsa.KeyPair(),
                        "ecdsa-sha2-nistp256" or "ecdsa-sha2-nistp384" => new SshEcdsa.KeyPair(fields[0]),
                        _ => throw new FormatException(),
                    };
                    if (fields.Length < 2) throw new FormatException();
                    byte[] blob = Convert.FromBase64String(fields[1]);
                    key.SetPublicKeyBytes(SshBuffer.From(blob));
                    if (fields[0] != key.KeyAlgorithmName || !blob.AsSpan().SequenceEqual(key.GetPublicKeyBytes().ToArray()))
                        throw new FormatException();
                    authorizedKeys.Add(Convert.ToBase64String(blob));
                }
                catch (Exception error) when (error is ArgumentException or FormatException or CryptographicException or IOException)
                {
                    throw new ArgumentException($"Invalid plain RSA or ECDSA authorized key on line {lineNumber}.", nameof(options), error);
                }
            }
            if (authorizedKeys.Count == 0) throw new ArgumentException("No authorized keys supplied.", nameof(options));
        }

        Configuration = new();
        Configuration.ProtocolExtensions.Remove(SshProtocolExtensionNames.OpenChannelRequest);
        Configuration.EncryptionAlgorithms.Remove(SshAlgorithms.Encryption.Aes256Cbc);
        Configuration.AuthenticationMethods.Clear();
        if (options.AuthenticatePassword is not null) Configuration.AuthenticationMethods.Add(AuthenticationMethods.Password);
        if (options.AuthorizePublicKey is not null || authorizedKeys.Count != 0)
            Configuration.AuthenticationMethods.Add(AuthenticationMethods.PublicKey);
        if (Configuration.AuthenticationMethods.Count == 0)
            throw new ArgumentException("Configure password or public-key authentication.", nameof(options));
    }

    internal SshSessionConfiguration Configuration { get; }

    internal ClaimsPrincipal? Authenticate(SshAuthenticatingEventArgs args)
    {
        string username = args.Username!;
        if (args.AuthenticationType == SshAuthenticationType.ClientPassword)
            return options.AuthenticatePassword?.Invoke(username, args.Password!) == true
                ? new Principal(new(username, SshAuthenticationMethod.Password)) : null;

        if (args.AuthenticationType is not (SshAuthenticationType.ClientPublicKey or SshAuthenticationType.ClientPublicKeyQuery))
            return null;

        IKeyPair key = args.PublicKey!;
        byte[] bytes = key.GetPublicKeyBytes().ToArray();
        string blob = Convert.ToBase64String(bytes);
        bool listed = authorizedKeys.Contains(blob);
        // The probe only asks the client to sign. Never run the verified-key policy on this path.
        if (args.AuthenticationType == SshAuthenticationType.ClientPublicKeyQuery)
            return listed || options.AuthorizePublicKey is not null ? new ClaimsPrincipal() : null;

        string fingerprint = Fingerprint(bytes);
        if (!listed && options.AuthorizePublicKey?.Invoke(new(username, key.KeyAlgorithmName, fingerprint,
            $"{key.KeyAlgorithmName} {blob}")) != true) return null;
        return new Principal(new(username, SshAuthenticationMethod.PublicKey, fingerprint));
    }

    internal static string Fingerprint(byte[] publicKey) => "SHA256:" + Convert.ToBase64String(SHA256.HashData(publicKey)).TrimEnd('=');

    internal static IKeyPair ImportHostKey(string pem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pem);
        var ecdsa = System.Security.Cryptography.ECDsa.Create();
        try
        {
            ecdsa.ImportFromPem(pem);
            if (ecdsa.KeySize is not (256 or 384)) throw new ArgumentException("Use an ECDSA P-256 or P-384 host key.");
            CryptographicOperations.ZeroMemory(ecdsa.ExportECPrivateKey()); // Require private key material at bind time.
            return new SshEcdsa.KeyPair(ecdsa);
        }
        catch (Exception error) when (error is ArgumentException or CryptographicException) { ecdsa.Dispose(); }

        RSA rsa = RSA.Create();
        try
        {
            rsa.ImportFromPem(pem);
            if (rsa.KeySize < 2048) throw new ArgumentException("RSA host keys must be at least 2048 bits.");
            CryptographicOperations.ZeroMemory(rsa.ExportRSAPrivateKey());
            return new Rsa.KeyPair(rsa);
        }
        catch (Exception error) when (error is ArgumentException or CryptographicException)
        {
            rsa.Dispose();
            throw new ArgumentException("Supply an unencrypted RSA (2048+ bits) or NIST ECDSA P-256/P-384 PEM private host key.", nameof(pem));
        }
    }

    internal sealed class Principal(SshIdentity identity) : ClaimsPrincipal(
        new ClaimsIdentity([new Claim(ClaimTypes.Name, identity.Username)], identity.Method.ToString()))
    {
        internal SshIdentity ApplicationIdentity { get; } = identity;
    }
}
