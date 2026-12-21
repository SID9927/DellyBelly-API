using System;
using System.Collections.Generic;
using System.Text;

namespace DellyBelly.Domain.Entities
{
    public class Customer
    {
        public int Id { get; set; }                         // Primary Key
        public required string FullName { get; set; }                // Full name
        public required string Email { get; set; }                   // Unique email
        public required string PhoneNumber { get; set; }             // Optional phone
        public required string Address { get; set; }                 // Delivery address
        public decimal TotalSpent { get; set; } = 0;        // Lifetime spend
        [System.Text.Json.Serialization.JsonIgnore]
        public string PasswordHash { get; set; } = string.Empty; // For user authentication
        public string? Gender { get; set; }
        public DateTime? DateOfBirth { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public bool IsEmailVerified { get; set; } = false;
        [System.Text.Json.Serialization.JsonIgnore]
        public string? OTP { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public DateTime? OTPExpiry { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public string? PasswordResetToken { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public DateTime? PasswordResetTokenExpiry { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? UpdatedAt { get; set; }
        public string? UpdatedBy { get; set; }

        // Navigation
        //public ICollection<Order>? Orders { get; set; }
        public ICollection<CustomerAddress>? CustomerAddresses { get; set; }

    }
}
