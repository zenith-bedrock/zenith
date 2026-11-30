using System.Security.Cryptography;
using Zenith.NetherNet.Axolotl.Identity;
using Zenith.Session;

namespace Zenith.Network.NetherNet;

/// <summary>
/// Accepts only GameServerTokens signed by the Franchise authorization service. NetherNet verifies tokens
/// synchronously while negotiating, so this keeps the signing keys in memory and refreshes them in the background
/// instead of fetching on the connection path.
/// </summary>
/// <param name="required">
/// True when only Franchise-authenticated peers may connect. False lets other tokens through (self-signed or offline
/// play is allowed) while <see cref="Authenticates"/> still tells the two apart.
/// </param>
/// <param name="onRejected">Called with the reason whenever a token fails verification.</param>
internal sealed class FranchiseTokenVerifier(FranchiseKeyService keys, bool required, Action<string> onRejected) : ITokenVerifier
{
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<JsonWebToken, object> _verdicts = new();
    /// <summary>Whether the shared key service holds an unexpired key set (ADR §198).</summary>
    public bool HasKeys => keys.Fresh() is not null;

    public bool Authenticates(JsonWebToken token)
    {
        if (_verdicts.TryGetValue(token, out var known))
            return (bool)known;

        string? failure = null;
        var verdict = FranchiseTokenValidator.Validate(token.ToString(), keys.Fresh(), reason => failure = reason);
        _verdicts.Add(token, verdict);
        if (!verdict)
            onRejected(failure ?? "token rejected");
        return verdict;
    }

    public void Check(JsonWebToken token)
    {
        if (!Authenticates(token) && required)
            throw new IdentityException("Token was not issued by the Franchise authorization service");
    }
}
