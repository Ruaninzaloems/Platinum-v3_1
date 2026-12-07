namespace AssetManagement.Models;

public class AssetRegisterStatus
{
    public string? AssetRegisterStatusDesc { get; set; }
    public string? SystemCode { get; set; }
    public int Enabled { get; set; } = 1;
    public int? ModifiedByID { get; set; }
}