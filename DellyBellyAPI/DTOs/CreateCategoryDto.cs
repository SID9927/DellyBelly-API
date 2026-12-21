using System.ComponentModel.DataAnnotations;

namespace DellyBellyAPI.DTOs
{
    public class CreateCategoryDto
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
