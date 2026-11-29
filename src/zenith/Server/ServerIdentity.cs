namespace Zenith.Server;

/// <summary>
/// Identidade de protocolo anunciada no unconnected ping e nos packets de jogo,
/// mais a versão de produto Zenith (release) — não misturar com o wire Bedrock.
/// Não é editável via zenith.yml — deve bater com o que o código realmente encode.
/// </summary>
static class ServerIdentity
{
    /// <summary>Zenith product / release version (changelog, Docker tags, logs). Not on Bedrock wire.</summary>
    public const string ProductVersion = "0.0.2-alpha";

    /// <summary>
    /// Bedrock protocol number (client <c>RequestNetworkSettings</c> / MOTD).
    /// Targets stable Bedrock 1.26.60–1.26.62 (protocol 2225), the first protocol whose clients only join
    /// third-party servers over NetherNet. Wire deltas from 2193 are listed in <c>docs/protocol-churn.md</c>;
    /// this version gate alone does not imply every Bedrock packet is implemented or verified against a live client.
    /// </summary>
    public const int ProtocolVersion = 2225;

    /// <summary>String de versão de jogo no wire (StartGame / ResourcePackStack). SSOT.</summary>
    public const string VersionName = "1.26.62";
}
