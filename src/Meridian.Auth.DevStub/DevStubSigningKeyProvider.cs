using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;

namespace Meridian.Auth.DevStub;

/// <summary>
/// Owns the ephemeral 2048-bit RSA keypair used by the development token
/// issuer. Host code can pass <see cref="SigningKey"/> directly to
/// <c>JwtBearerOptions.TokenValidationParameters.IssuerSigningKey</c>, avoiding
/// a self-HTTP discovery call during startup.
/// </summary>
public sealed class DevStubSigningKeyProvider : IDisposable
{
    private readonly RSA _rsa;

    public DevStubSigningKeyProvider()
    {
        _rsa = RSA.Create(2048);
        KeyId = Guid.NewGuid().ToString("N");
        SigningKey = new RsaSecurityKey(_rsa) { KeyId = KeyId };
        SigningCredentials = new SigningCredentials(
            SigningKey,
            SecurityAlgorithms.RsaSha256);
    }

    public string KeyId { get; }

    public RsaSecurityKey SigningKey { get; }

    public SigningCredentials SigningCredentials { get; }

    public object GetJwks()
    {
        var parameters = _rsa.ExportParameters(false);
        return new
        {
            keys = new[]
            {
                new
                {
                    kty = "RSA",
                    use = "sig",
                    alg = "RS256",
                    kid = KeyId,
                    n = Base64UrlEncoder.Encode(parameters.Modulus!),
                    e = Base64UrlEncoder.Encode(parameters.Exponent!)
                }
            }
        };
    }

    public void Dispose() => _rsa.Dispose();
}