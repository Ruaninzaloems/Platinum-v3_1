namespace AssetManagement.Models;

public class AssetFoundStatus
{
    public string? AssetFoundStatusDesc { get; set; }
    public string? SystemCode { get; set; }
    public int Enabled { get; set; } = 1;
    public int? ModifiedByID { get; set; }
}