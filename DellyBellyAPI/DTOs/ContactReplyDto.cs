using System.ComponentModel.DataAnnotations;

namespace DellyBellyAPI.DTOs
{
    public class ContactReplyDto
    {
        [Required(AllowEmptyStrings = true)]
        public string? RecipientName { get; set; }
        [Required(AllowEmptyStrings = true)]
        public string? Email { get; set; }
        [Required(AllowEmptyStrings = true)]
        public string? Subject { get; set; }
        [Required(AllowEmptyStrings = true)]
        public string? Message { get; set; }
    }
}
