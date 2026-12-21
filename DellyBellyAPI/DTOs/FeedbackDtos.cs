using System.ComponentModel.DataAnnotations;

namespace DellyBellyAPI.DTOs
{
    public class CreateFeedbackDto
    {
        [Required]
        public int CategoryId { get; set; }

        [Required]
        [MaxLength(255)]
        public string Subject { get; set; } = string.Empty;

        [Required]
        public string Comment { get; set; } = string.Empty;

        [Range(1, 5)]
        public int Rating { get; set; }
    }

    public class CreateFeedbackCategoryDto
    {
        [Required]
        [MaxLength(100)]
        public string Name { get; set; } = string.Empty;

        [MaxLength(500)]
        [Required(AllowEmptyStrings = true)]
        public string? Description { get; set; }

        public bool IsActive { get; set; } = true;
    }
}
