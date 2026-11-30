namespace Accountix.Fbr.Services;

/// <summary>Lists from the DI API specification v1.12, used until FBR's own lists are fetched in settings.</summary>
public static class FbrLists
{
    public const string SaleInvoice = "Sale Invoice", DebitNote = "Debit Note";
    public const string Registered = "Registered", Unregistered = "Unregistered";
    public const string Standard = "Goods at standard rate (default)";

    /// <summary>Further tax on supplies to unregistered buyers (confirmed by the owner, 30 Nov 2026).</summary>
    public const decimal FurtherTaxPct = 4;

    public static readonly string[] Provinces =
        ["Punjab", "Sindh", "Khyber Pakhtunkhwa", "Balochistan", "Capital Territory", "Azad Jammu and Kashmir", "Gilgit Baltistan"];

    public static readonly string[] Uoms = FbrUnits.Names;

    /// <summary>Section 9: sandbox scenario, what it tests, its sale type.</summary>
    public static readonly (string Id, string Text, string SaleType)[] Scenarios =
    [
        ("SN001", "Goods at standard rate to registered buyers", Standard),
        ("SN002", "Goods at standard rate to unregistered buyers", Standard),
        ("SN003", "Sale of steel (melted and re-rolled)", "Steel Melting and re-rolling"),
        ("SN004", "Sale by ship breakers", "Ship breaking"),
        ("SN005", "Reduced rate sale", "Goods at Reduced Rate"),
        ("SN006", "Exempt goods sale", "Exempt Goods"),
        ("SN007", "Zero rated sale", "Goods at zero-rate"),
        ("SN008", "Sale of 3rd schedule goods", "3rd Schedule Goods"),
        ("SN009", "Cotton spinners purchase from cotton ginners", "Cotton Ginners"),
        ("SN010", "Telecom services rendered or provided", "Telecommunication services"),
        ("SN011", "Toll manufacturing sale by steel sector", "Toll Manufacturing"),
        ("SN012", "Sale of petroleum products", "Petroleum Products"),
        ("SN013", "Electricity supply to retailers", "Electricity Supply to Retailers"),
        ("SN014", "Sale of gas to CNG stations", "Gas to CNG stations"),
        ("SN015", "Sale of mobile phones", "Mobile Phones"),
        ("SN016", "Processing / conversion of goods", "Processing/ Conversion of Goods"),
        ("SN017", "Sale of goods where FED is charged in ST mode", "Goods (FED in ST Mode)"),
        ("SN018", "Services where FED is charged in ST mode", "Services (FED in ST Mode)"),
        ("SN019", "Services rendered or provided", "Services"),
        ("SN020", "Sale of electric vehicles", "Electric Vehicle"),
        ("SN021", "Sale of cement / concrete block", "Cement /Concrete Block"),
        ("SN022", "Sale of potassium chlorate", "Potassium Chlorate"),
        ("SN023", "Sale of CNG", "CNG Sales"),
        ("SN024", "Goods listed in SRO 297(1)/2023", "Goods as per SRO.297(|)/2023"),
        ("SN025", "Drugs at fixed ST rate (serial 81, Eighth Schedule, Table 1)", "Non-Adjustable Supplies"),
        ("SN026", "Sale to end consumer by retailers (standard)", Standard),
        ("SN027", "Sale to end consumer by retailers (3rd schedule)", "3rd Schedule Goods"),
        ("SN028", "Sale to end consumer by retailers (reduced rate)", "Goods at Reduced Rate"),
    ];

    public static readonly string[] SaleTypes = Scenarios.Select(s => s.SaleType).Distinct().ToArray();

    public static readonly string[] Reasons =
        ["Cancellation of supply", "Return of goods", "Change in nature of supply", "Change in value of supply", "Change in amount of sales tax", "Others"];

    /// <summary>The scenario an invoice falls under: by sale type, and for standard-rate goods by the buyer.</summary>
    public static string Scenario(string saleType, bool registered) =>
        saleType.Equals(Standard, StringComparison.OrdinalIgnoreCase) ? registered ? "SN001" : "SN002"
            : Scenarios.FirstOrDefault(s => s.SaleType.Equals(saleType, StringComparison.OrdinalIgnoreCase)).Id ?? "SN001";

    /// <summary>NTN (7 characters; a check digit after a dash is dropped) or CNIC/STRN (13 digits); null when it is neither.</summary>
    public static string? RegNo(string? text)
    {
        string t = (text ?? "").Trim().ToUpperInvariant();
        if (t.Length == 9 && t[7] == '-' && t[..7].All(char.IsAsciiLetterOrDigit) && char.IsAsciiDigit(t[8]))
            return t[..7];
        string s = new(t.Where(ch => ch is not ('-' or ' ')).ToArray());
        if (s.Length == 7 && s.All(char.IsAsciiLetterOrDigit) && s.Count(char.IsAsciiDigit) >= 6)
            return s;
        return s.Length == 13 && s.All(char.IsAsciiDigit) ? s : null;
    }
}
