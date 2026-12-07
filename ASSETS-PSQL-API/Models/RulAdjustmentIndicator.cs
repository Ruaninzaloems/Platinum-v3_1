namespace AssetManagement.Models;

public class RulAdjustmentIndicator
{
    public int RULAdjustmentIndicator_ID { get; set; }
    public string? Description { get; set; }
    public int Enabled { get; set; } = 1;
    public DateTime? DateCaptured { get; set; }
    public int? CapturerID { get; set; }
}
