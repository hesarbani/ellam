namespace Domain;

// Credential ciphertext is encrypted by the API under the Windows service account.
public sealed class SourceAccessSetting
{
    public Guid SourceId { get; set; }
    public string Mode { get; set; } = "Public";
    public int Revision { get; set; } = 1;
    public string? TokenAuthority { get; set; }
    public byte[]? TokenCiphertext { get; set; }
}
