namespace MerdasGold.Features.Sms.Entities;

public sealed class SmsSettings
{
    public int Id { get; set; } = 1;
    public bool Enabled { get; set; }
    public bool OtpEnabled { get; set; } = true;
    public bool SalesEnabled { get; set; } = true;
    public string ProtectedApiKey { get; set; } = "";
    public string SenderLine { get; set; } = "";
    public byte[] RowVersion { get; set; } = [];
}

public enum SmsState { Queued, Processing, Accepted, Rejected, Uncertain }

public sealed class SmsMessage
{
    public long Id { get; set; }
    public string EventKey { get; set; } = "";
    public string Mobile { get; set; } = "";
    public string Body { get; set; } = "";
    public string SenderLine { get; set; } = "";
    public SmsState State { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? AttemptedUtc { get; set; }
    public long? ProviderMessageId { get; set; }
    public string Result { get; set; } = "";
}
