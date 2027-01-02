namespace Accountix.Core.Entities;

/// <summary>The picture at the head of a company's documents (migration 0023): one per company, served at <see cref="Address"/>.</summary>
public class CompanyLogo
{
    public const string Address = "/company/logo";

    public int Id { get; set; }
    public int? CompanyId { get; set; }
    public byte[] Content { get; set; } = [];
    public string ContentType { get; set; } = "image/png";
    /// <summary>The picture's main colour, "#1f6f63"; null when it has none (a black logo).</summary>
    public string? Colour { get; set; }
    public DateTime? UpdatedAt { get; set; }
}
