using System;
using System.Collections.Generic;
using System.Text;

namespace DellyBelly.Domain.Entities
{
    public class Employee
    {
        public int Id { get; set; }                     // Primary Key
        public required string FullName { get; set; }            // Employee name
        public required string Email { get; set; }               // Unique email
        public string PasswordHash { get; set; } = string.Empty;        // Hashed password
        public required string Role { get; set; }                // super_admin, admin, manager
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    }
}
