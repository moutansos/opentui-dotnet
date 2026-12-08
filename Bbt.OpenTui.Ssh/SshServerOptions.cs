using System.Net;
using Microsoft.Extensions.Logging;

namespace Bbt.OpenTui.Ssh;

public sealed record SshServerOptions
{
    public IPEndPoint EndPoint { get; init; } = new(IPAddress.Loopback, 2222);
    /// <summary>Unencrypted RSA (at least 2048 bits) or ECDSA P-256/P-384 private key in PEM format.</summary>
    public required string HostKeyPem { get; init; }
    /// <summary>Password policy. Null disables password authentication.</summary>
    public Func<string, string, bool>? AuthenticatePassword { get; init; }
    /// <summary>Policy for a key whose signature has already been verified.</summary>
    public Func<SshPublicKey, bool>? AuthorizePublicKey { get; init; }
    /// <summary>Plain OpenSSH public-key lines, with optional comments. A match admits any username.</summary>
    public IEnumerable<string>? AuthorizedKeys { get; init; }
    public int MaxConnections { get; init; } = 32;
    /// <summary>Time from TCP accept to starting an application channel.</summary>
    public TimeSpan StartupTimeout { get; init; } = TimeSpan.FromSeconds(15);
    /// <summary>Maximum wait to deliver one copied output ticket to SSH.</summary>
    public TimeSpan OutputTimeout { get; init; } = TimeSpan.FromSeconds(5);
    public TimeSpan? IdleTimeout { get; init; }
    public TimeSpan? SessionLifetime { get; init; }
    public ILogger? Logger { get; init; }
    /// <summary>Log the bound address and host-key fingerprint at startup.</summary>
    public bool StartupBanner { get; init; } = true;

    public override string ToString() => $"{nameof(SshServerOptions)} {{ EndPoint = {EndPoint} }}";

    internal void Validate()
    {
        ArgumentNullException.ThrowIfNull(EndPoint);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxConnections);
        ValidateTimeout(StartupTimeout, nameof(StartupTimeout));
        ValidateTimeout(OutputTimeout, nameof(OutputTimeout));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(OutputTimeout, TimeSpan.FromSeconds(5));
        ValidateTimeout(IdleTimeout, nameof(IdleTimeout));
        ValidateTimeout(SessionLifetime, nameof(SessionLifetime));
    }

    private static void ValidateTimeout(TimeSpan? duration, string name)
    {
        if (duration is { } value && (value < TimeSpan.FromMilliseconds(1) || value > TimeSpan.FromHours(24)))
            throw new ArgumentOutOfRangeException(name, "The timeout must be between 1 millisecond and 24 hours.");
    }
}

public enum SshAuthenticationMethod { Password, PublicKey }

public sealed record SshIdentity(string Username, SshAuthenticationMethod Method, string? PublicKeyFingerprint = null);

public sealed record SshPublicKey(string Username, string Algorithm, string Fingerprint, string AuthorizedKeyLine);
