using System.ComponentModel.DataAnnotations;

namespace DellyBellyAPI.DTOs
{
    public class SiteSettingsDto
    {
        [Required(AllowEmptyStrings = true)]
        public string? StoreName { get; set; }
        [Required(AllowEmptyStrings = true)]
        public string? Tagline { get; set; }
        [Required(AllowEmptyStrings = true)]
        public string? Email { get; set; }
        [Required(AllowEmptyStrings = true)]
        public string? Phone { get; set; }
        [Required(AllowEmptyStrings = true)]
        public string? WhatsApp { get; set; }
        [Required(AllowEmptyStrings = true)]
        public string? Address { get; set; }
        
        // Delivery Platforms
        [Required(AllowEmptyStrings = true)]
        public string? SwiggyUrl { get; set; }
        [Required(AllowEmptyStrings = true)]
        public string? ZomatoUrl { get; set; }
        [Required(AllowEmptyStrings = true)]
        public string? MagicPinUrl { get; set; }

        [Required(AllowEmptyStrings = true)]
        public string? BusinessHoursJson { get; set; }

        public bool AnnouncementEnabled { get; set; }
        [Required(AllowEmptyStrings = true)]
        public string? AnnouncementText { get; set; }
        [Required(AllowEmptyStrings = true)]
        public string? AnnouncementVisibility { get; set; }
    }
}
