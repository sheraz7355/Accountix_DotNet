namespace Accountix.Core.Entities;

/// <summary>Columns migration 0019 adds. Tokens are kept encrypted (Data Protection); access_token is the pre-0019 plain one.</summary>
public partial class FbrConfig
{
    public string? SellerProvince { get; set; }
    public string? SandboxToken { get; set; }
    public string? LiveToken { get; set; }
    public string? DefaultSaleType { get; set; }
    public string? DefaultScenario { get; set; }
    public string? SoftwareRegNo { get; set; }
    public decimal? QrSizeMm { get; set; }
}

/// <summary>Columns migration 0019 adds: one row is one call to FBR.</summary>
public partial class FbrInvoiceRecord
{
    public int? DocumentId { get; set; }
    public string? InvoiceNumber { get; set; }
    public string? Environment { get; set; }
    public int? HttpStatus { get; set; }
    /// <summary>"upload" | "validate"; null for rows from before 0019.</summary>
    public string? Kind { get; set; }
    public string? RequestSha256 { get; set; }
}

public static class FbrStatus
{
    public const string Ready = "ready", Valid = "valid", Invalid = "invalid";
    public const string Uploading = "uploading", Unconfirmed = "unconfirmed", Uploaded = "uploaded", Cancelled = "cancelled";

    /// <summary>The sales invoice cannot change: FBR has it, or may have it.</summary>
    public static readonly string[] Locked = [Uploading, Unconfirmed, Uploaded];

    /// <summary>Not at FBR: may be edited for FBR, validated, uploaded or taken out.</summary>
    public static readonly string[] Open = [Ready, Valid, Invalid];

    public static readonly string[] All = [Ready, Valid, Invalid, Uploading, Unconfirmed, Uploaded, Cancelled];
}

/// <summary>A sales invoice chosen for FBR.</summary>
public class FbrDocument
{
    public int Id { get; set; }
    public int? CompanyId { get; set; }
    /// <summary>Null once a cancelled invoice was deleted from the books; this row and its history stay.</summary>
    public int? InvInvoiceId { get; set; }
    public string InvoiceNumber { get; set; } = "";
    public string? CustomerName { get; set; }
    public DateTime? InvoiceDate { get; set; }
    public decimal? TotalAmount { get; set; }
    public string Status { get; set; } = FbrStatus.Ready;
    public string InvoiceType { get; set; } = "Sale Invoice";
    public string? RefInvoiceNo { get; set; }
    public string? Reason { get; set; }
    public string? ReasonRemarks { get; set; }
    public string? ScenarioId { get; set; }
    public string? Environment { get; set; }
    public string? FbrInvoiceNumber { get; set; }
    public string? FbrDated { get; set; }
    /// <summary>The company's date and time of the upload: the invoice's date at FBR (InvoiceDate is the books').</summary>
    public DateTime? FbrDate { get; set; }
    /// <summary>Issued during an outage (rule 150XC), in the company's time: FBR then gets this date. The API has no offline field.</summary>
    public DateTime? OfflineAt { get; set; }
    public string? OfflineReason { get; set; }
    public string? RequestJson { get; set; }
    public decimal? ValueExclTax { get; set; }
    public decimal? SalesTax { get; set; }
    public decimal? FurtherTax { get; set; }
    public string? LastError { get; set; }
    public string? IssuesJson { get; set; }
    public DateTime? ValidatedAt { get; set; }
    public DateTime? UploadStartedAt { get; set; }
    public DateTime? UploadedAt { get; set; }
    public int? UploadedBy { get; set; }
    public DateTime? CancelledAt { get; set; }
    public int? CancelledBy { get; set; }
    public string? CancelReason { get; set; }
    public string? CancelApprovalRef { get; set; }
    public int? SelectedBy { get; set; }
    public DateTime? CreatedAt { get; set; }
}

/// <summary>What the user set for FBR on one line; null fields come from the item's FBR details or the invoice.</summary>
public class FbrDocumentLine
{
    public int Id { get; set; }
    public int? CompanyId { get; set; }
    public int DocumentId { get; set; }
    public int LineNo { get; set; }
    public int? ProductId { get; set; }
    public string? HsCode { get; set; }
    public string? Description { get; set; }
    public string? Rate { get; set; }
    public string? Uom { get; set; }
    public decimal? Quantity { get; set; }
    public decimal? RetailValue { get; set; }
    public decimal? StWithheld { get; set; }
    public decimal? ExtraTax { get; set; }
    public decimal? Fed { get; set; }
    public string? SroSchedule { get; set; }
    public string? SroItem { get; set; }
    public string? SaleType { get; set; }
}

public class FbrBuyerProfile
{
    public int Id { get; set; }
    public int? CompanyId { get; set; }
    public int CustomerId { get; set; }
    public string? RegNo { get; set; }
    public string? RegistrationType { get; set; }
    public string? Province { get; set; }
    public string? BusinessName { get; set; }
    public string? Address { get; set; }
    public string? FbrStatus { get; set; }
    public DateTime? CheckedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

public class FbrProductProfile
{
    public int Id { get; set; }
    public int? CompanyId { get; set; }
    public int ProductId { get; set; }
    /// <summary>FBR's unit when it isn't the HS code's own.</summary>
    public string? Uom { get; set; }
    /// <summary>One FactorFrom (the product's unit) is this many FactorTo (FBR's unit).</summary>
    public decimal? UomFactor { get; set; }
    public string? FactorFrom { get; set; }
    public string? FactorTo { get; set; }
    public string? SaleType { get; set; }
    public string? Rate { get; set; }
    public string? SroSchedule { get; set; }
    public string? SroItem { get; set; }
    /// <summary>Retail price or notified value of one unit (3rd Schedule goods).</summary>
    public decimal? RetailPrice { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

/// <summary>An HS code and the unit FBR counts it in.</summary>
public class HsCode
{
    public int Id { get; set; }
    public int? CompanyId { get; set; }
    public string Code { get; set; } = "";
    public string? Description { get; set; }
    public string? Uom { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime? CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

/// <summary>A reference list from FBR, kept as FBR answered it.</summary>
public class FbrReference
{
    public int Id { get; set; }
    public int? CompanyId { get; set; }
    public string Kind { get; set; } = "";
    public string Lookup { get; set; } = "";
    public string DataJson { get; set; } = "[]";
    public DateTime FetchedAt { get; set; }
}

/// <summary>The module's log: written once, never changed.</summary>
public class FbrEvent
{
    public int Id { get; set; }
    public int? CompanyId { get; set; }
    public int? DocumentId { get; set; }
    public int? InvInvoiceId { get; set; }
    public string? InvoiceNumber { get; set; }
    public string Action { get; set; } = "";
    public string? Detail { get; set; }
    public int? UserId { get; set; }
    public DateTime CreatedAt { get; set; }
}

/// <summary>The credit note made on IRIS for a sales return (the DI API takes sale invoices and debit notes only).</summary>
public class FbrCreditNote
{
    public int Id { get; set; }
    public int? CompanyId { get; set; }
    public int SalesReturnId { get; set; }
    public string IrisNumber { get; set; } = "";
    public DateOnly? IrisDate { get; set; }
    public string? Remarks { get; set; }
    public int? RecordedBy { get; set; }
    public DateTime? CreatedAt { get; set; }
}
