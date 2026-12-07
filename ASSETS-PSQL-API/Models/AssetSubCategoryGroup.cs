namespace AssetManagement.Models;

public class AssetSubCategoryGroup
{
    public int Asset_SubCategory_Group_ID { get; set; }
    public string? Asset_SubCategory_Group_Description { get; set; }
    public bool Enabled { get; set; } = true;
    public DateTime DateCaptured { get; set; }
    public int Capturer_ID { get; set; } = 1;
    public DateTime? DateModified { get; set; }
    public int? Modifier_ID { get; set; }
}
