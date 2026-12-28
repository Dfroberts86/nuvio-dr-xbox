namespace Nuvio.Core.Models
{
    public sealed class NuvioProfile
    {
        public int ProfileIndex { get; set; }
        public string Name { get; set; }
        public string AvatarColorHex { get; set; }
        public string AvatarId { get; set; }
        public string AvatarUrl { get; set; }
        public bool PinEnabled { get; set; }
        public bool UsesPrimaryAddons { get; set; }

        public string DisplayName =>
            string.IsNullOrWhiteSpace(Name) ? $"Profile {ProfileIndex}" : Name;

        public string Initial
        {
            get
            {
                string name = DisplayName.Trim();
                return name.Length > 0 ? name.Substring(0, 1).ToUpperInvariant() : "?";
            }
        }
    }

    public sealed class DeviceLoginInfo
    {
        public string UserCode { get; set; }
        public string VerificationUrl { get; set; }
        public string LinkUrl { get; set; }
    }

    public sealed class PinVerifyResult
    {
        public bool Unlocked { get; set; }
        public string Message { get; set; }
        public int RetryAfterSeconds { get; set; }
    }
}
