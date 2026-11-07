namespace MerdasGold.Features.StoreInformation.Entities;

public sealed class StoreSocialNetwork
{
    public int Id { get; set; }
    public string Key { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string BaseUrl { get; set; } = string.Empty;
    public int DisplayOrder { get; set; }
    public bool IsActive { get; set; } = true;
    public string? BaleChannel { get; set; }
    public string? ProtectedBaleToken { get; set; }
    public string? BaleSendTimes { get; set; }
    public string? EitaaChannel { get; set; }
    public string? ProtectedEitaaToken { get; set; }
    public string? EitaaSendTimes { get; set; }
    public bool EitaaEnabled { get; set; }
    public byte[] RowVersion { get; set; } = [];
}
