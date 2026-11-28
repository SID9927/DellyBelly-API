using System;
using DellyBelly.Shared.Helpers;

namespace DellyBelly.Domain.Entities
{
    public class HomeHeroImage
    {
        public int Id { get; set; }
        public int SlotOrder { get; set; }
        public string Label { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public string ContentType { get; set; } = "image/webp";
        public byte[] Data { get; set; } = Array.Empty<byte>();
        public DateTime UpdatedAt { get; set; } = DateTimeHelper.GetIndianTime();
        public string? UpdatedBy { get; set; }
    }
}
